package api

import (
	"cmp"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"log/slog"
	"maps"
	"net/http"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
)

// Every notification source sends through sendNotification, which drops
// repeats, keeps a history, tells open apps over the settings stream, and
// pushes to phones unless the account is in quiet hours. Pushes held for quiet
// hours go out as one summary when the hours end.

const (
	catRequest             = "request"
	catRequestApproved     = "requestApproved"
	catRequestDeclined     = "requestDeclined"
	catRequestAvailable    = "requestAvailable"
	catRequestFailed       = "requestFailed"
	catRequestAutoApproved = "requestAutoApproved"
	catIssueCreated        = "issueCreated"
	catIssueComment        = "issueComment"
	catIssueResolved       = "issueResolved"
	catIssueReopened       = "issueReopened"
	catNewMedia            = "newMedia"
	catNewMediaSummary     = "newMediaSummary"
	catCalendar            = "calendar"
	catMessage             = "message"
	catTest                = "test"
	catQuietSummary        = "quietSummary"
	catKidsAsk             = "kidsAsk"
)

// channelFor is the Android channel a category is posted to. The app creates
// these, and "seerr_notifications" is its manifest default, so an older app
// still shows the push there.
func channelFor(category string) string {
	switch category {
	case catRequest, catRequestFailed, catRequestAutoApproved, catKidsAsk:
		return "moonfin_requests"
	case catRequestApproved, catRequestDeclined, catRequestAvailable:
		return "moonfin_request_updates"
	case catIssueCreated, catIssueComment, catIssueResolved, catIssueReopened:
		return "moonfin_issues"
	case catNewMedia, catNewMediaSummary:
		return "moonfin_new_media"
	case catCalendar:
		return "moonfin_reminders"
	case catMessage:
		return "moonfin_messages"
	}
	return "seerr_notifications"
}

type notifyTemplate struct {
	Key          string   `json:"key"`
	Category     string   `json:"category"`
	Label        string   `json:"label"`
	Title        string   `json:"title"`
	Body         string   `json:"body"`
	Placeholders []string `json:"placeholders"`
}

// notifyTemplates is the wording admins can change, for each kind Moonbase
// sends.
var notifyTemplates = []notifyTemplate{
	{"request", catRequest, "New request", "New request", "{requester} requested {subject}", seerrPlaceholders("requester")},
	{"requestAutoApproved", catRequestAutoApproved, "Request approved automatically", "Request auto-approved", "{requester} requested {subject}", seerrPlaceholders("requester")},
	{"requestApproved", catRequestApproved, "Request approved", "Request approved", "{subject} was approved", seerrPlaceholders("requester")},
	{"requestDeclined", catRequestDeclined, "Request declined", "Request declined", "{subject} was declined", seerrPlaceholders("requester")},
	{"requestAvailable", catRequestAvailable, "Now available", "Now available", "[[{season_label} of ]]{subject} is now available", seerrPlaceholders("requester", "season", "season_label")},
	{"requestFailed", catRequestFailed, "Request failed", "Request failed", "{subject} couldn't be sent to Radarr or Sonarr", seerrPlaceholders("requester")},
	{"issueCreated", catIssueCreated, "New issue", "New issue", "{reporter} reported an issue with {subject}", seerrPlaceholders("reporter", "issue_type")},
	{"issueComment", catIssueComment, "Issue comment", "Issue comment", "{commenter} commented on {subject}[[: {comment}]]", seerrPlaceholders("reporter", "commenter", "comment", "issue_type")},
	{"issueResolved", catIssueResolved, "Issue resolved", "Issue resolved", "The issue with {subject} was resolved", seerrPlaceholders("reporter", "issue_type")},
	{"issueReopened", catIssueReopened, "Issue reopened", "Issue reopened", "The issue with {subject} was reopened", seerrPlaceholders("reporter", "issue_type")},
	{"newMovie", catNewMedia, "New movie", "New in library", "{title}[[ ({year})]] was added", []string{"title", "year"}},
	{"newEpisodes", catNewMedia, "New episodes", "New in library", "{series}: {episodes}", []string{"series", "episodes", "count"}},
	{"newMediaSummary", catNewMediaSummary, "Many new items", "New in library", "{count} new items were added to the library", []string{"count"}},
}

func seerrPlaceholders(extra ...string) []string {
	return append([]string{"subject", "event", "message", "media_type"}, extra...)
}

var (
	optionalSegment = regexp.MustCompile(`(?s)\[\[(.*?)\]\]`)
	placeholderName = regexp.MustCompile(`\{([a-z_]+)\}`)
	spaceRun        = regexp.MustCompile(`\s+`)
)

// fillTemplate puts values into text. "[[ ... ]]" is left out when a
// placeholder inside it has no value, and a placeholder the template doesn't
// know stays as typed so a typo shows up in a test.
func fillTemplate(text string, t notifyTemplate, values map[string]string) string {
	if strings.TrimSpace(text) == "" {
		return ""
	}
	value := func(name string) (string, bool) {
		if !slices.Contains(t.Placeholders, name) {
			return "", false
		}
		return strings.TrimSpace(values[name]), true
	}
	text = optionalSegment.ReplaceAllStringFunc(text, func(m string) string {
		inner := m[2 : len(m)-2]
		for _, p := range placeholderName.FindAllStringSubmatch(inner, -1) {
			if v, known := value(p[1]); known && v == "" {
				return ""
			}
		}
		return inner
	})
	text = placeholderName.ReplaceAllStringFunc(text, func(m string) string {
		if v, known := value(m[1 : len(m)-1]); known {
			return v
		}
		return m
	})
	return strings.TrimSpace(spaceRun.ReplaceAllString(text, " "))
}

// composeNotification is the category, title and body for a template key,
// in the admin's wording where that renders to something.
func composeNotification(cfg Config, key string, values map[string]string) (category, title, body string) {
	t := notifyTemplates[slices.IndexFunc(notifyTemplates, func(t notifyTemplate) bool { return t.Key == key })]
	custom := cfg.NotificationTemplates[key]
	title = cmp.Or(fillTemplate(custom.Title, t, values), fillTemplate(t.Title, t, values))
	body = cmp.Or(fillTemplate(custom.Body, t, values), fillTemplate(t.Body, t, values))
	return t.Category, title, body
}

// userNotification is one notification for one account. DedupeKey names what
// it's about when the route alone doesn't.
type userNotification struct {
	Category, Title, Body, Route string
	DedupeKey, Image             string
	// RequestID is a pending Seerr request the phone offers Approve and Deny for.
	RequestID string
	// NoInApp is for sources the app already shows on screen, and NoHistory
	// for ones that go stale.
	NoInApp, NoHistory bool
}

type notifyCenter struct {
	prefsMu   sync.Mutex
	historyMu sync.Mutex
	dedupe    notifyDedupe

	heldMu sync.Mutex
	// Held counts live in memory, so a restart during quiet hours loses the
	// summary push. The history still has every notification.
	held map[int]int
}

func (s *Server) sendNotification(ctx context.Context, userID int, n userNotification) {
	if !s.notify.on {
		return
	}
	now := time.Now().UTC()
	if !s.center.dedupe.shouldSend(userID, n.Category, n.DedupeKey, n.Route, now) {
		slog.InfoContext(ctx, "notify: dropped a repeat", "category", n.Category, "user", userID)
		return
	}
	historyID := ""
	if !n.NoHistory {
		historyID = newMessageID()
		item := historyItem{ID: historyID, Category: n.Category, Title: n.Title, Body: n.Body, Route: n.Route, Image: n.Image, CreatedUTC: now}
		if err := s.changeHistory(ctx, userID, func(h *notifyHistory) {
			h.Items = append([]historyItem{item}, h.Items[:min(len(h.Items), maxHistory-1)]...)
		}); err != nil {
			slog.WarnContext(ctx, "notify: save the history", "user", userID, "error", err)
		}
	}
	if !n.NoInApp {
		s.notifyUser(userID, inAppEvent(n, historyID))
	}
	if prefs, err := s.notifyPrefsOf(ctx, userID); err == nil && prefs.quietAt(now) {
		s.center.heldMu.Lock()
		if s.center.held == nil {
			s.center.held = map[int]int{}
		}
		s.center.held[userID]++
		s.center.heldMu.Unlock()
		return
	}
	s.pushToUser(ctx, userID, pushFor(n))
}

// inAppEvent keeps the "seerrNotification" type, so older apps still show it.
func inAppEvent(n userNotification, historyID string) M {
	event := M{"type": "seerrNotification", "category": n.Category, "title": n.Title, "body": n.Body, "route": n.Route}
	if historyID != "" {
		event["id"] = historyID
	}
	if n.Image != "" {
		event["image"] = n.Image
	}
	if n.RequestID != "" {
		event["requestId"] = n.RequestID
		event["kind"] = "request"
	}
	return event
}

func pushFor(n userNotification) pushMessage {
	return pushMessage{Title: n.Title, Body: n.Body, Route: n.Route, Category: n.Category, Image: n.Image,
		Tag: notifyTag(n.Category, n.DedupeKey, n.Route), RequestID: n.RequestID}
}

// notifyTag lets a newer push about the same thing replace the older one on
// the phone instead of stacking.
func notifyTag(category, key, route string) string {
	subject := cmp.Or(key, route)
	if subject == "" {
		return ""
	}
	sum := sha256.Sum256([]byte(category + ":" + subject))
	return hex.EncodeToString(sum[:16])
}

func (s *Server) releaseHeldLoop() {
	for range time.Tick(time.Minute) {
		s.releaseHeld(context.Background(), time.Now().UTC())
	}
}

func (s *Server) releaseHeld(ctx context.Context, now time.Time) {
	s.center.heldMu.Lock()
	var due map[int]int
	for userID, count := range s.center.held {
		if prefs, err := s.notifyPrefsOf(ctx, userID); err != nil || prefs.quietAt(now) {
			continue
		}
		if due == nil {
			due = map[int]int{}
		}
		due[userID] = count
		delete(s.center.held, userID)
	}
	s.center.heldMu.Unlock()
	for userID, count := range due {
		body := fmt.Sprintf("%d notifications came in during quiet hours", count)
		if count == 1 {
			body = "1 notification came in during quiet hours"
		}
		s.pushToUser(ctx, userID, pushMessage{Title: "While you were away", Body: body, Route: "/notifications", Category: catQuietSummary})
		slog.InfoContext(ctx, "notify: quiet hours ended, sent a summary", "user", userID, "count", count)
	}
}

// notifyDedupe drops the same notification about the same thing within a
// minute, and a second source announcing the same library item within 15
// minutes. A second batch from one source, like more episodes of one show,
// still goes out.
type notifyDedupe struct {
	mu      sync.Mutex
	sameKey map[string]time.Time
	items   map[string]seenItem
}

type seenItem struct {
	category string
	at       time.Time
}

const (
	sameKeyWindow     = time.Minute
	crossSourceWindow = 15 * time.Minute
)

func (d *notifyDedupe) shouldSend(userID int, category, key, route string, now time.Time) bool {
	d.mu.Lock()
	defer d.mu.Unlock()
	if d.sameKey == nil {
		d.sameKey, d.items = map[string]time.Time{}, map[string]seenItem{}
	}
	for k, at := range d.sameKey {
		if now.Sub(at) >= sameKeyWindow {
			delete(d.sameKey, k)
		}
	}
	for k, seen := range d.items {
		if now.Sub(seen.at) >= crossSourceWindow {
			delete(d.items, k)
		}
	}
	same := fmt.Sprintf("%d:%s:%s", userID, category, cmp.Or(key, route))
	if _, ok := d.sameKey[same]; ok {
		return false
	}
	itemKey := ""
	if strings.HasPrefix(route, "/item/") {
		itemKey = fmt.Sprintf("%d:%s", userID, route)
		if seen, ok := d.items[itemKey]; ok && seen.category != category {
			return false
		}
	}
	d.sameKey[same] = now
	if itemKey != "" {
		d.items[itemKey] = seenItem{category, now}
	}
	return true
}

// The account's choices. A nil field was never chosen, so the admin's
// default applies, then the built-in one.

const keyNotifyPrefs = "notify-prefs"

type notifyPrefs struct {
	NotifyOnNewRequests  *bool    `json:"notifyOnNewRequests,omitempty"`
	NotifyOnLibraryAdded *bool    `json:"notifyOnLibraryAdded,omitempty"`
	NotifyOnIssues       *bool    `json:"notifyOnIssues,omitempty"`
	NotifyOnNewMedia     *bool    `json:"notifyOnNewMedia,omitempty"`
	NotifyOnRecordings   *bool    `json:"notifyOnRecordings,omitempty"`
	NewMediaScope        string   `json:"newMediaScope,omitempty"`
	NewMediaLibraryIDs   []string `json:"newMediaLibraryIds,omitempty"`
	QuietHoursEnabled    *bool    `json:"quietHoursEnabled,omitempty"`
	QuietHoursStart      string   `json:"quietHoursStart,omitempty"`
	QuietHoursEnd        string   `json:"quietHoursEnd,omitempty"`
	UTCOffsetMinutes     *int     `json:"utcOffsetMinutes,omitempty"`
}

// notifyDefaults is the admin's starting point for each switch. Nil leaves
// the built-in default.
type notifyDefaults struct {
	NewRequests, LibraryAdded, Issues, NewMedia, Recordings *bool
	NewMediaScope                                           string
}

type effectivePrefs struct {
	NewRequests, LibraryAdded, Issues, NewMedia, Recordings bool
	NewMediaScope                                           string
	NewMediaLibraryIDs                                      []string
	QuietHours                                              bool
	QuietStart, QuietEnd                                    string
	UTCOffsetMinutes                                        int
}

func orDefault(choice, admin *bool, builtIn bool) bool {
	if choice != nil {
		return *choice
	}
	if admin != nil {
		return *admin
	}
	return builtIn
}

func resolvePrefs(p notifyPrefs, d notifyDefaults) effectivePrefs {
	e := effectivePrefs{
		NewRequests:        orDefault(p.NotifyOnNewRequests, d.NewRequests, true),
		LibraryAdded:       orDefault(p.NotifyOnLibraryAdded, d.LibraryAdded, true),
		Issues:             orDefault(p.NotifyOnIssues, d.Issues, true),
		NewMedia:           orDefault(p.NotifyOnNewMedia, d.NewMedia, false),
		Recordings:         orDefault(p.NotifyOnRecordings, d.Recordings, true),
		NewMediaScope:      cmp.Or(p.NewMediaScope, d.NewMediaScope, "all"),
		NewMediaLibraryIDs: p.NewMediaLibraryIDs,
		QuietHours:         p.QuietHoursEnabled != nil && *p.QuietHoursEnabled,
		QuietStart:         cmp.Or(p.QuietHoursStart, "22:00"),
		QuietEnd:           cmp.Or(p.QuietHoursEnd, "07:00"),
	}
	if e.NewMediaLibraryIDs == nil {
		e.NewMediaLibraryIDs = []string{}
	}
	if p.UTCOffsetMinutes != nil {
		e.UTCOffsetMinutes = *p.UTCOffsetMinutes
	}
	return e
}

func (e effectivePrefs) wantsLibrary(id string) bool {
	return len(e.NewMediaLibraryIDs) == 0 || slices.Contains(e.NewMediaLibraryIDs, id)
}

// quietAt is whether now falls inside the window on the account's clock. A
// window that ends before it starts runs past midnight, and one that starts
// and ends at the same minute is off.
func (e effectivePrefs) quietAt(now time.Time) bool {
	start, okStart := parseClock(e.QuietStart)
	end, okEnd := parseClock(e.QuietEnd)
	if !e.QuietHours || !okStart || !okEnd || start == end {
		return false
	}
	local := now.UTC().Add(time.Duration(e.UTCOffsetMinutes) * time.Minute)
	minute := local.Hour()*60 + local.Minute()
	if start < end {
		return minute >= start && minute < end
	}
	return minute >= start || minute < end
}

var clockPattern = regexp.MustCompile(`^(\d{1,2}):(\d{2})$`)

// parseClock reads "HH:mm" as minutes after midnight.
func parseClock(v string) (int, bool) {
	m := clockPattern.FindStringSubmatch(strings.TrimSpace(v))
	if m == nil {
		return 0, false
	}
	h, _ := strconv.Atoi(m[1])
	mm, _ := strconv.Atoi(m[2])
	if h > 23 || mm > 59 {
		return 0, false
	}
	return h*60 + mm, true
}

// applyPrefsUpdate copies the fields a save carries onto p, or says what's
// wrong with the save. Keys are lowercased as readBody leaves them.
func applyPrefsUpdate(p *notifyPrefs, in M) string {
	for _, b := range []struct {
		name string
		dst  **bool
	}{
		{"notifyOnNewRequests", &p.NotifyOnNewRequests}, {"notifyOnLibraryAdded", &p.NotifyOnLibraryAdded},
		{"notifyOnIssues", &p.NotifyOnIssues}, {"notifyOnNewMedia", &p.NotifyOnNewMedia},
		{"notifyOnRecordings", &p.NotifyOnRecordings}, {"quietHoursEnabled", &p.QuietHoursEnabled},
	} {
		switch v := in[strings.ToLower(b.name)].(type) {
		case nil:
		case bool:
			*b.dst = &v
		default:
			return b.name + " must be true or false"
		}
	}
	switch v := in["newmediascope"].(type) {
	case nil:
	case string:
		if v != "all" && v != "watching" {
			return "newMediaScope must be all or watching"
		}
		p.NewMediaScope = v
	default:
		return "newMediaScope must be all or watching"
	}
	switch v := in["newmedialibraryids"].(type) {
	case nil:
	case []any:
		ids := []string{}
		for _, raw := range v {
			id, ok := raw.(string)
			if id = strings.TrimSpace(id); !ok || id == "" || len(id) > 64 {
				return "newMediaLibraryIds must be library ids"
			}
			if !slices.Contains(ids, id) {
				ids = append(ids, id)
			}
		}
		if len(ids) > 500 {
			return "newMediaLibraryIds must be library ids"
		}
		p.NewMediaLibraryIDs = ids
	default:
		return "newMediaLibraryIds must be library ids"
	}
	for _, c := range []struct {
		name string
		dst  *string
	}{{"quietHoursStart", &p.QuietHoursStart}, {"quietHoursEnd", &p.QuietHoursEnd}} {
		switch v := in[strings.ToLower(c.name)].(type) {
		case nil:
		case string:
			if _, ok := parseClock(v); !ok {
				return c.name + " must be HH:mm"
			}
			*c.dst = strings.TrimSpace(v)
		default:
			return c.name + " must be HH:mm"
		}
	}
	switch v := in["utcoffsetminutes"].(type) {
	case nil:
	case float64:
		if v != float64(int(v)) || v < -14*60 || v > 14*60 {
			return "utcOffsetMinutes is out of range"
		}
		n := int(v)
		p.UTCOffsetMinutes = &n
	default:
		return "utcOffsetMinutes is out of range"
	}
	return ""
}

func (s *Server) loadNotifyPrefs(ctx context.Context) (map[string]notifyPrefs, error) {
	var all map[string]notifyPrefs
	_, err := s.loadJSON(ctx, keyNotifyPrefs, &all)
	return all, err
}

func (s *Server) notifyPrefsOf(ctx context.Context, userID int) (effectivePrefs, error) {
	all, err := s.loadNotifyPrefs(ctx)
	if err != nil {
		return effectivePrefs{}, err
	}
	return resolvePrefs(all[strconv.Itoa(userID)], s.config(ctx).NotifyDefaults), nil
}

// The account's recent notifications, newest first.

const maxHistory = 50

type notifyHistory struct {
	LastReadUTC *time.Time    `json:"lastReadUtc"`
	Items       []historyItem `json:"items"`
}

type historyItem struct {
	ID         string    `json:"id"`
	Category   string    `json:"category"`
	Title      string    `json:"title"`
	Body       string    `json:"body"`
	Route      string    `json:"route"`
	Image      string    `json:"image,omitempty"`
	CreatedUTC time.Time `json:"createdUtc"`
}

func (h notifyHistory) unread() int {
	n := 0
	for _, item := range h.Items {
		if h.LastReadUTC == nil || item.CreatedUTC.After(*h.LastReadUTC) {
			n++
		}
	}
	return n
}

func historyKey(userID int) string { return "notify-history-" + strconv.Itoa(userID) }

func (s *Server) loadHistory(ctx context.Context, userID int) (notifyHistory, error) {
	var h notifyHistory
	_, err := s.loadJSON(ctx, historyKey(userID), &h)
	if h.Items == nil {
		h.Items = []historyItem{}
	}
	return h, err
}

func (s *Server) changeHistory(ctx context.Context, userID int, change func(*notifyHistory)) error {
	s.center.historyMu.Lock()
	defer s.center.historyMu.Unlock()
	h, err := s.loadHistory(ctx, userID)
	if err != nil {
		return err
	}
	change(&h)
	return s.saveJSON(ctx, historyKey(userID), h)
}

func (s *Server) notifyCenterRoutes() {
	if !s.notify.on {
		return
	}
	m := s.mux
	m.HandleFunc("GET /Moonfin/Notifications/Prefs", s.user(s.handleGetNotifyPrefs))
	m.HandleFunc("POST /Moonfin/Notifications/Prefs", s.user(s.handleSaveNotifyPrefs))
	m.HandleFunc("GET /Moonfin/Notifications/History", s.user(s.handleGetHistory))
	m.HandleFunc("POST /Moonfin/Notifications/History/Read", s.user(s.handleReadHistory))
	m.HandleFunc("DELETE /Moonfin/Notifications/History", s.user(s.handleClearHistory))
	m.HandleFunc("GET /Moonfin/Notifications/Templates", s.admin(s.handleNotifyTemplates))
	m.HandleFunc("POST /Moonfin/Notifications/KidsAsk", s.user(s.handleOpenKidsAsk))
	m.HandleFunc("GET /Moonfin/Notifications/KidsAsk/{id}", s.user(s.handleGetKidsAsk))
	m.HandleFunc("POST /Moonfin/Notifications/KidsAsk/{id}", s.user(s.handleAnswerKidsAsk))
	go s.releaseHeldLoop()
}

func (s *Server) handleGetNotifyPrefs(w http.ResponseWriter, r *http.Request) {
	e, err := s.notifyPrefsOf(r.Context(), callerOf(r).UserID)
	if err != nil {
		storageFailed(w, r, err)
		return
	}
	writeJSON(w, http.StatusOK, M{
		"notifyOnNewRequests": e.NewRequests, "notifyOnLibraryAdded": e.LibraryAdded, "notifyOnIssues": e.Issues,
		"notifyOnNewMedia": e.NewMedia, "notifyOnRecordings": e.Recordings, "newMediaScope": e.NewMediaScope,
		"newMediaLibraryIds": e.NewMediaLibraryIDs, "quietHoursEnabled": e.QuietHours,
		"quietHoursStart": e.QuietStart, "quietHoursEnd": e.QuietEnd,
	})
}

// handleSaveNotifyPrefs changes only the fields sent, so the ones the account
// never touched keep following the admin's defaults.
func (s *Server) handleSaveNotifyPrefs(w http.ResponseWriter, r *http.Request) {
	r.Body = http.MaxBytesReader(w, r.Body, 64<<10)
	in, err := readBody(r)
	if err != nil {
		writeJSON(w, http.StatusBadRequest, M{"error": "A JSON body is required"})
		return
	}
	ctx := r.Context()
	s.center.prefsMu.Lock()
	defer s.center.prefsMu.Unlock()
	all, err := s.loadNotifyPrefs(ctx)
	if err != nil {
		storageFailed(w, r, err)
		return
	}
	account := strconv.Itoa(callerOf(r).UserID)
	prefs := all[account]
	if refusal := applyPrefsUpdate(&prefs, in); refusal != "" {
		writeJSON(w, http.StatusBadRequest, M{"error": refusal})
		return
	}
	if all == nil {
		all = map[string]notifyPrefs{}
	}
	all[account] = prefs
	switch fits, err := s.saveWithin(ctx, keyNotifyPrefs, all); {
	case err != nil:
		storageFailed(w, r, err)
	case !fits:
		writeJSON(w, http.StatusBadRequest, M{"error": "Moonbase can't keep any more notification choices"})
	default:
		writeJSON(w, http.StatusOK, M{"success": true})
	}
}

func (s *Server) handleGetHistory(w http.ResponseWriter, r *http.Request) {
	h, err := s.loadHistory(r.Context(), callerOf(r).UserID)
	if err != nil {
		storageFailed(w, r, err)
		return
	}
	limit := maxHistory
	if n, err := strconv.Atoi(r.URL.Query().Get("limit")); err == nil {
		limit = min(max(n, 1), maxHistory)
	}
	writeJSON(w, http.StatusOK, M{"items": h.Items[:min(limit, len(h.Items))], "unreadCount": h.unread(), "lastReadUtc": h.LastReadUTC})
}

func (s *Server) handleReadHistory(w http.ResponseWriter, r *http.Request) {
	now := time.Now().UTC()
	if err := s.changeHistory(r.Context(), callerOf(r).UserID, func(h *notifyHistory) { h.LastReadUTC = &now }); err != nil {
		storageFailed(w, r, err)
		return
	}
	writeJSON(w, http.StatusOK, M{"success": true})
}

func (s *Server) handleClearHistory(w http.ResponseWriter, r *http.Request) {
	if err := s.changeHistory(r.Context(), callerOf(r).UserID, func(h *notifyHistory) { *h = notifyHistory{} }); err != nil {
		storageFailed(w, r, err)
		return
	}
	writeJSON(w, http.StatusOK, M{"success": true})
}

func (s *Server) handleNotifyTemplates(w http.ResponseWriter, _ *http.Request) {
	writeJSON(w, http.StatusOK, notifyTemplates)
}

// notifyCandidates is every account a notification could reach: those with
// saved choices or a registered phone.
func (s *Server) notifyCandidates(ctx context.Context) ([]int, error) {
	prefs, err := s.loadNotifyPrefs(ctx)
	if err != nil {
		return nil, err
	}
	devices, err := s.loadDevices(ctx)
	if err != nil {
		return nil, err
	}
	var ids []int
	for _, account := range append(slices.Collect(maps.Keys(prefs)), slices.Collect(maps.Keys(devices))...) {
		if id, err := strconv.Atoi(account); err == nil && !slices.Contains(ids, id) {
			ids = append(ids, id)
		}
	}
	return ids, nil
}
