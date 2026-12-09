package api

import (
	"bytes"
	"cmp"
	"context"
	"crypto/subtle"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net"
	"net/http"
	"net/url"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
)

// Seerr posts each request and issue event to its webhook here, and the people
// it concerns are found through the Seerr sign-ins Moonbase keeps, since Seerr
// knows them by its own user and display name.

const (
	seerrOwnerID             = 1
	seerrAdminBit            = 2
	seerrManageRequestsBit   = 16
	seerrManageIssuesBit     = 1048576
	seerrWebhookPath         = "/Moonfin/Seerr/Webhook"
	seerrWebhookHeader       = "X-Moonfin-Webhook-Secret"
	seerrWebhookSettingsPath = "settings/notifications/webhook"
	seerrIssuesRoute         = "/seerr/requests?tab=issues"
	keySeerrWebhookSecret    = "seerr-webhook-secret"
	maxSeerrWebhookBody      = 1 << 20
	// seerrWebhookTypes is the six request events and the four issue events.
	seerrWebhookTypes = 4062
	// seerrRetryWindow keeps busy sign-ins from asking Seerr's settings over
	// and over.
	seerrRetryWindow = 5 * time.Minute
	// seerrArrivalWindow is how far back an available title is looked for in
	// the library.
	seerrArrivalWindow = 7 * 24 * time.Hour
)

var seerrWebhookEvents = []string{
	"MEDIA_PENDING", "MEDIA_APPROVED", "MEDIA_AVAILABLE", "MEDIA_DECLINED", "MEDIA_FAILED", "MEDIA_AUTO_APPROVED",
	"ISSUE_CREATED", "ISSUE_COMMENT", "ISSUE_RESOLVED", "ISSUE_REOPENED",
}

// Seerr fills seerrPayloadTemplate in for each event and drops a {{block}} the
// event doesn't have.
const seerrPayloadTemplate = `{
    "notification_type": "{{notification_type}}",
    "event": "{{event}}",
    "subject": "{{subject}}",
    "message": "{{message}}",
    "image": "{{image}}",
    "notifyuser_username": "{{notifyuser_username}}",
    "{{media}}": {
        "media_type": "{{media_type}}",
        "tmdbId": "{{media_tmdbid}}",
        "tvdbId": "{{media_tvdbid}}",
        "status": "{{media_status}}"
    },
    "{{request}}": {
        "request_id": "{{request_id}}",
        "requestedBy_username": "{{requestedBy_username}}",
        "requestedBy_jellyfinUserId": "{{requestedBy_jellyfinUserId}}"
    },
    "{{issue}}": {
        "issue_id": "{{issue_id}}",
        "issue_type": "{{issue_type}}",
        "issue_status": "{{issue_status}}",
        "reportedBy_username": "{{reportedBy_username}}"
    },
    "{{comment}}": {
        "comment_message": "{{comment_message}}",
        "commentedBy_username": "{{commentedBy_username}}"
    },
    "{{extra}}": []
}`

func (s *Server) seerrWebhookRoutes() {
	if !s.notify.on {
		return
	}
	m := s.mux
	m.HandleFunc("POST "+seerrWebhookPath, s.handleSeerrWebhook)
	m.HandleFunc("GET /Moonfin/Notifications/WebhookInfo", s.admin(s.handleWebhookInfo))
	m.HandleFunc("POST /Moonfin/Notifications/Reprovision", s.admin(s.handleReprovision))
	// Seerr often starts alongside Moonbase, so it gets a moment first.
	time.AfterFunc(20*time.Second, func() { s.ensureSeerrWebhook(context.Background(), "", false) })
}

// handleSeerrWebhook takes Seerr's post, signed with the shared secret rather
// than a sign-in, and answers before the notifications go out.
func (s *Server) handleSeerrWebhook(w http.ResponseWriter, r *http.Request) {
	ctx := r.Context()
	presented := cmp.Or(r.URL.Query().Get("secret"), r.Header.Get(seerrWebhookHeader))
	secret, err := s.seerrWebhookSecret(ctx, false)
	if err != nil {
		storageFailed(w, r, err)
		return
	}
	if secret == "" || subtle.ConstantTimeCompare([]byte(secret), []byte(presented)) != 1 {
		w.WriteHeader(http.StatusUnauthorized)
		return
	}
	raw, err := io.ReadAll(io.LimitReader(r.Body, maxSeerrWebhookBody+1))
	if err != nil {
		w.WriteHeader(http.StatusBadRequest)
		return
	}
	if len(raw) > maxSeerrWebhookBody {
		writeJSON(w, http.StatusRequestEntityTooLarge, M{"error": "The payload is too large"})
		return
	}
	if len(bytes.TrimSpace(raw)) == 0 {
		w.WriteHeader(http.StatusOK)
		return
	}
	var event seerrEvent
	if json.Unmarshal(raw, &event) != nil {
		writeJSON(w, http.StatusBadRequest, M{"error": "Invalid JSON payload"})
		return
	}
	go s.handleSeerrEvent(context.WithoutCancel(ctx), event)
	w.WriteHeader(http.StatusOK)
}

// seerrEvent is a filled-in payload. Seerr sends every value as text, but a
// number is read too.
type seerrEvent map[string]any

func (e seerrEvent) obj(key string) seerrEvent {
	m, _ := e[key].(map[string]any)
	return m
}

func (e seerrEvent) str(key string) string {
	switch v := e[key].(type) {
	case string:
		return v
	case float64:
		return strconv.FormatFloat(v, 'f', -1, 64)
	}
	return ""
}

func (e seerrEvent) num(key string) (int, bool) {
	n, err := strconv.Atoi(strings.TrimSpace(e.str(key)))
	return n, err == nil
}

// seerrPerson is an account with a Seerr sign-in.
type seerrPerson struct {
	userID int
	seerrSession
}

type seerrPeople []seerrPerson

func (s *Server) seerrPeople(ctx context.Context) (seerrPeople, error) {
	s.seerrMu.Lock()
	defer s.seerrMu.Unlock()
	var all map[string]seerrSession
	if _, err := s.loadJSON(ctx, keySeerrSessions, &all); err != nil {
		return nil, err
	}
	var people seerrPeople
	for account, session := range all {
		if id, err := strconv.Atoi(account); err == nil && session.Cookie != "" {
			people = append(people, seerrPerson{id, session})
		}
	}
	slices.SortFunc(people, func(a, b seerrPerson) int { return a.userID - b.userID })
	return people, nil
}

// byName matches Seerr's display name, which is what its *_username values
// carry.
func (p seerrPeople) byName(name string) (int, bool) {
	name = strings.TrimSpace(name)
	if name == "" {
		return 0, false
	}
	for _, person := range p {
		if strings.EqualFold(person.DisplayName, name) {
			return person.userID, true
		}
	}
	return 0, false
}

func (p seerrPeople) bySeerrID(id int) (int, bool) {
	for _, person := range p {
		if person.SeerrUserID == id {
			return person.userID, true
		}
	}
	return 0, false
}

// requester is whoever made the request. Availability and decision events
// carry notifyuser rather than a full request block.
func (p seerrPeople) requester(e seerrEvent) (int, bool) {
	request := e.obj("request")
	if id, ok := p.byName(request.str("requestedBy_username")); ok {
		return id, true
	}
	if seerrID, ok := request.num("requestedBy_id"); ok {
		if id, ok := p.bySeerrID(seerrID); ok {
			return id, true
		}
	}
	if seerrID, ok := e.num("notifyuser_id"); ok {
		if id, ok := p.bySeerrID(seerrID); ok {
			return id, true
		}
	}
	return p.byName(e.str("notifyuser_username"))
}

func (p seerrPeople) issueReporter(e seerrEvent) (int, bool) {
	if id, ok := p.byName(issueReporterName(e)); ok {
		return id, true
	}
	if seerrID, ok := e.num("notifyuser_id"); ok {
		return p.bySeerrID(seerrID)
	}
	return 0, false
}

func (session seerrSession) isSeerrAdmin() bool {
	return session.SeerrUserID == seerrOwnerID || session.Permissions&seerrAdminBit != 0
}

func (person seerrPerson) can(bit int) bool {
	return person.isSeerrAdmin() || person.Permissions&bit != 0
}

func (s *Server) handleSeerrEvent(ctx context.Context, e seerrEvent) {
	kind := strings.ToUpper(e.str("notification_type"))
	if kind == "" {
		return
	}
	people, err := s.seerrPeople(ctx)
	if err != nil {
		slog.WarnContext(ctx, "Seerr webhook: read the Seerr sign-ins", "error", err)
		return
	}
	switch kind {
	case "MEDIA_PENDING":
		s.seerrForApprovers(ctx, e, people, kind, "request", true)
	case "MEDIA_AUTO_APPROVED":
		s.seerrForApprovers(ctx, e, people, kind, "requestAutoApproved", false)
	case "MEDIA_FAILED":
		s.seerrForApprovers(ctx, e, people, kind, "requestFailed", false)
	case "MEDIA_APPROVED":
		s.seerrForRequester(ctx, e, people, kind, "requestApproved")
	case "MEDIA_DECLINED":
		s.seerrForRequester(ctx, e, people, kind, "requestDeclined")
	case "MEDIA_AVAILABLE":
		s.seerrForRequester(ctx, e, people, kind, "requestAvailable")
	case "ISSUE_CREATED":
		s.seerrIssueCreated(ctx, e, people)
	case "ISSUE_COMMENT":
		s.seerrIssueComment(ctx, e, people)
	case "ISSUE_RESOLVED":
		s.seerrIssueStatus(ctx, e, people, "issueResolved")
	case "ISSUE_REOPENED":
		s.seerrIssueStatus(ctx, e, people, "issueReopened")
	default:
		slog.DebugContext(ctx, "Seerr webhook: ignoring the type", "type", kind)
	}
}

// prefsAllow is whether the account wants this kind. Choices that can't be
// read send nothing.
func (s *Server) prefsAllow(ctx context.Context, userID int, wants func(effectivePrefs) bool) bool {
	prefs, err := s.notifyPrefsOf(ctx, userID)
	if err != nil {
		slog.WarnContext(ctx, "notify: read the account's choices", "user", userID, "error", err)
		return false
	}
	return wants(prefs)
}

// seerrForApprovers sends new, auto-approved and failed requests to everyone
// who can manage requests, except whoever made the request. Only a pending
// one carries Approve and Deny.
func (s *Server) seerrForApprovers(ctx context.Context, e seerrEvent, people seerrPeople, kind, key string, withActions bool) {
	media := e.obj("media")
	tmdb := media.str("tmdbId")
	if tmdb == "" {
		slog.WarnContext(ctx, "Seerr webhook dropped: no tmdbId", "type", kind)
		return
	}
	values := seerrValues(e, "a title")
	values["requester"] = cmp.Or(seerrRequesterName(e), "Someone")
	n := s.seerrNotification(ctx, key, values, seerrMediaRoute(tmdb, media.str("media_type")), tmdb, e)
	if withActions {
		n.RequestID = e.obj("request").str("request_id")
	}
	requester, hasRequester := people.requester(e)
	for _, person := range people {
		if !person.can(seerrManageRequestsBit) || (hasRequester && person.userID == requester) {
			continue
		}
		if s.prefsAllow(ctx, person.userID, func(p effectivePrefs) bool { return p.NewRequests }) {
			s.sendNotification(ctx, person.userID, n)
		}
	}
}

// seerrForRequester tells the requester their request was approved, declined
// or is now available, under their request updates switch.
func (s *Server) seerrForRequester(ctx context.Context, e seerrEvent, people seerrPeople, kind, key string) {
	media := e.obj("media")
	tmdb, tvdb, mediaType := media.str("tmdbId"), media.str("tvdbId"), media.str("media_type")
	if tmdb == "" && tvdb == "" {
		slog.WarnContext(ctx, "Seerr webhook dropped: no tmdbId", "type", kind)
		return
	}
	target, ok := people.requester(e)
	if !ok {
		slog.WarnContext(ctx, "Seerr webhook dropped: couldn't resolve the requester", "type", kind)
		return
	}
	if !s.prefsAllow(ctx, target, func(p effectivePrefs) bool { return p.LibraryAdded }) {
		return
	}
	values := seerrValues(e, "Your request")
	values["requester"] = seerrRequesterName(e)
	route := seerrMediaRoute(tmdb, mediaType)
	if key == "requestAvailable" {
		seasons := seerrSeasons(e)
		values["season"], values["season_label"] = seasons, seasonLabel(seasons)
		if itemID := s.seerrLibraryItem(ctx, target, tmdb, tvdb, normalizeSeerrMediaType(mediaType) == "tv"); itemID != "" {
			route = "/item/" + itemID
		}
	}
	s.sendNotification(ctx, target, s.seerrNotification(ctx, key, values, route, cmp.Or(tmdb, tvdb), e))
}

// seerrIssueCreated sends a new issue to everyone who can manage issues,
// except the reporter.
func (s *Server) seerrIssueCreated(ctx context.Context, e seerrEvent, people seerrPeople) {
	values := seerrIssueValues(e, "a title")
	values["reporter"] = cmp.Or(values["reporter"], "Someone")
	reporter, hasReporter := people.issueReporter(e)
	s.notifyIssueManagers(ctx, people, reporter, hasReporter, s.seerrIssueNotification(ctx, "issueCreated", values, e))
}

// seerrIssueComment tells the other side of the thread: managers hear from
// the reporter, and the reporter hears from anyone else. The commenter never
// hears about their own comment.
func (s *Server) seerrIssueComment(ctx context.Context, e seerrEvent, people seerrPeople) {
	values := seerrIssueValues(e, "a title")
	reporterName := values["reporter"]
	reporter, hasReporter := people.issueReporter(e)
	commenter := e.obj("comment").str("commentedBy_username")
	commenterID, hasCommenter := people.byName(commenter)
	values["commenter"] = cmp.Or(commenter, "Someone")
	if message := strings.TrimSpace(e.obj("comment").str("comment_message")); message != "" {
		values["comment"] = truncateText(message, 120)
	}
	n := s.seerrIssueNotification(ctx, "issueComment", values, e)
	if commenter != "" && strings.EqualFold(commenter, reporterName) {
		s.notifyIssueManagers(ctx, people, commenterID, hasCommenter, n)
		return
	}
	if !hasReporter || (hasCommenter && reporter == commenterID) {
		return
	}
	if s.prefsAllow(ctx, reporter, func(p effectivePrefs) bool { return p.Issues }) {
		s.sendNotification(ctx, reporter, n)
	}
}

func (s *Server) notifyIssueManagers(ctx context.Context, people seerrPeople, exclude int, hasExclude bool, n userNotification) {
	for _, person := range people {
		if (hasExclude && person.userID == exclude) || !person.can(seerrManageIssuesBit) {
			continue
		}
		if s.prefsAllow(ctx, person.userID, func(p effectivePrefs) bool { return p.Issues }) {
			s.sendNotification(ctx, person.userID, n)
		}
	}
}

// seerrIssueStatus tells the reporter their issue was resolved or reopened,
// unless they did it. A comment block riding along names who did.
func (s *Server) seerrIssueStatus(ctx context.Context, e seerrEvent, people seerrPeople, key string) {
	reporter, ok := people.issueReporter(e)
	if !ok {
		return
	}
	if actor, ok := people.byName(e.obj("comment").str("commentedBy_username")); ok && actor == reporter {
		return
	}
	if !s.prefsAllow(ctx, reporter, func(p effectivePrefs) bool { return p.Issues }) {
		return
	}
	s.sendNotification(ctx, reporter, s.seerrIssueNotification(ctx, key, seerrIssueValues(e, "your issue"), e))
}

func (s *Server) seerrNotification(ctx context.Context, key string, values map[string]string, route, dedupeKey string, e seerrEvent) userNotification {
	category, title, body := composeNotification(s.config(ctx), key, values)
	return userNotification{Category: category, Title: title, Body: body, Route: route, DedupeKey: dedupeKey, Image: seerrImage(e)}
}

func (s *Server) seerrIssueNotification(ctx context.Context, key string, values map[string]string, e seerrEvent) userNotification {
	category, title, body := composeNotification(s.config(ctx), key, values)
	return userNotification{Category: category, Title: title, Body: body, Route: seerrIssuesRoute,
		DedupeKey: cmp.Or(e.obj("issue").str("issue_id"), values["subject"])}
}

func seerrValues(e seerrEvent, fallbackSubject string) map[string]string {
	mediaType := ""
	if t := e.obj("media").str("media_type"); t != "" {
		mediaType = "movie"
		if normalizeSeerrMediaType(t) == "tv" {
			mediaType = "series"
		}
	}
	return map[string]string{"subject": cmp.Or(e.str("subject"), fallbackSubject), "event": e.str("event"),
		"message": e.str("message"), "media_type": mediaType}
}

func seerrIssueValues(e seerrEvent, fallbackSubject string) map[string]string {
	values := seerrValues(e, fallbackSubject)
	values["reporter"] = issueReporterName(e)
	values["issue_type"] = e.obj("issue").str("issue_type")
	return values
}

func issueReporterName(e seerrEvent) string {
	return cmp.Or(e.obj("issue").str("reportedBy_username"), e.str("notifyuser_username"))
}

func seerrRequesterName(e seerrEvent) string {
	request := e.obj("request")
	return cmp.Or(request.str("requestedBy_username"), request.str("requestedBy_displayname"), e.str("notifyuser_username"))
}

func seerrMediaRoute(tmdb, mediaType string) string {
	return "/seerr/media/" + url.PathEscape(tmdb) + "?mediaType=" + normalizeSeerrMediaType(mediaType)
}

func normalizeSeerrMediaType(mediaType string) string {
	switch strings.ToLower(mediaType) {
	case "tv", "show", "series":
		return "tv"
	}
	return "movie"
}

// seerrImage is Seerr's poster when it's a public TMDB link. Anything else is
// left out, since the link travels through the push relay to the phone.
func seerrImage(e seerrEvent) string {
	image := e.str("image")
	u, err := url.Parse(image)
	if err != nil || u.Scheme != "https" || !strings.EqualFold(u.Host, "image.tmdb.org") {
		return ""
	}
	return image
}

// seerrSeasons is the requested seasons as Seerr lists them, such as "2" or
// "1, 2".
func seerrSeasons(e seerrEvent) string {
	extra, _ := e["extra"].([]any)
	for _, raw := range extra {
		entry, _ := raw.(map[string]any)
		if strings.EqualFold(seerrEvent(entry).str("name"), "Requested Seasons") {
			return strings.TrimSpace(seerrEvent(entry).str("value"))
		}
	}
	return ""
}

// seasonLabel reads "2" as "Season 2" and "1, 2" as "Seasons 1, 2".
func seasonLabel(seasons string) string {
	var parts []string
	for _, p := range strings.Split(seasons, ",") {
		if p = strings.TrimSpace(p); p != "" {
			parts = append(parts, p)
		}
	}
	switch len(parts) {
	case 0:
		return ""
	case 1:
		return "Season " + parts[0]
	}
	return "Seasons " + strings.Join(parts, ", ")
}

func truncateText(v string, maxRunes int) string {
	v = strings.TrimSpace(v)
	if short := truncate(v, maxRunes); short != v {
		return strings.TrimRight(short, " \t\n") + "..."
	}
	return v
}

// seerrLibraryItem finds the title Seerr says is available among what arrived
// lately, so the notification opens it in the library. Empty when it isn't
// there or the account can't open it.
func (s *Server) seerrLibraryItem(ctx context.Context, userID int, tmdb, tvdb string, series bool) string {
	catalog, ok := s.catalog.(ReminderCatalog)
	if !ok {
		return ""
	}
	arrivals, err := catalog.RecentArrivals(ctx, time.Now().Add(-seerrArrivalWindow))
	if err != nil {
		slog.DebugContext(ctx, "Seerr webhook: look for the title in the library", "error", err)
		return ""
	}
	checked := map[string]bool{}
	for _, match := range []func(Arrival) bool{
		func(a Arrival) bool { return tmdb != "" && a.TmdbID == tmdb },
		func(a Arrival) bool { return tvdb != "" && a.TvdbID == tvdb },
	} {
		for _, a := range arrivals {
			if a.IsEpisode != series || !match(a) {
				continue
			}
			id := a.ItemID
			if series {
				id = a.SeriesID
			}
			if checked[id] {
				continue
			}
			checked[id] = true
			if visible, err := catalog.CanSee(ctx, userID, id); err == nil && visible {
				return id
			}
		}
	}
	return ""
}

// seerrWebhookSecret is the secret Seerr signs its posts with, made on first
// use when create is set. It's kept apart from the page's settings so a save
// never drops it.
func (s *Server) seerrWebhookSecret(ctx context.Context, create bool) (string, error) {
	s.webhook.secretMu.Lock()
	defer s.webhook.secretMu.Unlock()
	var secret string
	if _, err := s.loadJSON(ctx, keySeerrWebhookSecret, &secret); err != nil || secret != "" || !create {
		return secret, err
	}
	secret = newMessageID()
	return secret, s.saveJSON(ctx, keySeerrWebhookSecret, secret)
}

// seerrProvisioner registers Moonbase's webhook in Seerr through an admin's
// Seerr sign-in, so admins don't paste it by hand. It never replaces a
// webhook that isn't this server's.
type seerrProvisioner struct {
	secretMu sync.Mutex

	mu          sync.Mutex
	lastAttempt time.Time
	status      string
	message     string
	unreachable bool
}

// ensureSeerrWebhook registers the webhook unless that was tried within the
// retry window. requestBase is the address a caller reached Moonbase at, used
// when the admin set no Public Server URL. force skips the window and writes
// that address even over this server's own webhook.
func (s *Server) ensureSeerrWebhook(ctx context.Context, requestBase string, force bool) (status, message string, unreachable bool) {
	p := &s.webhook
	p.mu.Lock()
	defer p.mu.Unlock()
	if !force && !p.lastAttempt.IsZero() && time.Since(p.lastAttempt) < seerrRetryWindow {
		return p.status, p.message, p.unreachable
	}
	result := s.provisionSeerrWebhook(ctx, requestBase, force)
	slog.InfoContext(ctx, "Seerr webhook", "status", result.status, "message", result.message)
	p.status, p.message, p.unreachable = result.status, result.message, result.unreachable
	p.lastAttempt = time.Time{}
	if result.askedSeerr {
		p.lastAttempt = time.Now()
	}
	return p.status, p.message, p.unreachable
}

// provisionResult is how registering went. Only an attempt that asked Seerr
// counts toward the retry window.
type provisionResult struct {
	status, message         string
	unreachable, askedSeerr bool
}

type seerrWebhookSettings struct {
	Enabled bool `json:"enabled"`
	Types   int  `json:"types"`
	Options struct {
		WebhookURL  string `json:"webhookUrl"`
		JSONPayload any    `json:"jsonPayload"`
	} `json:"options"`
}

func (s *Server) provisionSeerrWebhook(ctx context.Context, requestBase string, force bool) provisionResult {
	cfg := s.config(ctx)
	if !seerrOn(cfg) {
		return provisionResult{status: "NotConfigured", message: "Seerr isn't enabled or configured."}
	}
	people, err := s.seerrPeople(ctx)
	if err != nil {
		return provisionResult{status: "Failed", message: "Couldn't read the stored Seerr sign-ins."}
	}
	var admins seerrPeople
	for _, person := range people {
		if person.isSeerrAdmin() {
			admins = append(admins, person)
		}
	}
	const noAdmin = "No admin Seerr session available yet. Configure the webhook manually or sign in as a Seerr admin."
	if len(admins) == 0 {
		return provisionResult{status: "NoAdminSession", message: noAdmin}
	}
	secret, err := s.seerrWebhookSecret(ctx, true)
	if err != nil || secret == "" {
		return provisionResult{status: "Failed", message: "Webhook secret isn't set."}
	}

	// Seerr refuses a session it no longer knows the same way it refuses a
	// missing permission. proxySeerr tells them apart and drops a dead one, so
	// the next admin gets a turn.
	var admin Identity
	var raw []byte
	found, sawExpired := false, false
	for _, candidate := range admins {
		id := Identity{UserID: candidate.userID}
		code, _, out := s.proxySeerr(ctx, cfg.SeerrURL, id, http.MethodGet, seerrWebhookSettingsPath, "", nil, "")
		switch {
		case code == http.StatusUnauthorized:
			sawExpired = true
			continue
		case code == http.StatusForbidden:
			return provisionResult{status: "NoAdminSession", message: "Stored session lacks admin rights on Seerr.", askedSeerr: true}
		case code/100 != 2:
			return provisionResult{status: "Failed", message: fmt.Sprintf("Reading webhook settings failed (%d).", code), askedSeerr: true}
		}
		admin, raw, found = id, out, true
		break
	}
	if !found {
		if sawExpired {
			return provisionResult{status: "AdminSessionExpired", askedSeerr: true,
				message: "The stored Seerr admin session is no longer valid, which is what a reinstalled or reconfigured Seerr leaves behind. Sign in to Seerr again from Moonfin and the webhook registers itself."}
		}
		return provisionResult{status: "NoAdminSession", message: noAdmin}
	}

	var current seerrWebhookSettings
	_ = json.Unmarshal(raw, &current)
	existing := current.Options.WebhookURL
	// Another Moonbase or Jellyfin plugin pointed at the same Seerr uses the
	// same path, so only a URL carrying this server's secret is ours.
	ours := existing != "" && strings.Contains(strings.ToLower(existing), strings.ToLower(seerrWebhookPath)) &&
		webhookSecretOf(existing) == secret
	if existing != "" && !ours {
		return provisionResult{status: "ForeignWebhookPresent", message: "A different webhook is already configured in Seerr. Configure Moonbase's manually.", askedSeerr: true}
	}
	payloadSame := current.Options.JSONPayload == seerrPayloadTemplate
	typesSet := current.Types&seerrWebhookTypes == seerrWebhookTypes

	base := cfg.PublicServerURL
	if base == "" && ours && !force && current.Enabled && typesSet && payloadSame {
		// Without a Public Server URL, whichever address someone last used
		// would win, so a working webhook is kept as it is.
		return provisionResult{status: "AlreadyProvisioned", message: "Webhook already registered.", unreachable: isLoopbackURL(existing), askedSeerr: true}
	}
	base = cmp.Or(base, requestBase)
	if base == "" {
		return provisionResult{status: "NeedsPublicUrl", message: "Couldn't determine a public server URL. Set the Public Server URL on the Web Client tab."}
	}
	unreachable := isLoopbackURL(base)
	target := strings.TrimRight(base, "/") + seerrWebhookPath + "?secret=" + url.QueryEscape(secret)
	if ours && current.Enabled && typesSet && payloadSame && existing == target {
		return provisionResult{status: "AlreadyProvisioned", message: "Webhook already registered.", unreachable: unreachable, askedSeerr: true}
	}

	body, _ := json.Marshal(M{"enabled": true, "types": current.Types | seerrWebhookTypes,
		"options": M{"webhookUrl": target, "jsonPayload": seerrPayloadTemplate, "authHeader": ""}})
	code, _, _ := s.proxySeerr(ctx, cfg.SeerrURL, admin, http.MethodPost, seerrWebhookSettingsPath, "", body, "application/json")
	if code/100 != 2 {
		return provisionResult{status: "Failed", message: fmt.Sprintf("Writing webhook settings failed (%d).", code), unreachable: unreachable, askedSeerr: true}
	}
	// The address is logged without the secret.
	slog.InfoContext(ctx, "Registered Moonbase's webhook in Seerr", "url", strings.TrimRight(base, "/")+seerrWebhookPath)
	return provisionResult{status: "Provisioned", message: "Webhook registered.", unreachable: unreachable, askedSeerr: true}
}

func webhookSecretOf(webhookURL string) string {
	u, err := url.Parse(webhookURL)
	if err != nil {
		return ""
	}
	return u.Query().Get("secret")
}

// isLoopbackURL is true for an address only this machine can reach, which a
// Seerr in another container can't.
func isLoopbackURL(raw string) bool {
	u, err := url.Parse(raw)
	if err != nil {
		return false
	}
	host := u.Hostname()
	if strings.EqualFold(host, "localhost") {
		return true
	}
	ip := net.ParseIP(host)
	return ip != nil && ip.IsLoopback()
}

// requestBaseOf is the address the caller reached Moonbase at.
func requestBaseOf(r *http.Request) string {
	proto := strings.ToLower(strings.TrimSpace(strings.Split(r.Header.Get("X-Forwarded-Proto"), ",")[0]))
	if proto != "http" && proto != "https" {
		proto = "http"
		if r.TLS != nil {
			proto = "https"
		}
	}
	host := cmp.Or(strings.TrimSpace(strings.Split(r.Header.Get("X-Forwarded-Host"), ",")[0]), r.Host)
	if host == "" {
		return ""
	}
	return proto + "://" + host
}

// handleWebhookInfo is what an admin pastes into Seerr's webhook agent, and
// how registering it went. Opening the admin page registers it if that
// hasn't been tried lately.
func (s *Server) handleWebhookInfo(w http.ResponseWriter, r *http.Request) {
	ctx := r.Context()
	secret, err := s.seerrWebhookSecret(ctx, true)
	if err != nil {
		storageFailed(w, r, err)
		return
	}
	requestBase := requestBaseOf(r)
	base := cmp.Or(s.config(ctx).PublicServerURL, requestBase)
	status, message, unreachable := s.ensureSeerrWebhook(ctx, requestBase, false)
	writeJSON(w, http.StatusOK, M{
		"url":    strings.TrimRight(base, "/") + seerrWebhookPath + "?secret=" + url.QueryEscape(secret),
		"secret": secret, "secretHeader": seerrWebhookHeader, "notificationTypes": seerrWebhookEvents,
		"status": status, "message": message, "likelyUnreachable": unreachable || isLoopbackURL(base),
		"currentTypes": s.seerrLiveWebhookTypes(ctx), "expectedTypes": seerrWebhookTypes,
	})
}

func (s *Server) handleReprovision(w http.ResponseWriter, r *http.Request) {
	status, message, _ := s.ensureSeerrWebhook(r.Context(), requestBaseOf(r), true)
	writeJSON(w, http.StatusOK, M{"status": status, "message": message})
}

// seerrLiveWebhookTypes is the events Seerr's webhook is set to send, read
// through an admin's sign-in, or nil when it can't be read.
func (s *Server) seerrLiveWebhookTypes(ctx context.Context) any {
	cfg := s.config(ctx)
	if !seerrOn(cfg) {
		return nil
	}
	people, err := s.seerrPeople(ctx)
	if err != nil {
		return nil
	}
	for _, person := range people {
		if !person.isSeerrAdmin() {
			continue
		}
		code, _, out := s.proxySeerr(ctx, cfg.SeerrURL, Identity{UserID: person.userID}, http.MethodGet, seerrWebhookSettingsPath, "", nil, "")
		var current seerrWebhookSettings
		if code/100 == 2 && json.Unmarshal(out, &current) == nil {
			return current.Types
		}
		return nil
	}
	return nil
}
