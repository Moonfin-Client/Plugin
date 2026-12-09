package api

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"sync"
	"testing"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

func postWebhook(s *Server, query, header, body string) int {
	r := httptest.NewRequest(http.MethodPost, seerrWebhookPath+query, strings.NewReader(body))
	if header != "" {
		r.Header.Set(seerrWebhookHeader, header)
	}
	w := httptest.NewRecorder()
	s.ServeHTTP(w, r)
	return w.Code
}

func TestSeerrWebhookNeedsTheSecret(t *testing.T) {
	s := reminderServer(store.NewMemKV(), &reminderCatalog{})
	if code := postWebhook(s, "", "", `{}`); code != http.StatusUnauthorized {
		t.Fatalf("no secret made yet = %d", code)
	}
	secret, err := s.seerrWebhookSecret(context.Background(), true)
	if err != nil || len(secret) != 32 {
		t.Fatalf("secret = %q %v", secret, err)
	}
	if code := postWebhook(s, "?secret=wrong", "", `{}`); code != http.StatusUnauthorized {
		t.Fatalf("wrong secret = %d", code)
	}
	if code := postWebhook(s, "", secret, `{"notification_type":"TEST_NOTIFICATION"}`); code != http.StatusOK {
		t.Fatalf("secret in the header = %d", code)
	}
	if code := postWebhook(s, "?secret="+secret, "", `not json`); code != http.StatusBadRequest {
		t.Fatalf("broken payload = %d", code)
	}
}

func signInToSeerr(t *testing.T, s *Server, userID, seerrID int, name string, permissions int) {
	t.Helper()
	if err := s.putSeerrSession(context.Background(), Identity{UserID: userID},
		&seerrSession{CookieName: "connect.sid", Cookie: "c" + name, SeerrUserID: seerrID, DisplayName: name, Permissions: permissions}); err != nil {
		t.Fatal(err)
	}
}

func historyOf(t *testing.T, s *Server, userID int) []historyItem {
	t.Helper()
	h, err := s.loadHistory(context.Background(), userID)
	if err != nil {
		t.Fatal(err)
	}
	return h.Items
}

func seerrEventOf(t *testing.T, raw string) seerrEvent {
	t.Helper()
	var e seerrEvent
	if err := json.Unmarshal([]byte(raw), &e); err != nil {
		t.Fatal(err)
	}
	return e
}

// Requests go to the people who can approve them and back to whoever made
// them, and issue comments go to the other side of the thread. Seerr names
// people by display name, in any case.
func TestSeerrEventsReachThePeopleTheyConcern(t *testing.T) {
	ctx := context.Background()
	relay := newFakeRelay(t)
	catalog := &reminderCatalog{visible: map[int]bool{3: true}, arrivals: []Arrival{
		{ItemID: "m9", TmdbID: "95396"},
		{ItemID: "e1", IsEpisode: true, SeriesID: "s1", TmdbID: "95396"},
	}}
	s := reminderServer(store.NewMemKV(), catalog)
	saveConfig(t, s, map[string]any{"PushRelayUrl": relay.URL, "PushRelayAppKey": "relay-key"})
	signInToSeerr(t, s, 2, seerrOwnerID, "Admin", 0)
	signInToSeerr(t, s, 3, 5, "Pat", 0)
	signInToSeerr(t, s, 4, 6, "Sam", seerrManageIssuesBit)
	signInToSeerr(t, s, 5, 7, "Mod", seerrManageRequestsBit)
	call(t, s, caller{user: 5, profileID: "50", profile: "Main"}, "POST", "/Moonfin/Notifications/Prefs", `{"notifyOnNewRequests":false}`, nil)
	call(t, s, adminMain, "POST", "/Moonfin/Notifications/Register", `{"token":"ipad","platform":"ios","deviceId":"d1"}`, nil)

	s.handleSeerrEvent(ctx, seerrEventOf(t, `{"notification_type":"MEDIA_PENDING","subject":"Dune (2021)",
		"image":"https://image.tmdb.org/t/p/w600/dune.jpg","media":{"media_type":"movie","tmdbId":"438631"},
		"request":{"request_id":"12","requestedBy_username":"pat"}}`))
	s.handleSeerrEvent(ctx, seerrEventOf(t, `{"notification_type":"MEDIA_AVAILABLE","subject":"Severance",
		"notifyuser_username":"Pat","media":{"media_type":"tv","tmdbId":"95396","tvdbId":"371980"},
		"extra":[{"name":"Requested Seasons","value":"1, 2"}]}`))
	s.handleSeerrEvent(ctx, seerrEventOf(t, `{"notification_type":"ISSUE_COMMENT","subject":"Dune (2021)",
		"issue":{"issue_id":"4","reportedBy_username":"Pat"},
		"comment":{"commentedBy_username":"Admin","comment_message":"`+strings.Repeat("a ", 70)+`"}}`))
	s.handleSeerrEvent(ctx, seerrEventOf(t, `{"notification_type":"ISSUE_COMMENT","subject":"Arrival",
		"issue":{"issue_id":"5","reportedBy_username":"Pat"},"comment":{"commentedBy_username":"Pat","comment_message":"Still broken"}}`))
	s.handleSeerrEvent(ctx, seerrEventOf(t, `{"notification_type":"ISSUE_RESOLVED","subject":"Arrival",
		"issue":{"issue_id":"5","reportedBy_username":"Pat"},"comment":{"commentedBy_username":"Pat"}}`))

	admin := historyOf(t, s, 2)
	if len(admin) != 2 || admin[1].Category != catRequest || admin[1].Body != "pat requested Dune (2021)" ||
		admin[1].Route != "/seerr/media/438631?mediaType=movie" || admin[1].Image != "https://image.tmdb.org/t/p/w600/dune.jpg" ||
		admin[0].Body != "Pat commented on Arrival: Still broken" {
		t.Fatalf("admin = %+v", admin)
	}
	pat := historyOf(t, s, 3)
	if len(pat) != 2 || pat[1].Body != "Seasons 1, 2 of Severance is now available" || pat[1].Route != "/item/s1" ||
		pat[0].Category != catIssueComment || !strings.HasPrefix(pat[0].Body, "Admin commented on Dune (2021): a a") ||
		!strings.HasSuffix(pat[0].Body, "a...") || pat[0].Route != seerrIssuesRoute {
		t.Fatalf("pat = %+v", pat)
	}
	if sam := historyOf(t, s, 4); len(sam) != 1 || sam[0].Body != "Pat commented on Arrival: Still broken" {
		t.Fatalf("sam = %+v", sam)
	}
	if mod := historyOf(t, s, 5); len(mod) != 0 {
		t.Fatalf("mod turned new requests off = %+v", mod)
	}

	relay.mu.Lock()
	defer relay.mu.Unlock()
	if len(relay.sends) != 2 {
		t.Fatalf("pushes = %v", relay.sends)
	}
	request := relay.sends[0]
	data := request["data"].(map[string]any)
	if request["apnsCategory"] != "seerr_request" || data["requestId"] != "12" || data["kind"] != "request" ||
		request["channelId"] != "moonfin_requests" {
		t.Fatalf("request push = %v", request)
	}
	if comment := relay.sends[1]; comment["apnsCategory"] != nil || comment["channelId"] != "moonfin_issues" {
		t.Fatalf("comment push = %v", comment)
	}
}

// storeConfig saves settings without the admin page's save, which would
// re-provision on its own when the Public Server URL changes.
func storeConfig(t *testing.T, s *Server, config M) {
	t.Helper()
	config[keyFormMoved] = true
	if err := s.saveJSON(context.Background(), keyConfig, config); err != nil {
		t.Fatal(err)
	}
}

// webhookSeerr keeps one webhook setting and records what was written to it.
type webhookSeerr struct {
	*httptest.Server
	mu      sync.Mutex
	current map[string]any
	writes  []map[string]any
}

func newWebhookSeerr(t *testing.T, webhookURL string) *webhookSeerr {
	f := &webhookSeerr{current: map[string]any{"enabled": webhookURL != "", "types": 1,
		"options": map[string]any{"webhookUrl": webhookURL, "jsonPayload": "{}"}}}
	f.Server = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		switch {
		case r.URL.Path == "/api/v1/auth/me":
			json.NewEncoder(w).Encode(map[string]any{"id": 1, "permissions": 2})
		case r.URL.Path != "/api/v1/settings/notifications/webhook":
			w.WriteHeader(http.StatusNotFound)
		case r.Method == http.MethodGet:
			json.NewEncoder(w).Encode(f.current)
		default:
			var body map[string]any
			_ = json.NewDecoder(r.Body).Decode(&body)
			f.writes = append(f.writes, body)
			f.current = body
			w.WriteHeader(http.StatusOK)
		}
	}))
	t.Cleanup(f.Close)
	return f
}

func (f *webhookSeerr) written() []map[string]any {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.writes
}

// Moonbase fills an empty slot and keeps its own webhook current, but leaves
// any other webhook alone, another Moonfin server's included.
func TestProvisioningRegistersOnlyItsOwnWebhook(t *testing.T) {
	ctx := context.Background()
	for _, existing := range []string{"http://other.example/hook", "http://jellyfin:8096/Moonfin/Seerr/Webhook?secret=theirs"} {
		seerr := newWebhookSeerr(t, existing)
		s := reminderServer(store.NewMemKV(), &reminderCatalog{})
		storeConfig(t, s, M{"SeerrEnabled": true, "SeerrUrl": seerr.URL, "PublicServerUrl": "http://moonbase.lan:32500"})
		signInToSeerr(t, s, 2, seerrOwnerID, "Admin", 0)
		if got := s.provisionSeerrWebhook(ctx, "", false); got.status != "ForeignWebhookPresent" || len(seerr.written()) != 0 {
			t.Fatalf("over %s = %+v, wrote %v", existing, got, seerr.written())
		}
	}

	seerr := newWebhookSeerr(t, "")
	s := reminderServer(store.NewMemKV(), &reminderCatalog{})
	storeConfig(t, s, M{"SeerrEnabled": true, "SeerrUrl": seerr.URL, "PublicServerUrl": "http://moonbase.lan:32500"})
	if got := s.provisionSeerrWebhook(ctx, "", false); got.status != "NoAdminSession" || got.askedSeerr {
		t.Fatalf("without an admin = %+v", got)
	}
	signInToSeerr(t, s, 3, 5, "Pat", 0)
	signInToSeerr(t, s, 2, seerrOwnerID, "Admin", 0)
	if got := s.provisionSeerrWebhook(ctx, "", false); got.status != "Provisioned" || got.unreachable {
		t.Fatalf("empty slot = %+v", got)
	}
	secret, _ := s.seerrWebhookSecret(ctx, false)
	writes := seerr.written()
	options := writes[0]["options"].(map[string]any)
	if len(writes) != 1 || writes[0]["types"] != float64(1|seerrWebhookTypes) || writes[0]["enabled"] != true ||
		options["webhookUrl"] != "http://moonbase.lan:32500"+seerrWebhookPath+"?secret="+url.QueryEscape(secret) ||
		options["jsonPayload"] != seerrPayloadTemplate {
		t.Fatalf("wrote %v", writes)
	}
	if got := s.provisionSeerrWebhook(ctx, "", false); got.status != "AlreadyProvisioned" || len(seerr.written()) != 1 {
		t.Fatalf("again = %+v, wrote %v", got, seerr.written())
	}

	// Without a Public Server URL, a working webhook stays where it is until
	// the admin re-provisions from wherever they opened the page.
	storeConfig(t, s, M{"SeerrEnabled": true, "SeerrUrl": seerr.URL})
	if got := s.provisionSeerrWebhook(ctx, "http://10.0.0.5:32500", false); got.status != "AlreadyProvisioned" || len(seerr.written()) != 1 {
		t.Fatalf("another address = %+v", got)
	}
	got := s.provisionSeerrWebhook(ctx, "http://localhost:32500", true)
	options = seerr.written()[1]["options"].(map[string]any)
	if got.status != "Provisioned" || !got.unreachable || !strings.HasPrefix(options["webhookUrl"].(string), "http://localhost:32500/") {
		t.Fatalf("re-provisioned = %+v, wrote %v", got, options)
	}
}

func TestSeasonLabel(t *testing.T) {
	for in, want := range map[string]string{"": "", " , ": "", "2": "Season 2", "1, 2": "Seasons 1, 2", "1,3": "Seasons 1, 3"} {
		if got := seasonLabel(in); got != want {
			t.Errorf("seasonLabel(%q) = %q, want %q", in, got, want)
		}
	}
}
