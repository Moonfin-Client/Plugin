package api

import (
	"context"
	"encoding/json"
	"fmt"
	"hash/fnv"
	"net/http"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
)

// Poster labels: the admin's rules put labels such as 4K or VFQ on movie and
// episode posters. This is shared/PosterBadges from the Jellyfin and Emby
// plugins in Go, reading the tracks a host hands over under Jellyfin's
// property names, so the same rules and admin page work here.

// BadgeTrack is one track of a file, named the way Jellyfin names it.
type BadgeTrack struct {
	// Type is Video, Audio, Subtitle or Lyric.
	Type                              string
	Language, Title, Codec, Profile   string
	Channels, Width, Height, BitDepth int
	VideoRangeType, VideoRange        string
	IsDefault, IsForced               bool
	// Extra is the host's own description of the track, which only helps the
	// built-in labels spot Atmos and DTS:X.
	Extra string
}

// BadgeFile is what labels are read from.
type BadgeFile struct {
	Name string
	Path string
	// Tracks is nil when the host hasn't read them yet, which isn't the same
	// as a file without tracks.
	Tracks []BadgeTrack
	// Rating is the age rating as the host stores it, the series' one for an
	// episode or season without its own.
	Rating string
	// NoFile is a series or season: no path, no tracks, only a rating.
	NoFile bool
	// Kind is Movie, Series, Season or Episode, empty when the host doesn't say.
	Kind string
	// TmdbID is the movie's or the show's TMDB id, for a season its show's. 0 when unknown.
	TmdbID int
	// Season is a season's number, 0 for anything else.
	Season int

	// release is the item's release values, worked out by the server before matching.
	release *releaseFacts
}

// releaseKey is the stored release data the item reads: its movie's, or its
// show's for a show or season. Empty for anything else.
func (f BadgeFile) releaseKey() string {
	if f.TmdbID <= 0 {
		return ""
	}
	switch f.Kind {
	case kindMovie:
		return releaseKey("movie", f.TmdbID)
	case kindSeries, kindSeason:
		return releaseKey("tv", f.TmdbID)
	}
	return ""
}

// BadgeCatalog is a host that can read its movies' and episodes' files.
type BadgeCatalog interface {
	// BadgeFiles reads the files of the movies and episodes among ids that
	// the caller can see, by id, and the ratings of its series and seasons.
	// Anything else is left out.
	BadgeFiles(ctx context.Context, caller Identity, ids []string) (map[string]BadgeFile, error)
	// BadgeSearch finds movies and episodes by name for the admin page's
	// test, shaped like Jellyfin's items.
	BadgeSearch(ctx context.Context, caller Identity, term string, limit int) ([]M, error)
}

// The most ids one request reads, the same cap as the Jellyfin plugin's.
const badgeMaxIDs = 200

func (s *Server) posterBadgeRoutes() {
	s.mux.HandleFunc("GET /Moonfin/PosterBadges/Items", s.user(s.handleBadgeItems))
	s.mux.HandleFunc("POST /Moonfin/PosterBadges/Test", s.admin(s.handleBadgeTest))
	s.mux.HandleFunc("GET /Moonfin/PosterBadges/Presets", s.admin(s.handleBadgePresets))
	s.mux.HandleFunc("GET /Moonfin/PosterBadges/Search", s.admin(s.handleBadgeSearch))
	// Apps load flags as plain images, so they're served without a sign-in, the same as on Jellyfin.
	s.mux.HandleFunc("GET /Moonfin/Assets/{file}", s.handleBadgeFlag)
}

type badgeCondition struct {
	Field, Match, Operator, Value string
}

type badgeRule struct {
	Label, Color, Preset                  string
	Enabled                               *bool
	Conditions                            []badgeCondition
	Style, TextColor, Size, Corner, Shape string
	Icon, RatingCountry                   string
	Opacity                               *float64
	UserIds, Profiles                     []string
	// AgeColors is one colour per band of badgeAgeBands, for the age rating
	// label. Empty keeps its one colour.
	AgeColors []string
	// AgeIcons is one icon per band, for the same label. An empty one keeps
	// the label's own icon.
	AgeIcons []string
}

func (r badgeRule) enabled() bool { return r.Enabled == nil || *r.Enabled }

type badgeDefaults struct {
	Style        string
	Opacity      int
	Size         string
	Corner       string
	Shape        string
	MaxPerCorner int
}

func newBadgeDefaults() badgeDefaults {
	return badgeDefaults{Style: "solid", Opacity: 100, Size: "medium", Corner: "topLeft", Shape: "rounded", MaxPerCorner: 2}
}

// badgeConfig reads the rules and the look the admin page saved.
func (s *Server) badgeConfig(ctx context.Context) ([]badgeRule, badgeDefaults) {
	c, err := s.fullConfig(ctx)
	if err != nil {
		c = s.mergeConfig(nil)
	}
	return parseBadgeConfig(c["PosterBadgeRules"], c["PosterBadgeDefaults"])
}

func parseBadgeConfig(rawRules, rawDefaults any) ([]badgeRule, badgeDefaults) {
	var rules []badgeRule
	if b, err := json.Marshal(rawRules); err == nil {
		_ = json.Unmarshal(b, &rules)
	}
	defaults := newBadgeDefaults()
	if b, err := json.Marshal(rawDefaults); err == nil {
		_ = json.Unmarshal(b, &defaults)
	}
	return rules, defaults
}

func (d badgeDefaults) perCorner() int { return max(1, d.MaxPerCorner) }

// look is the admin's default look for a label. Clients draw the anime pills over artwork
// in it, so they match the poster labels beside them.
func (d badgeDefaults) look() M {
	return M{"style": d.Style, "opacity": d.Opacity, "size": d.Size, "shape": d.Shape}
}

func (s *Server) handleBadgeItems(w http.ResponseWriter, r *http.Request) {
	ctx := r.Context()
	all, defaults := s.badgeConfig(ctx)
	caller := callerOf(r)
	rules := badgesForViewer(all, strconv.Itoa(caller.UserID), r.URL.Query().Get("profile"))
	releaseOn, lookup := s.release.settings(ctx)
	version := badgeVersion(all, defaults, s.release.versionStamp(usesReleaseFields(all), lookup))
	// Release values are only worked out when one of this viewer's labels reads them.
	readsRelease := usesReleaseFields(rules)
	catalog, ok := s.catalog.(BadgeCatalog)
	if len(rules) == 0 || !ok {
		// Lets a client stop asking while this viewer has no rules.
		writeJSON(w, http.StatusOK, M{"enabled": false, "version": version, "defaults": defaults.look(), "items": M{}})
		return
	}
	items := M{}
	answer := M{"enabled": true, "version": version, "maxPerCorner": defaults.perCorner(), "defaults": defaults.look(), "items": items}

	// No ids asks only whether this viewer gets any label, so a client can
	// hide a setting that would do nothing.
	ids := badgeIDs(r.URL.Query().Get("ids"))
	if len(ids) == 0 {
		writeJSON(w, http.StatusOK, answer)
		return
	}
	files, err := catalog.BadgeFiles(ctx, caller, ids)
	if err != nil {
		logError(r, "read poster label files", err)
		writeError(w, http.StatusBadGateway, s.name+" didn't say what's in these files.")
		return
	}
	for id, file := range files {
		// Unread tracks would pass every "no such track" rule, so an unread file counts as
		// none: only labels from the rating can show.
		if file.Tracks == nil {
			file.Path, file.NoFile = "", true
		}
		if readsRelease {
			file.release = s.release.facts(ctx, file, releaseOn, lookup)
		}
		if badges := matchBadges(rules, file, defaults); len(badges) > 0 {
			items[id] = badges
		}
	}
	writeJSON(w, http.StatusOK, answer)
}

func badgeIDs(raw string) []string {
	var ids []string
	for _, id := range strings.Split(raw, ",") {
		if id = strings.TrimSpace(id); id != "" && !slices.Contains(ids, id) {
			ids = append(ids, id)
			if len(ids) == badgeMaxIDs {
				break
			}
		}
	}
	return ids
}

func (s *Server) handleBadgeTest(w http.ResponseWriter, r *http.Request) {
	// Settings the page leaves out keep their defaults, as they do on Jellyfin.
	defaults := newBadgeDefaults()
	req := struct {
		ItemID   string `json:"ItemId"`
		Rules    []badgeRule
		Defaults *badgeDefaults
	}{Defaults: &defaults}
	if err := json.NewDecoder(http.MaxBytesReader(w, r.Body, 1<<20)).Decode(&req); err != nil || strings.TrimSpace(req.ItemID) == "" {
		writeError(w, http.StatusBadRequest, "Pick a movie, an episode or a series.")
		return
	}
	catalog, ok := s.catalog.(BadgeCatalog)
	if !ok {
		writeError(w, http.StatusNotImplemented, s.name+" can't read its files for labels.")
		return
	}
	id := strings.TrimSpace(req.ItemID)
	files, err := catalog.BadgeFiles(r.Context(), callerOf(r), []string{id})
	if err != nil {
		logError(r, "read poster label test file", err)
		writeError(w, http.StatusBadGateway, s.name+" didn't say what's in this file.")
		return
	}
	file, found := files[id]
	if !found {
		writeError(w, http.StatusBadRequest, "Pick a movie, an episode or a series.")
		return
	}
	releaseOn, lookup := s.release.settings(r.Context())
	file.release = s.release.facts(r.Context(), file, releaseOn, lookup)
	results := []M{}
	for _, res := range explainBadges(req.Rules, file) {
		results = append(results, M{"index": res.index, "outcome": res.outcome, "conditions": res.conditions})
	}
	writeJSON(w, http.StatusOK, M{
		"name":         file.Name,
		"path":         file.Path,
		"rating":       cleanRating(file.Rating),
		"age":          ageInText(file.Rating),
		"tracks":       describeTracks(file.Tracks),
		"itemType":     nullIfEmpty(file.Kind),
		"release":      s.releaseTest(r.Context(), file, file.release, releaseOn),
		"results":      results,
		"badges":       matchBadges(req.Rules, file, defaults),
		"maxPerCorner": defaults.perCorner(),
	})
}

func (s *Server) handleBadgePresets(w http.ResponseWriter, r *http.Request) {
	out := []M{}
	for _, p := range badgePresets {
		out = append(out, M{"id": p.id, "label": p.label, "group": p.group, "color": p.color, "description": p.description})
	}
	writeJSON(w, http.StatusOK, out)
}

func (s *Server) handleBadgeSearch(w http.ResponseWriter, r *http.Request) {
	items := []M{}
	term := strings.TrimSpace(r.URL.Query().Get("term"))
	catalog, ok := s.catalog.(BadgeCatalog)
	if ok && len([]rune(term)) >= 2 {
		found, err := catalog.BadgeSearch(r.Context(), callerOf(r), term, 8)
		if err != nil {
			logError(r, "search for the poster label test", err)
			writeError(w, http.StatusBadGateway, s.name+" didn't answer the search.")
			return
		}
		items = append(items, found...)
	}
	writeJSON(w, http.StatusOK, M{"Items": items, "TotalRecordCount": len(items)})
}

func (s *Server) handleBadgeFlag(w http.ResponseWriter, r *http.Request) {
	name := r.PathValue("file")
	ext := filepath.Ext(name)
	code := strings.TrimSuffix(strings.TrimPrefix(name, "flag-"), ext)
	if s.flagsDir == "" || (ext != ".svg" && ext != ".webp") || !strings.HasPrefix(name, "flag-") || !slices.Contains(badgeFlagCodes, code) {
		http.NotFound(w, r)
		return
	}
	f, err := os.Open(filepath.Join(s.flagsDir, name))
	if err != nil {
		http.NotFound(w, r)
		return
	}
	defer f.Close()
	info, err := f.Stat()
	if err != nil {
		http.NotFound(w, r)
		return
	}
	w.Header().Set("Cache-Control", "public, max-age=86400")
	http.ServeContent(w, r, name, info.ModTime(), f)
}

// badgesForViewer keeps the rules one viewer gets: on, with something to
// draw, and not limited to other users or devices. A client that doesn't say
// its device only gets the rules shown on every device.
func badgesForViewer(rules []badgeRule, userID, profile string) []badgeRule {
	viewer := badgeUserID(userID)
	var kept []badgeRule
	for _, rule := range rules {
		if !rule.enabled() || shownKey(rule) == "" {
			continue
		}
		if len(rule.UserIds) > 0 && !slices.ContainsFunc(rule.UserIds, func(id string) bool { return viewer != "" && badgeUserID(id) == viewer }) {
			continue
		}
		if len(rule.Profiles) > 0 && !slices.ContainsFunc(rule.Profiles, func(p string) bool { return strings.EqualFold(strings.TrimSpace(p), strings.TrimSpace(profile)) }) {
			continue
		}
		kept = append(kept, rule)
	}
	return kept
}

// badgeUserID compares ids the way the admin page writes them, without
// dashes and in lower case.
func badgeUserID(id string) string {
	return strings.ToLower(strings.ReplaceAll(strings.TrimSpace(id), "-", ""))
}

// badgeVersion fingerprints the rules and the look. Clients keep labels for
// the session and drop them when this changes, so an edit shows without a
// restart.
//
// extra is anything else the labels depend on: the release fields are counted
// from today and from what Seerr answered, so the server passes the day and
// its release data's generation.
func badgeVersion(rules []badgeRule, d badgeDefaults, extra string) string {
	h := fnv.New64a()
	add := func(values ...any) {
		for _, v := range values {
			fmt.Fprint(h, v, "\x1f")
		}
	}
	if extra != "" {
		add(extra)
	}
	add(d.Style, d.Opacity, d.Size, d.Corner, d.Shape, d.MaxPerCorner)
	for _, r := range rules {
		opacity := ""
		if r.Opacity != nil {
			opacity = strconv.FormatFloat(*r.Opacity, 'f', -1, 64)
		}
		add(r.Label, r.Color, r.enabled(), r.Preset, r.TextColor, r.Style, opacity, r.Size, r.Corner, r.Shape, r.Icon, r.RatingCountry,
			strings.Join(r.UserIds, ","), strings.Join(r.Profiles, ","), strings.Join(r.AgeColors, ","), strings.Join(r.AgeIcons, ","))
		for _, c := range r.Conditions {
			add(c.Field, c.Match, c.Operator, c.Value)
		}
		fmt.Fprint(h, "\x1e")
	}
	return fmt.Sprintf("%016x", h.Sum64())
}
