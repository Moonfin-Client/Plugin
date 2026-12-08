package plex

import (
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
)

type guideRoundTripper struct {
	trailingJSON string
	providerSize int
}

func (rt guideRoundTripper) RoundTrip(req *http.Request) (*http.Response, error) {
	if req.Header.Get("X-Plex-Token") != "owner" || req.Header.Get("X-Plex-Provider-Version") != "7.2" {
		return &http.Response{StatusCode: 403, Body: io.NopCloser(strings.NewReader(""))}, nil
	}
	body := `{"MediaProvider":{"Feature":[{"type":"grid","GridChannelFilter":[
		{"genreRatingKey":1000000,"title":"News"},{"genreRatingKey":7.0,"title":"Comedy"},{"genreRatingKey":"8","title":"Sports"},
		{"genreRatingKey":"9007199254740993","title":"Movies"},{"genreRatingKey":"9007199254740995","title":"Local"},
		{"genreRatingKey":"9007199254740997","title":"Music"},{"genreRatingKey":"9007199254740992","title":"Unavailable"},
		{"genreRatingKey":"007","title":"Archive"},{"genreRatingKey":"7.0","title":"Replay"},
		{"genreRatingKey":-0,"title":"Zero"},{"genreRatingKey":"-0","title":"Signed string ID"}]}]}}`
	if req.URL.Path == "/lineups/plex/channels" {
		body = `{"MediaContainer":{"Channel":[{"genreRatingKeys":[1e6,9007199254740993.0,9007199254740995,90071992547409970e-1,"7",0]},{"genreRatingKeys":["8"],"drm":true}]}}`
	}
	if req.URL.Path == rt.trailingJSON {
		body += " {}"
	}
	if req.URL.Path == "/" && rt.providerSize > len(body) {
		body += strings.Repeat(" ", rt.providerSize-len(body))
	}
	return &http.Response{StatusCode: 200, Body: io.NopCloser(strings.NewReader(body))}, nil
}

func TestAdminGroupsMatchPlayablePlexFreeTvGenres(t *testing.T) {
	c := &Companion{http: &http.Client{Transport: guideRoundTripper{}}}
	groups, err := c.LiveTvFreeGroups(t.Context(), "owner")
	if err != nil || strings.Join(groups, ",") != "Comedy,Local,Movies,Music,News,Zero" {
		t.Fatalf("playable Plex groups: %v, %v", groups, err)
	}
}

func TestPlexGuideGroupsRejectTrailingJSON(t *testing.T) {
	for _, path := range []string{"/", "/lineups/plex/channels"} {
		c := &Companion{http: &http.Client{Transport: guideRoundTripper{trailingJSON: path}}}
		if _, err := c.LiveTvFreeGroups(t.Context(), "owner"); err == nil {
			t.Errorf("accepted trailing JSON in %s", path)
		}
	}
}

func TestPlexGuideGroupsEnforceResponseSize(t *testing.T) {
	t.Run("at limit", func(t *testing.T) {
		c := &Companion{http: &http.Client{Transport: guideRoundTripper{providerSize: plexResponseLimit}}}
		if _, err := c.LiveTvFreeGroups(t.Context(), "owner"); err != nil {
			t.Fatalf("complete guide body at the limit: %v", err)
		}
	})
	t.Run("over limit", func(t *testing.T) {
		c := &Companion{http: &http.Client{Transport: guideRoundTripper{providerSize: plexResponseLimit + 1}}}
		if _, err := c.LiveTvFreeGroups(t.Context(), "owner"); err == nil || !strings.Contains(err.Error(), "exceeds 8 MiB") {
			t.Fatalf("oversized guide body should fail size validation, got %v", err)
		}
	})
}

type guideRedirectTransport struct {
	location string
	calls    []string
}

func (rt *guideRedirectTransport) RoundTrip(req *http.Request) (*http.Response, error) {
	rt.calls = append(rt.calls, req.URL.Host)
	if len(rt.calls) == 1 {
		return &http.Response{StatusCode: http.StatusFound, Header: http.Header{"Location": {rt.location}}, Body: http.NoBody}, nil
	}
	return guideRoundTripper{}.RoundTrip(req)
}

func TestGuideGroupsOnlyFollowRedirectsWithinThePlexHttpsOrigin(t *testing.T) {
	for _, location := range []string{"https://example.test/guide", "http://epg.provider.plex.tv/guide", "https://epg.provider.plex.tv:444/guide"} {
		t.Run(location, func(t *testing.T) {
			rt := &guideRedirectTransport{location: location}
			c := &Companion{http: &http.Client{Transport: rt}}
			if _, err := c.LiveTvFreeGroups(t.Context(), "owner"); err == nil || len(rt.calls) != 1 {
				t.Fatalf("expected the redirect to stop at the Plex origin, got calls %v and error %v", rt.calls, err)
			}
		})
	}
	rt := &guideRedirectTransport{location: "/guide"}
	c := &Companion{http: &http.Client{Transport: rt}}
	if groups, err := c.LiveTvFreeGroups(t.Context(), "owner"); err != nil || len(groups) == 0 || len(rt.calls) != 3 {
		t.Fatalf("same-origin guide redirect must work, got groups %v, calls %v and error %v", groups, rt.calls, err)
	}
}

// fakePlex stands in for a Plex server and plex.tv. "owner" owns the server,
// "member" and "managed" are Home members whose server tokens plex.tv doesn't
// know, and anything else is refused.
type fakePlex struct {
	pms, tv  *httptest.Server
	approved string // the token plex.tv hands back for the sign-in PIN
	// metadataCalls counts item lookups. Item 100 is a movie everyone can
	// play, item 200 an episode only the owner can.
	metadataCalls atomic.Int32
}

func newFakePlex(t *testing.T) *fakePlex {
	f := &fakePlex{}
	f.pms = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		token := r.Header.Get("X-Plex-Token")
		switch r.URL.Path {
		case "/identity":
			io.WriteString(w, `{"MediaContainer":{"machineIdentifier":"m1"}}`)
		case "/myplex/account":
			switch token {
			case "owner":
				io.WriteString(w, `{"MyPlex":{"username":"boss"}}`)
			case "member", "managed":
				w.WriteHeader(http.StatusForbidden)
			default:
				w.WriteHeader(http.StatusUnauthorized)
			}
		case "/library/sections":
			if token != "owner" && token != "member" && token != "managed" {
				w.WriteHeader(http.StatusUnauthorized)
				return
			}
			io.WriteString(w, `{"MediaContainer":{"Directory":[{"key":"1","title":"Movies","type":"movie"},{"key":"2","title":"TV","type":"show"}]}}`)
		case "/library/sections/1/genre", "/library/sections/2/genre":
			if token != "owner" && token != "member" && token != "managed" {
				w.WriteHeader(http.StatusUnauthorized)
				return
			}
			if r.URL.Path == "/library/sections/1/genre" {
				io.WriteString(w, `{"MediaContainer":{"Directory":[{"fastKey":"/library/sections/1/all?genre=10","key":"10","title":"Drama","type":"genre"},{"key":"11","title":"action"}]}}`)
				return
			}
			io.WriteString(w, `{"MediaContainer":{"Directory":[{"key":"10","title":"Drama"},{"key":"12","title":"Animation"}]}}`)
		case "/library/metadata/100", "/library/metadata/200":
			f.metadataCalls.Add(1)
			switch {
			case token != "owner" && token != "member" && token != "managed":
				w.WriteHeader(http.StatusUnauthorized)
			case r.URL.Path == "/library/metadata/100":
				io.WriteString(w, `{"MediaContainer":{"Metadata":[{"ratingKey":"100","type":"movie","title":"Avatar","year":2022,"duration":192000}]}}`)
			case token == "owner":
				io.WriteString(w, `{"MediaContainer":{"Metadata":[{"ratingKey":"200","type":"episode","title":"Pilot","grandparentTitle":"Arcane","parentIndex":2,"index":1}]}}`)
			default:
				w.WriteHeader(http.StatusForbidden)
			}
		case "/":
			if token != "owner" {
				w.WriteHeader(http.StatusUnauthorized)
				return
			}
			io.WriteString(w, `{"MediaContainer":{"friendlyName":"Lakeside"}}`)
		default:
			http.NotFound(w, r)
		}
	}))
	f.tv = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		token := r.Header.Get("X-Plex-Token")
		switch {
		case r.URL.Path == "/api/v2/user" && token == "owner":
			io.WriteString(w, `{"id":1,"username":"boss","title":"Boss"}`)
		case r.URL.Path == "/api/v2/user":
			w.WriteHeader(http.StatusUnauthorized)
		case r.URL.Path == "/api/servers/m1/shared_servers" && token == "owner":
			io.WriteString(w, `<MediaContainer><SharedServer userID="7" username="" email="x@example.com" accessToken="other"/><SharedServer userID="42" username="kid" accessToken="member"/><SharedServer userID="43" username="" email="" accessToken="managed"/></MediaContainer>`)
		case r.URL.Path == "/api/v2/home/users" && token == "owner":
			io.WriteString(w, `{"users":[{"id":1,"title":"Boss"},{"id":43,"uuid":"abc","title":"Little One","restricted":true}]}`)
		case r.URL.Path == "/api/v2/pins" && r.Method == http.MethodPost:
			if r.Header.Get("X-Plex-Client-Identifier") == "" {
				w.WriteHeader(http.StatusBadRequest)
				return
			}
			w.WriteHeader(http.StatusCreated)
			io.WriteString(w, `{"id":99,"code":"ABCD"}`)
		case r.URL.Path == "/api/v2/pins/99":
			json.NewEncoder(w).Encode(map[string]any{"authToken": nullable(f.approved)})
		default:
			w.WriteHeader(http.StatusUnauthorized)
		}
	}))
	t.Cleanup(func() { f.pms.Close(); f.tv.Close() })
	return f
}

func nullable(s string) any {
	if s == "" {
		return nil
	}
	return s
}

func newCompanion(t *testing.T, f *fakePlex, dir string) *Companion {
	t.Helper()
	c, err := New(Config{PMS: f.pms.URL, PlexTV: f.tv.URL, DataDir: dir, Version: "1.0.0"})
	if err != nil {
		t.Fatal(err)
	}
	return c
}

func send(c *Companion, r *http.Request) (*httptest.ResponseRecorder, map[string]any) {
	w := httptest.NewRecorder()
	c.ServeHTTP(w, r)
	var body map[string]any
	_ = json.Unmarshal(w.Body.Bytes(), &body)
	return w, body
}

func withToken(method, path, token string, body string) *http.Request {
	r := httptest.NewRequest(method, path, strings.NewReader(body))
	if token != "" {
		r.Header.Set("X-Plex-Token", token)
	}
	return r
}

func TestOwnerIsAdminAndSeesLibraries(t *testing.T) {
	c := newCompanion(t, newFakePlex(t), t.TempDir())
	w, body := send(c, withToken("GET", "/Moonfin/Ping", "owner", ""))
	if w.Code != 200 || body["serverName"] != "Plex" || body["installed"] != true {
		t.Fatalf("ping = %d %v", w.Code, body)
	}
	_, who := send(c, withToken("GET", "/Moonfin/Whoami", "owner", ""))
	libs, _ := who["libraries"].([]any)
	if who["userId"] != 1.0 || who["admin"] != true || who["userName"] != "boss" || len(libs) != 2 {
		t.Fatalf("whoami = %v", who)
	}
	if lib := libs[1].(map[string]any); lib["mediaType"] != "tv" {
		t.Fatalf("a Plex show library must read as tv: %v", lib)
	}
	if strings.Contains(w.Body.String(), "owner") {
		t.Fatal("a reply must never carry the token")
	}
}

// Plex keeps one key for a genre in every library, so a genre two libraries
// share is listed once, under the id the app uses.
func TestGenresComeFromTheCallersLibraries(t *testing.T) {
	c := newCompanion(t, newFakePlex(t), t.TempDir())
	w, _ := send(c, withToken("GET", "/Moonfin/Genres", "owner", ""))
	want := `{"Items":[{"Id":"genre-11","Name":"action"},{"Id":"genre-12","Name":"Animation"},{"Id":"genre-10","Name":"Drama"}]}`
	if w.Code != 200 || strings.TrimSpace(w.Body.String()) != want {
		t.Fatalf("genres = %d %s", w.Code, w.Body)
	}
}

func TestPinsAreServedOnPlex(t *testing.T) {
	c := newCompanion(t, newFakePlex(t), t.TempDir())
	if w, body := send(c, withToken("GET", "/Moonfin/Pin", "owner", "")); w.Code != 200 || body["enabled"] != false {
		t.Fatalf("PIN status = %d %v", w.Code, body)
	}
	if w, body := send(c, withToken("PUT", "/Moonfin/Pin", "owner", `{"pin":"2468"}`)); w.Code != 200 || body["enabled"] != true {
		t.Fatalf("set PIN = %d %v", w.Code, body)
	}
	if w, body := send(c, withToken("POST", "/Moonfin/Pin/Verify", "owner", `{"pin":"2468"}`)); w.Code != 200 || body["valid"] != true {
		t.Fatalf("verify PIN = %d %v", w.Code, body)
	}
}

func TestMemberIsNamedFromTheOwnersShareList(t *testing.T) {
	c := newCompanion(t, newFakePlex(t), t.TempDir())
	if w, _ := send(c, withToken("GET", "/Moonfin/Ping", "member", "")); w.Code != 401 {
		t.Fatalf("before the owner signs in, a member can't be named: %d", w.Code)
	}
	if err := c.saveOwnerToken("owner"); err != nil {
		t.Fatal(err)
	}
	_, who := send(c, withToken("GET", "/Moonfin/Whoami", "member", ""))
	if who["userId"] != 42.0 || who["admin"] != false || who["userName"] != "kid" || who["libraries"] == nil {
		t.Fatalf("whoami = %v", who)
	}
	if w, _ := send(c, withToken("GET", "/Moonfin/Admin/Configuration", "member", "")); w.Code != 403 {
		t.Fatalf("a member must not reach admin routes: %d", w.Code)
	}
	// A managed Home member has no username or email, so the name comes from
	// the owner's Home list.
	if _, who := send(c, withToken("GET", "/Moonfin/Whoami", "managed", "")); who["userId"] != 43.0 || who["userName"] != "Little One" {
		t.Fatalf("managed member = %v", who)
	}
}

func TestTokenPlacesAndRefusals(t *testing.T) {
	c := newCompanion(t, newFakePlex(t), t.TempDir())
	if w, _ := send(c, withToken("GET", "/Moonfin/Ping", "", "")); w.Code != 401 {
		t.Fatalf("anonymous = %d", w.Code)
	}
	if w, _ := send(c, withToken("GET", "/Moonfin/Ping", "bogus", "")); w.Code != 401 {
		t.Fatalf("bogus = %d", w.Code)
	}
	r := withToken("GET", "/Moonfin/Ping", "", "")
	r.Header.Set("Authorization", `MediaBrowser Client="Moonfin", Device="Linux", DeviceId="d", Version="1", Token="owner"`)
	if w, _ := send(c, r); w.Code != 200 {
		t.Fatalf("MediaBrowser header = %d", w.Code)
	}
	if w, _ := send(c, withToken("GET", "/Moonfin/Ping?X-Plex-Token=owner", "", "")); w.Code != 200 {
		t.Fatalf("query token = %d", w.Code)
	}
}

func TestPlexDownIsBadGateway(t *testing.T) {
	f := newFakePlex(t)
	c := newCompanion(t, f, t.TempDir())
	f.pms.Close()
	if w, _ := send(c, withToken("GET", "/Moonfin/Ping", "owner", "")); w.Code != 502 {
		t.Fatalf("Plex down = %d", w.Code)
	}
}

func TestCookieWritesOnlyFromTheCompanionsOwnPages(t *testing.T) {
	c := newCompanion(t, newFakePlex(t), t.TempDir())
	post := func(origin string) int {
		r := httptest.NewRequest("POST", "http://companion:32500/Moonfin/Admin/Configuration", strings.NewReader(`{"TmdbApiKey":"k"}`))
		r.AddCookie(&http.Cookie{Name: cookieToken, Value: "owner"})
		if origin != "" {
			r.Header.Set("Origin", origin)
		}
		w, _ := send(c, r)
		return w.Code
	}
	if code := post("http://companion:8080"); code != 401 {
		t.Fatalf("another origin on the same host = %d", code)
	}
	if code := post("http://companion:32500"); code != 204 {
		t.Fatalf("own page = %d", code)
	}

	// Behind a proxy that rewrites Host, the browser's host arrives as
	// X-Forwarded-Host.
	r := httptest.NewRequest("POST", "http://moonbase:32500/Moonfin/Admin/Configuration", strings.NewReader(`{}`))
	r.AddCookie(&http.Cookie{Name: cookieToken, Value: "owner"})
	r.Header.Set("Origin", "https://moonbase.example.com")
	r.Header.Set("X-Forwarded-Host", "moonbase.example.com")
	if w, _ := send(c, r); w.Code != 204 {
		t.Fatalf("behind a proxy = %d", w.Code)
	}
}

func TestSettingsSurviveARestart(t *testing.T) {
	f, dir := newFakePlex(t), t.TempDir()
	c := newCompanion(t, f, dir)
	if w, _ := send(c, withToken("POST", "/Moonfin/Settings/Profile/tv", "owner", `{"profile":{"navbarPosition":"bottom"}}`)); w.Code/100 != 2 {
		t.Fatalf("save = %d", w.Code)
	}
	again := newCompanion(t, f, dir)
	_, got := send(again, withToken("GET", "/Moonfin/Settings/Resolved/tv", "owner", ""))
	if got["navbarPosition"] != "bottom" {
		t.Fatalf("after restart = %v", got)
	}
	if c.clientID != again.clientID {
		t.Fatal("the client id must stay the same across restarts")
	}
}

func TestAdminSignIn(t *testing.T) {
	f, dir := newFakePlex(t), t.TempDir()
	c := newCompanion(t, f, dir)

	w, _ := send(c, httptest.NewRequest("GET", "http://companion:32500/admin", nil))
	if w.Code != 302 || w.Header().Get("Location") != "/admin/signin" {
		t.Fatalf("signed-out admin page = %d %s", w.Code, w.Header().Get("Location"))
	}

	w, _ = send(c, httptest.NewRequest("GET", "http://companion:32500/admin/signin", nil))
	loc := w.Header().Get("Location")
	if w.Code != 302 || !strings.HasPrefix(loc, plexAuthPage) || !strings.Contains(loc, "code=ABCD") ||
		!strings.Contains(loc, "forwardUrl=http%3A%2F%2Fcompanion%3A32500%2Fadmin%2Fcallback") {
		t.Fatalf("sign-in = %d %s", w.Code, loc)
	}
	pin := w.Result().Cookies()[0]

	callback := func() *httptest.ResponseRecorder {
		r := httptest.NewRequest("GET", "http://companion:32500/admin/callback", nil)
		r.AddCookie(pin)
		w, _ := send(c, r)
		return w
	}
	if w := callback(); w.Code != 200 || !strings.Contains(w.Body.String(), "hasn") {
		t.Fatalf("before approval = %d %s", w.Code, w.Body.String())
	}
	f.approved = "member"
	if w := callback(); w.Code != 403 {
		t.Fatalf("a member's sign-in = %d", w.Code)
	}
	f.approved = "owner"
	w = callback()
	if w.Code != 302 || w.Header().Get("Location") != "/admin" {
		t.Fatalf("owner's sign-in = %d", w.Code)
	}
	var token *http.Cookie
	for _, ck := range w.Result().Cookies() {
		if ck.Name == cookieToken {
			token = ck
		}
	}
	if token == nil || token.Value != "owner" || !token.HttpOnly {
		t.Fatalf("token cookie = %+v", token)
	}
	if b, err := os.ReadFile(filepath.Join(dir, "owner-token")); err != nil || string(b) != "owner" {
		t.Fatalf("owner token file = %q %v", b, err)
	}
	if info, _ := os.Stat(filepath.Join(dir, "owner-token")); info.Mode().Perm() != 0o600 {
		t.Fatalf("owner token file mode = %v", info.Mode())
	}

	r := httptest.NewRequest("GET", "http://companion:32500/admin", nil)
	r.AddCookie(token)
	if w, _ := send(c, r); w.Code != 200 || !strings.Contains(w.Body.String(), `window.moonbaseHost = {"name":"Plex"};`) ||
		strings.Contains(w.Body.String(), `<div class="moonbaseHostBar"><a `) {
		t.Fatalf("admin page = %d", w.Code)
	}
}

func TestPreflightAllowsTheTokenHeader(t *testing.T) {
	c := newCompanion(t, newFakePlex(t), t.TempDir())
	r := httptest.NewRequest("OPTIONS", "/Moonfin/Settings", nil)
	r.Header.Set("Origin", "https://app.example")
	w, _ := send(c, r)
	if w.Code != 204 || !strings.Contains(w.Header().Get("Access-Control-Allow-Headers"), "X-Plex-Token") ||
		w.Header().Get("Access-Control-Allow-Origin") != "*" {
		t.Fatalf("preflight = %d %v", w.Code, w.Header())
	}
}
