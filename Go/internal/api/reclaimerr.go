package api

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
)

const (
	reclaimerrPageSize = 200
	reclaimerrMaxPages = 25
	reclaimerrMaxItems = 60
)

// ReclaimerrLookup holds the identifiers Moonbase uses to find one Reclaimerr
// title in the media server's library.
type ReclaimerrLookup struct {
	Series        bool
	ServerItemIDs []string
	TmdbID        string
	TvdbID        string
	ImdbID        string
}

// ReclaimerrCatalog resolves Reclaimerr entries to caller-visible library
// items. Hosts that can't read their library (Silo) leave it unimplemented.
type ReclaimerrCatalog interface {
	ReclaimerrMatch(ctx context.Context, caller Identity, queries []ReclaimerrLookup) ([]string, error)
	SmartItems(ctx context.Context, caller Identity, keys []string) (map[string]json.RawMessage, error)
}

type reclaimerrServerID struct {
	ServerType string
	ItemID     string
}

type reclaimerrEntry struct {
	MediaType     string
	Title         string
	Year          int
	Status        string
	SourceType    string
	DeleteAt      *time.Time
	DaysRemaining *int
	RuleName      string
	Reason        string
	Scope         string
	SizeBytes     *int64
	TmdbID        string
	TvdbID        string
	ImdbID        string
	ServerItemIDs []reclaimerrServerID
}

type reclaimerrCacheState struct {
	mu      sync.Mutex
	sig     string
	fetched time.Time
	entries []reclaimerrEntry
}

func (c *reclaimerrCacheState) invalidate() {
	c.mu.Lock()
	c.sig = ""
	c.entries = nil
	c.mu.Unlock()
}

func normalizeReclaimerrURL(raw string) string {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return ""
	}
	u, err := url.Parse(raw)
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || u.Host == "" ||
		u.RawQuery != "" || u.Fragment != "" || u.User != nil {
		return ""
	}
	u.Path = strings.TrimRight(u.Path, "/")
	return u.String()
}

func normalizeReclaimerrToken(raw string) string {
	trimmed := strings.TrimSpace(raw)
	if trimmed == "" || strings.ContainsAny(trimmed, " \t\r\n") {
		return ""
	}
	return trimmed
}

func (s *Server) reclaimerrOn(cfg Config, caller Identity) bool {
	if _, ok := s.catalog.(ReclaimerrCatalog); !ok {
		return false
	}
	if !cfg.ReclaimerrEnabled || cfg.ReclaimerrURL == "" || cfg.ReclaimerrAPIToken == "" {
		return false
	}
	return !cfg.ReclaimerrAdminsOnly || caller.Admin
}

func (s *Server) reclaimerrRoutes() {
	s.mux.HandleFunc("GET /Moonfin/Reclaimerr/LeavingSoon", s.user(s.handleReclaimerrLeavingSoon))
	s.mux.HandleFunc("POST /Moonfin/Reclaimerr/Test", s.admin(s.handleReclaimerrTest))
}

func (s *Server) handleReclaimerrLeavingSoon(w http.ResponseWriter, r *http.Request) {
	ctx := r.Context()
	caller := callerOf(r)
	cfg := s.config(ctx)
	empty := M{"items": []any{}}

	catalog, ok := s.catalog.(ReclaimerrCatalog)
	if !ok || !s.reclaimerrOn(cfg, caller) {
		writeJSON(w, http.StatusOK, empty)
		return
	}

	entries, err := s.reclaimerrEntries(ctx, cfg)
	if err != nil {
		logError(r, "fetch leaving soon from Reclaimerr", err)
		writeJSON(w, http.StatusOK, empty)
		return
	}
	if len(entries) == 0 {
		writeJSON(w, http.StatusOK, empty)
		return
	}

	lookups := make([]ReclaimerrLookup, len(entries))
	for i, e := range entries {
		var ids []string
		for _, sid := range e.ServerItemIDs {
			if sid.ServerType == "" || strings.EqualFold(sid.ServerType, "plex") {
				ids = append(ids, sid.ItemID)
			}
		}
		lookups[i] = ReclaimerrLookup{
			Series:        e.MediaType == "series",
			ServerItemIDs: ids,
			TmdbID:        e.TmdbID,
			TvdbID:        e.TvdbID,
			ImdbID:        e.ImdbID,
		}
	}

	matchedKeys, err := catalog.ReclaimerrMatch(ctx, caller, lookups)
	if err != nil {
		logError(r, "match Reclaimerr entries against library", err)
		writeJSON(w, http.StatusOK, empty)
		return
	}

	type paired struct {
		key   string
		entry reclaimerrEntry
	}
	var ordered []paired
	seen := map[string]bool{}
	var fetchKeys []string
	for i, key := range matchedKeys {
		if key == "" || seen[key] {
			continue
		}
		seen[key] = true
		ordered = append(ordered, paired{key: key, entry: entries[i]})
		fetchKeys = append(fetchKeys, key)
		if len(ordered) >= reclaimerrMaxItems {
			break
		}
	}
	if len(fetchKeys) == 0 {
		writeJSON(w, http.StatusOK, empty)
		return
	}

	rawItems, err := catalog.SmartItems(ctx, caller, fetchKeys)
	if err != nil {
		logError(r, "read matched Reclaimerr items", err)
		writeJSON(w, http.StatusOK, empty)
		return
	}

	items := make([]M, 0, len(ordered))
	for _, p := range ordered {
		raw, ok := rawItems[p.key]
		if !ok {
			continue
		}
		var card M
		if err := json.Unmarshal(raw, &card); err != nil || card == nil {
			continue
		}
		attachReclaimerrMetadata(card, p.entry)
		items = append(items, card)
	}
	writeJSON(w, http.StatusOK, M{"items": items})
}

func (s *Server) handleReclaimerrTest(w http.ResponseWriter, r *http.Request) {
	var body struct {
		URL      string `json:"url"`
		APIToken string `json:"apiToken"`
	}
	_ = json.NewDecoder(r.Body).Decode(&body)

	cfg := s.config(r.Context())
	baseURL := normalizeReclaimerrURL(body.URL)
	if baseURL == "" {
		baseURL = cfg.ReclaimerrURL
	}
	token := normalizeReclaimerrToken(body.APIToken)
	if token == "" || token == secretMask {
		token = cfg.ReclaimerrAPIToken
	}
	if baseURL == "" || token == "" {
		writeJSON(w, http.StatusOK, M{"ok": false, "error": "Enter a valid http(s) Reclaimerr URL and API token."})
		return
	}

	s.reclaimerrCache.invalidate()
	version := s.fetchReclaimerrVersion(r.Context(), baseURL)

	now := time.Now().UTC()
	status, raw, err := s.reclaimerrGet(r.Context(), baseURL+"/api/v1/leaving-soon?page=1&per_page=1", token)
	defaultCandidate := false
	if err == nil && (status == http.StatusNotFound || status == http.StatusMethodNotAllowed) {
		defaultCandidate = true
		status, raw, err = s.reclaimerrGet(r.Context(), baseURL+"/api/v1/candidates?page=1&per_page=1", token)
	}
	if err != nil {
		writeJSON(w, http.StatusOK, M{"ok": false, "version": version, "error": "Could not reach Reclaimerr: " + err.Error()})
		return
	}
	if status == http.StatusUnauthorized || status == http.StatusForbidden {
		writeJSON(w, http.StatusOK, M{"ok": false, "version": version, "error": fmt.Sprintf("Reclaimerr rejected the API token (%d).", status)})
		return
	}
	if status < 200 || status >= 300 {
		writeJSON(w, http.StatusOK, M{"ok": false, "version": version, "error": fmt.Sprintf("Reclaimerr returned HTTP %d.", status)})
		return
	}
	items, _, total, ok := parseReclaimerrPage(raw, now, defaultCandidate, 1, 1)
	if !ok {
		writeJSON(w, http.StatusOK, M{"ok": false, "version": version, "error": "Reclaimerr did not return valid JSON."})
		return
	}
	count := len(items)
	if total != nil {
		count = *total
	}
	writeJSON(w, http.StatusOK, M{"ok": true, "version": version, "itemCount": count})
}

func (s *Server) reclaimerrEntries(ctx context.Context, cfg Config) ([]reclaimerrEntry, error) {
	sig := fmt.Sprintf("%s\n%s\n%t", cfg.ReclaimerrURL, cfg.ReclaimerrAPIToken, cfg.ReclaimerrIncludeCandidates)
	ttl := time.Duration(cfg.ReclaimerrCacheMinutes) * time.Minute

	s.reclaimerrCache.mu.Lock()
	if ttl > 0 && s.reclaimerrCache.sig == sig && s.reclaimerrCache.entries != nil && time.Since(s.reclaimerrCache.fetched) < ttl {
		cached := s.reclaimerrCache.entries
		s.reclaimerrCache.mu.Unlock()
		return cached, nil
	}
	s.reclaimerrCache.mu.Unlock()

	now := time.Now().UTC()
	leavingSoon, supported, err := s.fetchReclaimerrPaged(ctx, cfg.ReclaimerrURL, cfg.ReclaimerrAPIToken, "/api/v1/leaving-soon", false, now, true)
	if err != nil {
		return nil, err
	}
	var candidates []reclaimerrEntry
	if cfg.ReclaimerrIncludeCandidates || !supported {
		c, _, err := s.fetchReclaimerrPaged(ctx, cfg.ReclaimerrURL, cfg.ReclaimerrAPIToken, "/api/v1/candidates", true, now, supported)
		if err != nil {
			return nil, err
		}
		candidates = c
	}

	merged := mergeAndSortReclaimerr(leavingSoon, candidates, now)
	s.reclaimerrCache.mu.Lock()
	s.reclaimerrCache.sig = sig
	s.reclaimerrCache.fetched = time.Now()
	s.reclaimerrCache.entries = merged
	s.reclaimerrCache.mu.Unlock()
	return merged, nil
}

func (s *Server) fetchReclaimerrVersion(ctx context.Context, baseURL string) string {
	status, raw, err := s.reclaimerrGet(ctx, baseURL+"/api/version", "")
	if err != nil || status < 200 || status >= 300 {
		return ""
	}
	var v any
	if json.Unmarshal(raw, &v) != nil {
		return ""
	}
	if s, ok := v.(string); ok {
		return strings.TrimSpace(s)
	}
	if m, ok := v.(map[string]any); ok {
		for _, k := range []string{"version", "app_version", "reclaimerr_version"} {
			if val := strings.TrimSpace(str(m[k])); val != "" {
				return val
			}
		}
		if sys, ok := m["system"].(map[string]any); ok {
			return strings.TrimSpace(str(sys["version"]))
		}
	}
	return ""
}

func (s *Server) fetchReclaimerrPaged(
	ctx context.Context,
	baseURL, token, path string,
	defaultCandidate bool,
	now time.Time,
	allowNotFound bool,
) ([]reclaimerrEntry, bool, error) {
	var all []reclaimerrEntry
	for page := 1; page <= reclaimerrMaxPages; page++ {
		endpoint := fmt.Sprintf("%s%s?page=%d&per_page=%d", baseURL, path, page, reclaimerrPageSize)
		status, raw, err := s.reclaimerrGet(ctx, endpoint, token)
		if err != nil {
			return nil, false, err
		}
		if (status == http.StatusNotFound || status == http.StatusMethodNotAllowed) && page == 1 && allowNotFound {
			return nil, false, nil
		}
		if (status == http.StatusUnauthorized || status == http.StatusForbidden) && allowNotFound {
			return nil, false, nil
		}
		if status < 200 || status >= 300 {
			return nil, false, fmt.Errorf("reclaimerr %s returned HTTP %d", path, status)
		}
		items, hasMore, _, ok := parseReclaimerrPage(raw, now, defaultCandidate, page, reclaimerrPageSize)
		if !ok {
			return nil, false, fmt.Errorf("reclaimerr %s returned invalid JSON", path)
		}
		all = append(all, items...)
		if !hasMore || len(items) == 0 {
			break
		}
	}
	return all, true, nil
}

func (s *Server) reclaimerrGet(ctx context.Context, targetURL, token string) (int, []byte, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, targetURL, nil)
	if err != nil {
		return 0, nil, err
	}
	req.Header.Set("Accept", "application/json")
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	client := &http.Client{Timeout: 15 * time.Second}
	resp, err := client.Do(req)
	if err != nil {
		return 0, nil, err
	}
	defer resp.Body.Close()
	body, err := io.ReadAll(io.LimitReader(resp.Body, 8<<20))
	return resp.StatusCode, body, err
}

func attachReclaimerrMetadata(card M, e reclaimerrEntry) {
	card["ReclaimerrStatus"] = e.Status
	if e.DeleteAt != nil {
		card["ReclaimerrDeleteAt"] = e.DeleteAt.UTC().Format(time.RFC3339)
	}
	if e.DaysRemaining != nil {
		card["ReclaimerrDaysRemaining"] = *e.DaysRemaining
	}
	if e.SourceType != "" {
		card["ReclaimerrSource"] = e.SourceType
	}
	if e.RuleName != "" {
		card["ReclaimerrRuleName"] = e.RuleName
	}
	if e.Reason != "" {
		card["ReclaimerrReason"] = e.Reason
	}
	if e.Scope != "" {
		card["ReclaimerrScope"] = e.Scope
	}
	if e.SizeBytes != nil {
		card["ReclaimerrSizeBytes"] = *e.SizeBytes
	}
}

func parseReclaimerrPage(raw []byte, now time.Time, defaultCandidate bool, reqPage, reqSize int) ([]reclaimerrEntry, bool, *int, bool) {
	var parsed any
	if err := json.Unmarshal(raw, &parsed); err != nil {
		return nil, false, nil, false
	}

	var list []any
	var rootObj map[string]any
	switch v := parsed.(type) {
	case []any:
		list = v
	case map[string]any:
		rootObj = v
		for _, k := range []string{"items", "candidates", "results", "data", "leaving_soon"} {
			if arr, ok := v[k].([]any); ok {
				list = arr
				break
			}
		}
	default:
		return nil, false, nil, false
	}

	entries := make([]reclaimerrEntry, 0, len(list))
	for _, elem := range list {
		if m, ok := elem.(map[string]any); ok {
			if e, keep := parseReclaimerrItem(m, now, defaultCandidate); keep {
				entries = append(entries, e)
			}
		}
	}

	var total *int
	hasMore := false
	if rootObj != nil {
		if t, ok := reclaimerrInt(rootObj, "total", "total_count", "count"); ok {
			total = &t
		}
		pages, hasPages := reclaimerrInt(rootObj, "pages", "total_pages")
		curPage, hasCur := reclaimerrInt(rootObj, "page")
		if !hasCur {
			curPage = reqPage
		}
		if hn, ok := reclaimerrBool(rootObj, "has_next", "has_more"); ok {
			hasMore = hn
		} else if hasPages {
			hasMore = curPage < pages
		} else if total != nil && reqSize > 0 {
			hasMore = curPage*reqSize < *total
		} else {
			hasMore = reqSize > 0 && len(list) >= reqSize
		}
	}
	return entries, hasMore, total, true
}

func parseReclaimerrItem(item map[string]any, now time.Time, defaultCandidate bool) (reclaimerrEntry, bool) {
	for _, flag := range []string{"is_protected", "protected", "skipped", "is_blocked", "blocked"} {
		if v, ok := item[flag].(bool); ok && v {
			return reclaimerrEntry{}, false
		}
	}
	rawState := reclaimerrStr(item, "status", "state")
	switch strings.ToLower(rawState) {
	case "deleted", "completed", "cancelled", "canceled", "denied", "rejected", "protected", "skipped", "ignored":
		return reclaimerrEntry{}, false
	}

	contexts := []map[string]any{item}
	for _, nested := range []string{"scope", "media", "item", "media_item", "target", "ids", "external_ids"} {
		if m, ok := item[nested].(map[string]any); ok {
			contexts = append(contexts, m)
		}
	}

	rawType := firstReclaimerrStr(contexts, "media_type", "mediaType", "type", "item_type", "kind")
	scopeKind := reclaimerrStr(item, "scope")
	if scopeKind == "" {
		scopeKind = firstReclaimerrStr(contexts, "scope_type", "scopeType", "target_type")
	}
	mediaType := normalizeReclaimerrMediaType(rawType, scopeKind)
	if mediaType == "" {
		return reclaimerrEntry{}, false
	}

	title := firstReclaimerrStr(contexts, "series_title", "seriesTitle", "show_title", "title", "name")
	year, _ := firstReclaimerrInt(contexts, "year", "production_year", "release_year")
	tmdbID := normalizeReclaimerrNumID(firstReclaimerrID(contexts, "tmdb_id", "tmdbId", "series_tmdb_id", "seriesTmdbId"))
	tvdbID := normalizeReclaimerrNumID(firstReclaimerrID(contexts, "tvdb_id", "tvdbId", "series_tvdb_id", "seriesTvdbId"))
	imdbID := normalizeReclaimerrImdb(firstReclaimerrStr(contexts, "imdb_id", "imdbId", "series_imdb_id"))
	serverIDs := extractReclaimerrServerIDs(item, contexts)

	if len(serverIDs) == 0 && tmdbID == "" && tvdbID == "" && imdbID == "" && title == "" {
		return reclaimerrEntry{}, false
	}

	deleteAt := firstReclaimerrDate(contexts,
		"delete_at", "deleteAt", "scheduled_delete_at", "scheduledDeleteAt",
		"scheduled_for", "scheduledFor", "scheduled_date", "scheduledDate",
		"auto_delete_at", "autoDeleteAt", "auto_delete_eligible_at", "autoDeleteEligibleAt",
		"eligible_at", "eligibleAt", "expires_at", "expiresAt")

	var daysRemaining *int
	if deleteAt != nil {
		d := computeReclaimerrDays(*deleteAt, now)
		daysRemaining = &d
	} else if d, ok := firstReclaimerrInt(contexts, "days_remaining", "daysRemaining", "days_until_delete", "daysUntilDelete", "days_left", "daysLeft"); ok {
		if d < 0 {
			d = 0
		}
		daysRemaining = &d
	}

	sourceType := firstReclaimerrStr(contexts, "source_type", "sourceType", "source", "origin")
	status := "candidate"
	if deleteAt != nil || daysRemaining != nil {
		status = "scheduled"
	} else {
		ls := strings.ToLower(sourceType)
		lst := strings.ToLower(rawState)
		if strings.Contains(ls, "scheduled") || strings.Contains(ls, "delete_request") || strings.Contains(ls, "approved") ||
			lst == "scheduled" || lst == "pending_deletion" || lst == "approved" {
			status = "scheduled"
		}
	}
	if sourceType == "" && defaultCandidate {
		sourceType = "candidate"
	}

	ruleName := firstReclaimerrStr(contexts, "rule_name", "ruleName", "matched_rule", "rule")
	if ruleName == "" {
		if ro, ok := item["rule"].(map[string]any); ok {
			ruleName = reclaimerrStr(ro, "name", "title")
		}
	}
	if ruleName == "" {
		if rules, ok := item["rules"].([]any); ok {
			for _, r := range rules {
				if s, ok := r.(string); ok && strings.TrimSpace(s) != "" {
					ruleName = strings.TrimSpace(s)
					break
				}
				if rm, ok := r.(map[string]any); ok {
					if name := reclaimerrStr(rm, "name", "title"); name != "" {
						ruleName = name
						break
					}
				}
			}
		}
	}

	reason := firstReclaimerrStr(contexts, "reason", "description", "note")
	sizeBytes := firstReclaimerrInt64(contexts, "size_bytes", "sizeBytes", "media_size_bytes", "mediaSizeBytes", "file_size_bytes")
	scopeLabel := buildReclaimerrScope(contexts, rawType, scopeKind)

	return reclaimerrEntry{
		MediaType:     mediaType,
		Title:         title,
		Year:          year,
		Status:        status,
		SourceType:    sourceType,
		DeleteAt:      deleteAt,
		DaysRemaining: daysRemaining,
		RuleName:      ruleName,
		Reason:        reason,
		Scope:         scopeLabel,
		SizeBytes:     sizeBytes,
		TmdbID:        tmdbID,
		TvdbID:        tvdbID,
		ImdbID:        imdbID,
		ServerItemIDs: serverIDs,
	}, true
}

func computeReclaimerrDays(deleteAt, now time.Time) int {
	dy, dm, dd := deleteAt.UTC().Date()
	ny, nm, nd := now.UTC().Date()
	dDay := time.Date(dy, dm, dd, 0, 0, 0, 0, time.UTC)
	nDay := time.Date(ny, nm, nd, 0, 0, 0, 0, time.UTC)
	days := int(dDay.Sub(nDay) / (24 * time.Hour))
	if days < 0 {
		return 0
	}
	return days
}

func normalizeReclaimerrMediaType(rawType, scopeKind string) string {
	token := strings.ToLower(strings.TrimSpace(rawType))
	if token == "" {
		token = strings.ToLower(strings.TrimSpace(scopeKind))
	}
	switch token {
	case "movie", "movies", "film", "movie_version":
		return "movie"
	case "series", "show", "shows", "tv", "season", "episode":
		return "series"
	default:
		return ""
	}
}

func buildReclaimerrScope(contexts []map[string]any, rawType, scopeKind string) string {
	season, hasSeason := firstReclaimerrInt(contexts, "season_number", "seasonNumber", "season")
	episode, hasEpisode := firstReclaimerrInt(contexts, "episode_number", "episodeNumber", "episode")
	if hasSeason && hasEpisode {
		return fmt.Sprintf("S%02dE%02d", season, episode)
	}
	if hasSeason {
		return fmt.Sprintf("S%02d", season)
	}
	tok := strings.ToLower(strings.TrimSpace(scopeKind))
	if tok == "" {
		tok = strings.ToLower(strings.TrimSpace(rawType))
	}
	return tok
}

func extractReclaimerrServerIDs(root map[string]any, contexts []map[string]any) []reclaimerrServerID {
	var out []reclaimerrServerID
	add := func(serverType, rawID string) {
		rawID = strings.TrimSpace(rawID)
		if rawID == "" {
			return
		}
		if idx := strings.Index(rawID, "://"); idx > 0 {
			scheme := strings.ToLower(rawID[:idx])
			rest := strings.TrimSpace(rawID[idx+3:])
			if scheme == "plex" || scheme == "jellyfin" || scheme == "emby" {
				if serverType == "" {
					serverType = scheme
				}
				rawID = rest
			}
		}
		if rawID == "" {
			return
		}
		cand := reclaimerrServerID{ServerType: strings.ToLower(serverType), ItemID: rawID}
		if !slices.Contains(out, cand) {
			out = append(out, cand)
		}
	}

	for _, ctx := range contexts {
		st := reclaimerrStr(ctx, "server_type", "serverType", "media_server_type", "provider")
		add(st, reclaimerrID(ctx, "series_media_server_item_id", "series_server_item_id"))
		add("jellyfin", reclaimerrID(ctx, "jellyfin_item_id", "jellyfinId", "jellyfin_id"))
		add("emby", reclaimerrID(ctx, "emby_item_id", "embyId", "emby_id"))
		add("plex", reclaimerrID(ctx, "plex_rating_key", "rating_key", "plex_id"))
		add(st, reclaimerrID(ctx, "media_server_item_id", "mediaServerItemId", "server_item_id", "serverItemId", "provider_item_id"))
	}

	for _, arrName := range []string{"media_server_items", "mediaServerItems", "server_items", "targets"} {
		arr, ok := root[arrName].([]any)
		if !ok {
			continue
		}
		for _, elem := range arr {
			m, ok := elem.(map[string]any)
			if !ok {
				continue
			}
			st := reclaimerrStr(m, "server_type", "serverType", "type")
			id := reclaimerrID(m, "series_item_id", "media_server_item_id", "item_id", "itemId", "rating_key")
			add(st, id)
		}
	}
	return out
}

func mergeAndSortReclaimerr(leavingSoon, candidates []reclaimerrEntry, now time.Time) []reclaimerrEntry {
	var merged []reclaimerrEntry
	for _, e := range append(append([]reclaimerrEntry(nil), leavingSoon...), candidates...) {
		idx := -1
		for i := range merged {
			if sameReclaimerrMedia(merged[i], e) {
				idx = i
				break
			}
		}
		if idx < 0 {
			merged = append(merged, e)
		} else {
			merged[idx] = mergeReclaimerrEntries(merged[idx], e, now)
		}
	}

	slices.SortStableFunc(merged, func(a, b reclaimerrEntry) int {
		aHas := a.DeleteAt != nil || a.DaysRemaining != nil
		bHas := b.DeleteAt != nil || b.DaysRemaining != nil
		if aHas != bHas {
			if aHas {
				return -1
			}
			return 1
		}
		if a.DeleteAt != nil && b.DeleteAt != nil {
			if a.DeleteAt.Before(*b.DeleteAt) {
				return -1
			}
			if a.DeleteAt.After(*b.DeleteAt) {
				return 1
			}
		} else if a.DaysRemaining != nil && b.DaysRemaining != nil && *a.DaysRemaining != *b.DaysRemaining {
			if *a.DaysRemaining < *b.DaysRemaining {
				return -1
			}
			return 1
		}
		if (a.Status == "scheduled") != (b.Status == "scheduled") {
			if a.Status == "scheduled" {
				return -1
			}
			return 1
		}
		return strings.Compare(strings.ToLower(a.Title), strings.ToLower(b.Title))
	})
	return merged
}

func sameReclaimerrMedia(a, b reclaimerrEntry) bool {
	if a.MediaType != b.MediaType {
		return false
	}
	if a.TmdbID != "" && b.TmdbID != "" {
		return a.TmdbID == b.TmdbID
	}
	if a.TvdbID != "" && b.TvdbID != "" {
		return a.TvdbID == b.TvdbID
	}
	if a.ImdbID != "" && b.ImdbID != "" {
		return strings.EqualFold(a.ImdbID, b.ImdbID)
	}
	for _, idA := range a.ServerItemIDs {
		if slices.Contains(b.ServerItemIDs, idA) {
			return true
		}
	}
	if a.Title != "" && b.Title != "" && strings.EqualFold(a.Title, b.Title) &&
		(a.Year == 0 || b.Year == 0 || a.Year == b.Year) {
		return true
	}
	return false
}

func mergeReclaimerrEntries(a, b reclaimerrEntry, now time.Time) reclaimerrEntry {
	var earliest *time.Time
	switch {
	case a.DeleteAt != nil && b.DeleteAt != nil:
		if a.DeleteAt.Before(*b.DeleteAt) {
			t := *a.DeleteAt
			earliest = &t
		} else {
			t := *b.DeleteAt
			earliest = &t
		}
	case a.DeleteAt != nil:
		t := *a.DeleteAt
		earliest = &t
	case b.DeleteAt != nil:
		t := *b.DeleteAt
		earliest = &t
	}

	var days *int
	if earliest != nil {
		d := computeReclaimerrDays(*earliest, now)
		days = &d
	} else if a.DaysRemaining != nil && b.DaysRemaining != nil {
		d := min(*a.DaysRemaining, *b.DaysRemaining)
		days = &d
	} else if a.DaysRemaining != nil {
		d := *a.DaysRemaining
		days = &d
	} else if b.DaysRemaining != nil {
		d := *b.DaysRemaining
		days = &d
	}

	primary, secondary := a, b
	if b.DeleteAt != nil && (a.DeleteAt == nil || b.DeleteAt.Before(*a.DeleteAt)) {
		primary, secondary = b, a
	}

	status := "candidate"
	if earliest != nil || days != nil || a.Status == "scheduled" || b.Status == "scheduled" {
		status = "scheduled"
	}

	ids := append([]reclaimerrServerID(nil), a.ServerItemIDs...)
	for _, id := range b.ServerItemIDs {
		if !slices.Contains(ids, id) {
			ids = append(ids, id)
		}
	}

	size := primary.SizeBytes
	if size == nil {
		size = secondary.SizeBytes
	} else if secondary.SizeBytes != nil && *secondary.SizeBytes > *size {
		v := *secondary.SizeBytes
		size = &v
	}

	pick := func(x, y string) string {
		if x != "" {
			return x
		}
		return y
	}
	year := primary.Year
	if year == 0 {
		year = secondary.Year
	}

	return reclaimerrEntry{
		MediaType:     primary.MediaType,
		Title:         pick(primary.Title, secondary.Title),
		Year:          year,
		Status:        status,
		SourceType:    pick(primary.SourceType, secondary.SourceType),
		DeleteAt:      earliest,
		DaysRemaining: days,
		RuleName:      pick(primary.RuleName, secondary.RuleName),
		Reason:        pick(primary.Reason, secondary.Reason),
		Scope:         pick(primary.Scope, secondary.Scope),
		SizeBytes:     size,
		TmdbID:        pick(primary.TmdbID, secondary.TmdbID),
		TvdbID:        pick(primary.TvdbID, secondary.TvdbID),
		ImdbID:        pick(primary.ImdbID, secondary.ImdbID),
		ServerItemIDs: ids,
	}
}

func reclaimerrStr(m map[string]any, keys ...string) string {
	for _, k := range keys {
		if s, ok := m[k].(string); ok {
			if trimmed := strings.TrimSpace(s); trimmed != "" {
				return trimmed
			}
		}
	}
	return ""
}

func reclaimerrID(m map[string]any, keys ...string) string {
	for _, k := range keys {
		switch v := m[k].(type) {
		case string:
			if trimmed := strings.TrimSpace(v); trimmed != "" {
				return trimmed
			}
		case float64:
			if v > 0 {
				return strconv.FormatInt(int64(v), 10)
			}
		}
	}
	return ""
}

func reclaimerrInt(m map[string]any, keys ...string) (int, bool) {
	for _, k := range keys {
		switch v := m[k].(type) {
		case float64:
			return int(v), true
		case int:
			return v, true
		case string:
			if n, err := strconv.Atoi(strings.TrimSpace(v)); err == nil {
				return n, true
			}
		}
	}
	return 0, false
}

func reclaimerrBool(m map[string]any, keys ...string) (bool, bool) {
	for _, k := range keys {
		if v, ok := m[k].(bool); ok {
			return v, true
		}
	}
	return false, false
}

func firstReclaimerrStr(contexts []map[string]any, keys ...string) string {
	for _, c := range contexts {
		if v := reclaimerrStr(c, keys...); v != "" {
			return v
		}
	}
	return ""
}

func firstReclaimerrID(contexts []map[string]any, keys ...string) string {
	for _, c := range contexts {
		if v := reclaimerrID(c, keys...); v != "" {
			return v
		}
	}
	return ""
}

func firstReclaimerrInt(contexts []map[string]any, keys ...string) (int, bool) {
	for _, c := range contexts {
		if v, ok := reclaimerrInt(c, keys...); ok {
			return v, true
		}
	}
	return 0, false
}

func firstReclaimerrInt64(contexts []map[string]any, keys ...string) *int64 {
	for _, c := range contexts {
		for _, k := range keys {
			switch v := c[k].(type) {
			case float64:
				if v >= 0 {
					n := int64(v)
					return &n
				}
			case string:
				if n, err := strconv.ParseInt(strings.TrimSpace(v), 10, 64); err == nil && n >= 0 {
					return &n
				}
			}
		}
	}
	return nil
}

func firstReclaimerrDate(contexts []map[string]any, keys ...string) *time.Time {
	layouts := []string{
		time.RFC3339Nano,
		time.RFC3339,
		"2006-01-02T15:04:05",
		"2006-01-02 15:04:05",
		"2006-01-02",
	}
	for _, c := range contexts {
		for _, k := range keys {
			raw := reclaimerrStr(c, k)
			if raw == "" {
				continue
			}
			for _, layout := range layouts {
				if t, err := time.Parse(layout, raw); err == nil {
					utc := t.UTC()
					return &utc
				}
			}
		}
	}
	return nil
}

func normalizeReclaimerrNumID(raw string) string {
	if raw == "" {
		return ""
	}
	n, err := strconv.ParseInt(strings.TrimSpace(raw), 10, 64)
	if err != nil || n <= 0 {
		return ""
	}
	return strconv.FormatInt(n, 10)
}

func normalizeReclaimerrImdb(raw string) string {
	raw = strings.TrimSpace(raw)
	if len(raw) > 2 && strings.HasPrefix(strings.ToLower(raw), "tt") {
		return strings.ToLower(raw)
	}
	return ""
}
