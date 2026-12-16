package plex

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"net/http"
	"net/url"
	"slices"
	"strconv"
	"strings"

	"github.com/Moonfin-Client/Plugin/Go/internal/api"
)

// Items are read in batches of this many through /library/metadata, which
// answers with every track.
const badgeBatch = 50

type plexBadgeStream struct {
	StreamType     int    `json:"streamType"`
	Codec          string `json:"codec"`
	LanguageCode   string `json:"languageCode"`
	Title          string `json:"title"`
	DisplayTitle   string `json:"displayTitle"`
	Profile        string `json:"profile"`
	Channels       int    `json:"channels"`
	Width          int    `json:"width"`
	Height         int    `json:"height"`
	BitDepth       int    `json:"bitDepth"`
	ColorTrc       string `json:"colorTrc"`
	DOVIPresent    bool   `json:"DOVIPresent"`
	DOVIBLCompatID *int   `json:"DOVIBLCompatID"`
	Default        bool   `json:"default"`
	Forced         bool   `json:"forced"`
}

type plexBadgeItem struct {
	RatingKey     string `json:"ratingKey"`
	Type          string `json:"type"`
	Title         string `json:"title"`
	ContentRating string `json:"contentRating"`
	// The show of a season, and of an episode.
	ParentRatingKey      string `json:"parentRatingKey"`
	GrandparentRatingKey string `json:"grandparentRatingKey"`
	// Index is a season's number.
	Index int       `json:"index"`
	GUID  plexGUIDs `json:"Guid"`
	Media []struct {
		Part []struct {
			File string `json:"file"`
			// Nil when Plex hasn't read the file's tracks yet.
			Stream *[]plexBadgeStream `json:"Stream"`
		} `json:"Part"`
	} `json:"Media"`
}

// BadgeFiles reads the files of the movies and episodes among ids, and the
// ratings of the shows and seasons, asking Plex as the caller so a shared
// user only gets labels for what they can see.
func (c *Companion) BadgeFiles(ctx context.Context, caller api.Identity, ids []string) (map[string]api.BadgeFile, error) {
	var keys []string
	for _, id := range ids {
		// Plex ids are numbers. Anything else is another server's id.
		if _, err := strconv.ParseUint(id, 10, 64); err == nil {
			keys = append(keys, id)
		}
	}
	items, err := c.badgeItems(ctx, caller, keys)
	if err != nil {
		return nil, err
	}
	files := map[string]api.BadgeFile{}
	// A season has no rating, and an episode seldom one of its own: theirs is
	// the show's, read once for all of them. A season's release data is its
	// show's too, so its show is always read.
	var missing []string
	for _, item := range items {
		if file, ok := badgeFileOf(item); ok {
			files[item.RatingKey] = file
			show := showOf(item)
			if show != "" && (file.Rating == "" || item.Type == "season") && !slices.Contains(missing, show) {
				missing = append(missing, show)
			}
		}
	}
	if len(missing) > 0 {
		// The show's rating and id are only fallbacks, so a failed lookup leaves them empty.
		parents, _ := c.badgeItems(ctx, caller, missing)
		shows := map[string]plexBadgeItem{}
		for _, show := range parents {
			shows[show.RatingKey] = show
		}
		for _, item := range items {
			file, ok := files[item.RatingKey]
			show, known := shows[showOf(item)]
			if !ok || !known {
				continue
			}
			if file.Rating == "" {
				file.Rating = show.ContentRating
			}
			if item.Type == "season" {
				file.TmdbID = tmdbOf(show.GUID)
			}
			files[item.RatingKey] = file
		}
	}
	return files, nil
}

// showOf is the show a season or an episode belongs to.
func showOf(item plexBadgeItem) string {
	switch item.Type {
	case "season":
		return item.ParentRatingKey
	case "episode":
		return item.GrandparentRatingKey
	}
	return ""
}

// badgeItems reads items through /library/metadata, in batches.
func (c *Companion) badgeItems(ctx context.Context, caller api.Identity, keys []string) ([]plexBadgeItem, error) {
	var items []plexBadgeItem
	for start := 0; start < len(keys); start += badgeBatch {
		batch := keys[start:min(start+badgeBatch, len(keys))]
		status, body, err := c.get(ctx, c.cfg.PMS+"/library/metadata/"+strings.Join(batch, ",")+"?includeGuids=1", caller.Token)
		if err != nil {
			return nil, err
		}
		// Plex answers 404 when none of the batch is there for this caller.
		if status == http.StatusNotFound {
			continue
		}
		if status != http.StatusOK {
			return nil, fmt.Errorf("read items: status %d", status)
		}
		var v struct {
			MediaContainer struct {
				Metadata []plexBadgeItem `json:"Metadata"`
			} `json:"MediaContainer"`
		}
		if err := json.Unmarshal(body, &v); err != nil {
			return nil, err
		}
		items = append(items, v.MediaContainer.Metadata...)
	}
	return items, nil
}

// badgeFileOf reads the version with the largest picture when a movie is
// stored more than once. A show or a season has no file, only a rating. False
// for anything else.
func badgeFileOf(item plexBadgeItem) (api.BadgeFile, bool) {
	switch item.Type {
	case "show":
		return api.BadgeFile{Name: item.Title, Rating: item.ContentRating, NoFile: true, Kind: "Series", TmdbID: tmdbOf(item.GUID)}, true
	case "season":
		return api.BadgeFile{Name: item.Title, Rating: item.ContentRating, NoFile: true, Kind: "Season", Season: item.Index}, true
	case "movie", "episode":
	default:
		return api.BadgeFile{}, false
	}
	file := api.BadgeFile{Name: item.Title, Rating: item.ContentRating, Kind: "Episode"}
	if item.Type == "movie" {
		file.Kind, file.TmdbID = "Movie", tmdbOf(item.GUID)
	}
	best := -1
	for _, media := range item.Media {
		if len(media.Part) == 0 {
			continue
		}
		part := media.Part[0]
		var tracks []api.BadgeTrack
		pixels := 0
		if part.Stream != nil {
			tracks = []api.BadgeTrack{}
			for _, s := range *part.Stream {
				t := badgeTrackOf(s)
				if t.Type == "" {
					continue
				}
				if t.Type == "Video" {
					pixels = max(pixels, t.Width*t.Height)
				}
				tracks = append(tracks, t)
			}
		}
		if pixels > best {
			best = pixels
			file.Path = part.File
			file.Tracks = tracks
		}
	}
	return file, best >= 0
}

// badgeTrackOf names a Plex track the way Jellyfin does, so the rules and the
// admin page read the same on every server.
func badgeTrackOf(s plexBadgeStream) api.BadgeTrack {
	t := api.BadgeTrack{
		Language:  s.LanguageCode,
		Title:     s.Title,
		Codec:     s.Codec,
		Profile:   s.Profile,
		Channels:  s.Channels,
		Width:     s.Width,
		Height:    s.Height,
		BitDepth:  s.BitDepth,
		IsDefault: s.Default,
		IsForced:  s.Forced,
		Extra:     s.DisplayTitle,
	}
	switch s.StreamType {
	case 1:
		t.Type = "Video"
		t.VideoRangeType = videoRangeType(s)
		t.VideoRange = "HDR"
		if t.VideoRangeType == "SDR" {
			t.VideoRange = "SDR"
		}
	case 2:
		t.Type = "Audio"
		// Jellyfin and ffmpeg call DTS dts, Plex dca.
		if strings.EqualFold(s.Codec, "dca") {
			t.Codec = "dts"
		}
	case 3:
		t.Type = "Subtitle"
	case 4:
		t.Type = "Lyric"
	}
	return t
}

// videoRangeType is Jellyfin's name for the picture's dynamic range. Plex
// says Dolby Vision outright, and the rest shows in the transfer curve.
func videoRangeType(s plexBadgeStream) string {
	pq := s.ColorTrc == "smpte2084"
	hlg := s.ColorTrc == "arib-std-b67"
	plus := strings.Contains(s.DisplayTitle, "HDR10+")
	if s.DOVIPresent {
		compat := -1
		if s.DOVIBLCompatID != nil {
			compat = *s.DOVIBLCompatID
		}
		switch {
		case compat == 1 || (compat < 0 && pq):
			if plus {
				return "DOVIWithHDR10Plus"
			}
			return "DOVIWithHDR10"
		case compat == 4 || (compat < 0 && hlg):
			return "DOVIWithHLG"
		case compat == 2:
			return "DOVIWithSDR"
		}
		return "DOVI"
	}
	switch {
	case plus:
		return "HDR10Plus"
	case pq:
		return "HDR10"
	case hlg:
		return "HLG"
	}
	return "SDR"
}

// BadgeSearch finds movies, episodes and shows by name for the admin page's test.
func (c *Companion) BadgeSearch(ctx context.Context, caller api.Identity, term string, limit int) ([]api.M, error) {
	q := url.Values{"query": {term}, "limit": {strconv.Itoa(limit)}}
	status, body, err := c.get(ctx, c.cfg.PMS+"/hubs/search?"+q.Encode(), caller.Token)
	if err != nil || status != http.StatusOK {
		return nil, fmt.Errorf("search: status %d, %v", status, err)
	}
	var v struct {
		MediaContainer struct {
			Hub []struct {
				Metadata []struct {
					RatingKey            string `json:"ratingKey"`
					Type                 string `json:"type"`
					Title                string `json:"title"`
					GrandparentTitle     string `json:"grandparentTitle"`
					GrandparentRatingKey string `json:"grandparentRatingKey"`
					ParentIndex          *int   `json:"parentIndex"`
					Index                *int   `json:"index"`
					Year                 int    `json:"year"`
				} `json:"Metadata"`
			} `json:"Hub"`
		} `json:"MediaContainer"`
	}
	if err := json.Unmarshal(body, &v); err != nil {
		return nil, err
	}
	items := []api.M{}
	for _, hub := range v.MediaContainer.Hub {
		for _, m := range hub.Metadata {
			if len(items) == limit {
				return items, nil
			}
			switch m.Type {
			case "movie":
				item := api.M{"Id": m.RatingKey, "Name": m.Title, "Type": "Movie"}
				if m.Year > 0 {
					item["ProductionYear"] = m.Year
				}
				items = append(items, item)
			case "episode":
				items = append(items, api.M{"Id": m.RatingKey, "Name": m.Title, "Type": "Episode", "SeriesName": m.GrandparentTitle,
					"SeriesId": m.GrandparentRatingKey, "ParentIndexNumber": m.ParentIndex, "IndexNumber": m.Index})
			case "show":
				// For the age rating label, the only one a show can have.
				items = append(items, api.M{"Id": m.RatingKey, "Name": m.Title, "Type": "Series"})
			}
		}
	}
	return items, nil
}

// tmdbOf is the TMDB id in Plex's Guid list, or 0 without one.
func tmdbOf(guids plexGUIDs) int {
	for _, g := range guids {
		if id, ok := strings.CutPrefix(g.ID, "tmdb://"); ok {
			if n, err := strconv.Atoi(id); err == nil && n > 0 {
				return n
			}
		}
	}
	return 0
}

// ReleaseTitles is every movie and show on the server by TMDB id, read as the
// server owner, for the nightly release info run.
func (c *Companion) ReleaseTitles(ctx context.Context) ([]string, error) {
	token := c.ownerToken()
	if token == "" {
		return nil, fmt.Errorf("the server owner hasn't signed in on the Moonbase page yet")
	}
	sections, err := c.sections(ctx, token)
	if err != nil {
		return nil, err
	}
	var keys []string
	listed, tried := 0, 0
	var lastErr error
	for _, s := range sections {
		var kind, mediaType string
		switch s.Type {
		case "movie":
			kind, mediaType = "1", "movie"
		case "show":
			kind, mediaType = "2", "tv"
		default:
			continue
		}
		tried++
		items, err := c.sectionItems(ctx, token, s.Key, kind, true)
		if err != nil {
			// One library that can't be read leaves the others to the run.
			slog.WarnContext(ctx, "release info: list a library", "section", s.Key, "error", err)
			lastErr = err
			continue
		}
		listed++
		for _, it := range items {
			if id := tmdbOf(it.GUID); id > 0 {
				keys = append(keys, mediaType+":"+strconv.Itoa(id))
			}
		}
	}
	if tried > 0 && listed == 0 {
		return nil, lastErr
	}
	return keys, nil
}
