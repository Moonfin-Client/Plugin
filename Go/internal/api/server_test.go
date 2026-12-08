package api

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"reflect"
	"slices"
	"strconv"
	"strings"
	"testing"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
	"github.com/Moonfin-Client/Plugin/Go/internal/themes"
)

type fakeCatalog struct{}

func (fakeCatalog) Libraries(context.Context, Identity) ([]Library, error) {
	return []Library{{ID: "1", Name: "Movies", MediaType: "movie"}}, nil
}

func (fakeCatalog) Genres(context.Context, Identity) ([]Genre, error) {
	return []Genre{{ID: "g2", Name: "drama"}, {ID: "g1", Name: "Action"}, {ID: "g2", Name: "drama"}, {ID: "g3", Name: " "}, {ID: "g4", Name: "Comedy"}}, nil
}

// caller is the identity Silo's proxy stamps on a request. The zero value is
// an anonymous caller. admin is Silo's acting-admin decision, so an admin
// account's child profile reaches the plugin as a user.
type caller struct {
	user      int
	admin     bool
	profileID string
	profile   string
	name      string
	primary   bool
}

var (
	anon      = caller{}
	adminMain = caller{user: 2, admin: true, profileID: "20", profile: "test"}
	adminKid  = caller{user: 2, profileID: "21", profile: "Kid"}
	userMain  = caller{user: 3, profileID: "30", profile: "Main", name: "pat", primary: true}
	userKids  = caller{user: 3, profileID: "31", profile: "Kids", name: "pat"}
	other     = caller{user: 4, profileID: "40", profile: "Main"}
)

func (c caller) headers() map[string]string {
	h := map[string]string{"Content-Type": "application/json"}
	if c.user == 0 {
		return h
	}
	h["X-Silo-User-Id"] = fmt.Sprint(c.user)
	h["X-Silo-User-Role"] = "user"
	if c.primary {
		h["X-Silo-Profile-Primary"] = "true"
	}
	if c.admin {
		h["X-Silo-User-Role"] = "admin"
	}
	if c.profileID != "" {
		h["X-Silo-Profile-Id"] = c.profileID
	}
	if c.profile != "" {
		h["X-Silo-Profile-Name"] = c.profile
	}
	if c.name != "" {
		h["X-Silo-User-Name"] = c.name
	}
	return h
}

// headerIdentity reads the headers caller.headers sets, the way silo.Identify
// does.
func headerIdentity(r *http.Request) (Identity, error) {
	id, err := strconv.Atoi(r.Header.Get("X-Silo-User-Id"))
	if err != nil || id <= 0 {
		return Identity{}, ErrSignedOut
	}
	return Identity{
		UserID:      id,
		Admin:       r.Header.Get("X-Silo-User-Role") == "admin",
		UserName:    r.Header.Get("X-Silo-User-Name"),
		ProfileID:   r.Header.Get("X-Silo-Profile-Id"),
		ProfileName: r.Header.Get("X-Silo-Profile-Name"),
		Primary:     r.Header.Get("X-Silo-Profile-Primary") == "true",
	}, nil
}

func testHost(kv store.KV) Host {
	return Host{Name: "Silo", KV: kv, Catalog: fakeCatalog{}, Identify: headerIdentity, AdminBackURL: "/admin/plugins"}
}

func newTestServer() *Server {
	return NewServer("1.2.3", testHost(store.NewMemKV()))
}

// serve runs one request through the handler. Query values that aren't
// strings are sent as JSON, the way Silo's proxy passes them on.
func serve(ctx context.Context, s *Server, c caller, method, path, body string, query map[string]any) *http.Response {
	q := url.Values{}
	for k, v := range query {
		if str, ok := v.(string); ok {
			q.Set(k, str)
		} else {
			b, _ := json.Marshal(v)
			q.Set(k, string(b))
		}
	}
	target := (&url.URL{Path: path, RawQuery: q.Encode()}).RequestURI()
	r := httptest.NewRequestWithContext(ctx, method, target, strings.NewReader(body))
	for k, v := range c.headers() {
		r.Header.Set(k, v)
	}
	w := httptest.NewRecorder()
	s.ServeHTTP(w, r)
	return w.Result()
}

func readAll(t *testing.T, resp *http.Response) []byte {
	t.Helper()
	b, err := io.ReadAll(resp.Body)
	if err != nil {
		t.Fatal(err)
	}
	return b
}

func call(t *testing.T, s *Server, c caller, method, path, body string, query map[string]any) (int, map[string]any) {
	t.Helper()
	resp := serve(context.Background(), s, c, method, path, body, query)
	raw := readAll(t, resp)
	var out map[string]any
	if len(raw) > 0 && strings.HasPrefix(resp.Header.Get("Content-Type"), "application/json") {
		if err := json.Unmarshal(raw, &out); err != nil {
			t.Fatalf("%s %s: bad JSON %q", method, path, raw)
		}
	}
	return resp.StatusCode, out
}

func TestAuthorizationMatrix(t *testing.T) {
	s := newTestServer()
	cases := []struct {
		c            caller
		method, path string
		want         int
	}{
		{anon, "GET", "/Moonfin/Ping", 401},
		{userKids, "GET", "/Moonfin/Ping", 200},
		{anon, "GET", "/Moonfin/Settings/Resolved/tv", 401},
		{userKids, "GET", "/Moonfin/Settings/Resolved/tv", 200},
		{userKids, "GET", "/Moonfin/Settings/Resolved/phone", 400},
		{userMain, "GET", "/Moonfin/Admin/Configuration", 403},
		{adminKid, "GET", "/Moonfin/Admin/Configuration", 403},
		{adminMain, "GET", "/Moonfin/Admin/Configuration", 200},
		{userMain, "GET", "/admin", 403},
		{adminMain, "GET", "/admin", 200},
		{userMain, "GET", "/Moonfin/Admin/Users", 403},
		{userMain, "POST", "/Moonfin/Admin/PushDefaults", 403},
		{adminMain, "GET", "/Moonfin/Settings/Stream", 501},
		{userMain, "GET", "/Moonfin/Nope", 404},
	}
	for _, tc := range cases {
		if got, _ := call(t, s, tc.c, tc.method, tc.path, "", nil); got != tc.want {
			t.Errorf("%+v %s %s = %d, want %d", tc.c, tc.method, tc.path, got, tc.want)
		}
	}
}

func TestGenresAreDedupedAndSortedByName(t *testing.T) {
	s := newTestServer()
	if code, _ := call(t, s, anon, "GET", "/Moonfin/Genres", "", nil); code != 401 {
		t.Fatalf("anonymous = %d", code)
	}
	body := readAll(t, serve(context.Background(), s, userKids, "GET", "/Moonfin/Genres", "", nil))
	want := `{"Items":[{"Id":"g1","Name":"Action"},{"Id":"g4","Name":"Comedy"},{"Id":"g2","Name":"drama"}]}`
	if strings.TrimSpace(string(body)) != want {
		t.Fatalf("genres = %s, want %s", body, want)
	}
}

func TestSettingsStayWithTheirProfile(t *testing.T) {
	s := newTestServer()
	if code, _ := call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"posterSize":"small"},"clientId":"x"}`, nil); code != 200 {
		t.Fatalf("save = %d", code)
	}
	if _, got := call(t, s, userKids, "GET", "/Moonfin/Settings/Resolved/tv", "", nil); got["posterSize"] != "small" {
		t.Fatalf("kids profile lost its setting: %v", got)
	}
	for _, c := range []caller{userMain, other, adminMain} {
		if _, got := call(t, s, c, "GET", "/Moonfin/Settings/Resolved/tv", "", nil); got["posterSize"] != nil {
			t.Fatalf("%+v sees another profile's setting: %v", c, got)
		}
		if code, _ := call(t, s, c, "GET", "/Moonfin/Settings", "", nil); code != 404 {
			t.Fatalf("%+v reads another profile's envelope: %d", c, code)
		}
	}
	renamed := userKids
	renamed.profile = "Little ones"
	if _, got := call(t, s, renamed, "GET", "/Moonfin/Settings/Resolved/tv", "", nil); got["posterSize"] != "small" {
		t.Fatalf("a renamed profile lost its settings: %v", got)
	}
	if code, _ := call(t, s, userKids, "DELETE", "/Moonfin/Settings", "", nil); code != 200 {
		t.Fatal("delete failed")
	}
	if code, _ := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil); code != 404 {
		t.Fatal("settings survived delete")
	}
}

func TestAdminDefaultsAndPush(t *testing.T) {
	s := newTestServer()
	call(t, s, userMain, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"a":1}}`, nil)
	saveConfig(t, s, map[string]any{"DefaultUserSettings": map[string]any{"b": 2, "c": nil}})
	if _, got := call(t, s, other, "GET", "/Moonfin/Settings/Resolved/tv", "", nil); got["b"] != 2.0 {
		t.Fatalf("a new profile must get the defaults: %v", got)
	}
	if _, got := call(t, s, userKids, "GET", "/Moonfin/Ping", "", nil); got["defaultSettings"].(map[string]any)["b"] != 2.0 {
		t.Fatalf("ping must carry the defaults: %v", got)
	}

	code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/PushDefaults", "", map[string]any{"overwrite": "true"})
	if code != 200 || got["usersAffected"] != 1.0 {
		t.Fatalf("push = %d %v", code, got)
	}
	if _, env := call(t, s, userMain, "GET", "/Moonfin/Settings", "", nil); env["tv"] != nil || env["global"].(map[string]any)["b"] != 2.0 {
		t.Fatalf("overwrite must reset to the defaults: %v", env)
	}
	if _, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/PushDefaults", "", map[string]any{"overwrite": "True"}); got["overwrite"] != true {
		t.Fatalf("overwrite must ignore case: %v", got)
	}
}

// As on Jellyfin, changing a default leaves what users have stored alone.
// Apply Defaults is what moves them onto it.
func TestChangedDefaultsWaitForApplyDefaults(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{"DefaultUserSettings": map[string]any{"style": "classic"}})
	// Apps send every setting they hold, the ones from the defaults included.
	call(t, s, userMain, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"style":"classic"}}`, nil)
	saveConfig(t, s, map[string]any{"DefaultUserSettings": map[string]any{"style": "spotlight"}})
	style := func() any {
		_, got := call(t, s, userMain, "GET", "/Moonfin/Settings/Resolved/mobile", "", nil)
		return got["style"]
	}
	if got := style(); got != "classic" {
		t.Fatalf("a changed default must not replace a stored value, got %v", got)
	}
	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/PushDefaults", "", nil); code != 200 {
		t.Fatalf("push = %d", code)
	}
	if got := style(); got != "spotlight" {
		t.Fatalf("Apply Defaults must move the user onto the new default, got %v", got)
	}
}

func TestDeviceDefaults(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{
		"DefaultUserSettings":   map[string]any{"style": "classic", "size": "m"},
		"DefaultDeviceSettings": map[string]any{"tv": map[string]any{"style": "modern", "x": nil}, "bogus": map[string]any{"a": 1}},
	})
	if _, cfg := call(t, s, adminMain, "GET", "/Moonfin/Admin/Configuration", "", nil); !reflect.DeepEqual(cfg["DefaultDeviceSettings"], map[string]any{"tv": map[string]any{"style": "modern"}}) {
		t.Fatalf("device defaults must keep only cleaned device profiles: %v", cfg["DefaultDeviceSettings"])
	}
	resolved := func(c caller, profile string) map[string]any {
		_, got := call(t, s, c, "GET", "/Moonfin/Settings/Resolved/"+profile, "", nil)
		return got
	}
	if tv, mobile := resolved(userMain, "tv"), resolved(userMain, "mobile"); tv["style"] != "modern" || tv["size"] != "m" || mobile["style"] != "classic" {
		t.Fatalf("tv must get its own default over the shared ones: tv %v mobile %v", tv, mobile)
	}

	// As on Jellyfin, what users stored stays when a default changes, and
	// Apply Defaults moves each profile onto its own defaults.
	call(t, s, other, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"style":"spotlight","theme":"dark"}}`, nil)
	call(t, s, other, "POST", "/Moonfin/Settings/Profile/mobile", `{"profile":{"theme":"dark"}}`, nil)
	saveConfig(t, s, map[string]any{
		"DefaultUserSettings":   map[string]any{"style": "classic", "size": "m"},
		"DefaultDeviceSettings": map[string]any{"tv": map[string]any{"style": "retro", "theme": "light"}},
	})
	if got := resolved(other, "tv"); got["style"] != "spotlight" || got["theme"] != "dark" {
		t.Fatalf("a changed default must not replace stored values: %v", got)
	}
	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/PushDefaults", "", nil); code != 200 {
		t.Fatalf("push = %d", code)
	}
	if got := resolved(other, "tv"); got["style"] != "retro" || got["theme"] != "light" {
		t.Fatalf("Apply Defaults must give tv its own defaults: %v", got)
	}
	if got := resolved(other, "mobile"); got["style"] != "classic" || got["theme"] != "dark" {
		t.Fatalf("a tv default must leave mobile alone: %v", got)
	}

	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/PushDefaults", "", map[string]any{"overwrite": "true"}); code != 200 {
		t.Fatalf("reset = %d", code)
	}
	if tv, mobile := resolved(other, "tv"), resolved(other, "mobile"); tv["style"] != "retro" || tv["size"] != "m" || mobile["style"] != "classic" || mobile["theme"] != nil {
		t.Fatalf("a reset must keep each device on its own defaults: tv %v mobile %v", tv, mobile)
	}
}

func wantValue(t *testing.T, got, want any) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("got %#v, want %#v", got, want)
	}
}

func assertResolvedGuidePins(t *testing.T, s *Server, viewer caller, query M, want ...any) M {
	t.Helper()
	code, got := call(t, s, viewer, "GET", "/Moonfin/Settings/Resolved/tv", "", query)
	wantValue(t, code, 200)
	wantValue(t, got["liveTvSavedFilters"], append([]any{}, want...))
	return got
}

func postGuideSettings(t *testing.T, s *Server, viewer caller, path string, payload M, want int) M {
	t.Helper()
	body, err := json.Marshal(payload)
	wantValue(t, err, nil)
	code, got := call(t, s, viewer, "POST", path, string(body), nil)
	if code != want {
		t.Fatalf("%s returned %d, want %d: %v", path, code, want, got)
	}
	return got
}

func guideEdit(action string, value any) M {
	key := "filter"
	if action == "initializeIfAbsent" {
		key = "filters"
	}
	return M{"profile": M{}, "liveTvSavedFilterChange": M{"action": action, key: value}}
}

func TestGuidePinsUseGlobalDefaultsAndAtomicProfileEdits(t *testing.T) {
	s := newTestServer()
	const path = "/Moonfin/Settings/Profile/tv"
	const sports, news, movies = "group:Sports", "group:News", "group:Movies"
	saveConfig(t, s, M{
		"DefaultUserSettings":   M{"liveTvSavedFilters": []string{sports, news}},
		"DefaultDeviceSettings": M{"tv": M{"liveTvSavedFilters": []string{"group:TV"}}},
	})
	assertResolvedGuidePins(t, s, userMain, nil, sports, news)
	postGuideSettings(t, s, userMain, path, guideEdit("initializeIfAbsent", []string{movies}), 200)
	postGuideSettings(t, s, userMain, path, guideEdit("add", news), 200)
	postGuideSettings(t, s, userMain, "/Moonfin/Settings/Profile/mobile", M{"profile": M{"liveTvSavedFilters": []any{}}}, 200)
	assertResolvedGuidePins(t, s, userMain, nil, news, movies)
	postGuideSettings(t, s, adminMain, "/Moonfin/Admin/ApplyDefaults", M{
		"profiles": []string{"global"}, "keys": []string{"liveTvSavedFilters"}, "userIds": []string{"3~30"},
	}, 200)
	assertResolvedGuidePins(t, s, userMain, nil, sports, news, movies)
}

func TestGuidePinLimitCountsPersonalPinsAndExclusions(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, M{"DefaultUserSettings": M{"liveTvSavedFilters": []string{"group:Managed"}}})
	post := func(edit M, code int) {
		t.Helper()
		postGuideSettings(t, s, userMain, "/Moonfin/Settings/Profile/tv", edit, code)
	}
	pins := make([]string, 999)
	for i := range pins {
		pins[i] = fmt.Sprintf("group:%d", i)
	}
	post(guideEdit("initializeIfAbsent", pins), 200)
	post(guideEdit("add", pins[0]), 200)
	excess := guideEdit("add", "group:extra")
	excess["profile"] = M{"theme": "over-limit"}
	post(excess, 400)
	_, got := call(t, s, userMain, "GET", "/Moonfin/Settings/Resolved/tv", "", nil)
	wantValue(t, len(got["liveTvSavedFilters"].([]any)), len(pins))
	wantValue(t, got["theme"], nil)
	post(guideEdit("add", "group:Managed"), 200)
	post(guideEdit("remove", pins[0]), 200)
	post(guideEdit("add", "group:extra"), 200)
}

type failingIndexStore struct {
	store.KV
	fail bool
}

func (kv *failingIndexStore) Put(ctx context.Context, key string, value []byte) error {
	if key == keyIndex && kv.fail {
		return fmt.Errorf("index unavailable")
	}
	return kv.KV.Put(ctx, key, value)
}

func TestGuidePinRetryNotifiesAfterIndexWriteFailure(t *testing.T) {
	kv := &failingIndexStore{KV: store.NewMemKV(), fail: true}
	s := NewServer("1", testHost(kv))
	events := make(chan []byte, 2)
	s.notify.on = true
	s.notify.streams = map[int]map[chan []byte]struct{}{userMain.user: {events: {}}}
	const path = "/Moonfin/Settings/Profile/tv"
	edit := guideEdit("add", "group:News")
	postGuideSettings(t, s, userMain, path, edit, 500)
	wantValue(t, len(events), 0)
	kv.fail = false
	postGuideSettings(t, s, userMain, path, edit, 200)
	wantValue(t, len(events), 1)
	wantValue(t, string(<-events), `{"type":"settingsUpdated"}`)
}

func TestAdminGuidePinsEnforceLengthAndCapacityWithoutChangingDefaults(t *testing.T) {
	s := newTestServer()
	atLimit := "group:" + strings.Repeat("é", 509)
	config := func(pin string) M { return M{"DefaultUserSettings": M{"liveTvSavedFilters": []string{pin}}} }
	saveConfig(t, s, config(atLimit))
	postGuideSettings(t, s, adminMain, "/Moonfin/Admin/Configuration", config(atLimit+"é"), 400)
	tooMany := make([]string, 1001)
	for i := range tooMany {
		tooMany[i] = fmt.Sprintf("group:%d", i)
	}
	postGuideSettings(t, s, adminMain, "/Moonfin/Admin/Configuration", M{"DefaultUserSettings": M{"liveTvSavedFilters": tooMany}}, 400)
	assertResolvedGuidePins(t, s, other, nil, atLimit)
}

func TestWatchPartySubtitlesBelongToTheirHost(t *testing.T) {
	s := newTestServer()
	const path = "/Moonfin/WatchParty/31366623-4606-488f-b5c0-c837c80d0227"
	if _, got := call(t, s, other, "GET", path, "", nil); len(got) != 0 {
		t.Fatalf("an unknown room has no choice: %v", got)
	}
	if code, _ := call(t, s, userMain, "PUT", path, `{"subtitle":{"index":3,"language":"eng"}}`, nil); code != 200 {
		t.Fatalf("the first writer sets it, got %d", code)
	}
	if _, got := call(t, s, other, "GET", path, "", nil); got["subtitle"].(map[string]any)["index"] != 3.0 {
		t.Fatalf("members read the host's choice: %v", got)
	}
	if code, _ := call(t, s, other, "PUT", path, `{"subtitle":{"off":true}}`, nil); code != http.StatusForbidden {
		t.Fatalf("only the room's owner may change it, got %d", code)
	}
	if code, _ := call(t, s, userKids, "PUT", path, `{"subtitle":null}`, nil); code != http.StatusForbidden {
		t.Fatalf("another profile of the owner's account is not the owner, got %d", code)
	}
	if code, _ := call(t, s, userMain, "PUT", path, `{"subtitle":null}`, nil); code != 200 {
		t.Fatalf("the owner clears it, got %d", code)
	}
	for _, bad := range []string{`{}`, `null`, `{"other":1}`, `{"subtitle":3}`} {
		if code, _ := call(t, s, userMain, "PUT", path, bad, nil); code != 400 {
			t.Fatalf("%s must be refused, got %d", bad, code)
		}
	}
	if code, _ := call(t, s, userMain, "GET", "/Moonfin/WatchParty/not-a-room", "", nil); code != 400 {
		t.Fatalf("a malformed room id is refused, got %d", code)
	}
}

func TestWatchPartyAvatarsAreEachMembersOwn(t *testing.T) {
	s := newTestServer()
	const path = "/Moonfin/WatchParty/41366623-4606-488f-b5c0-c837c80d0227"
	// A guest posting first doesn't make them the subtitles' owner.
	if code, _ := call(t, s, other, "PUT", path+"/Avatar", `{"url":"/avatars/presets/fox.svg"}`, nil); code != 200 {
		t.Fatalf("a member posts their avatar, got %d", code)
	}
	if code, _ := call(t, s, userMain, "PUT", path+"/Avatar", `{"url":"https://api.dicebear.com/9.x/x/svg?seed=a"}`, nil); code != 200 {
		t.Fatalf("another member posts theirs, got %d", code)
	}
	if code, _ := call(t, s, userMain, "PUT", path, `{"subtitle":{"off":true}}`, nil); code != 200 {
		t.Fatalf("the host still claims the subtitles, got %d", code)
	}
	_, got := call(t, s, userKids, "GET", path, "", nil)
	avatars, _ := got["avatars"].(map[string]any)
	if avatars["40"] != "/avatars/presets/fox.svg" || avatars["30"] == nil {
		t.Fatalf("avatars by profile id: %v", got)
	}
	for _, bad := range []string{`{"url":"javascript:alert(1)"}`, `{"url":"avatars/x.svg"}`, `{"url":""}`} {
		if code, _ := call(t, s, other, "PUT", path+"/Avatar", bad, nil); code != 400 {
			t.Fatalf("%s must be refused, got %d", bad, code)
		}
	}
}

func TestAdminTargetsOneProfile(t *testing.T) {
	s := newTestServer()
	for _, c := range []caller{userMain, userKids} {
		call(t, s, c, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"a":1}}`, nil)
	}
	saveConfig(t, s, map[string]any{"DefaultUserSettings": map[string]any{"b": 2}})
	body := readAll(t, serve(context.Background(), s, adminMain, "GET", "/Moonfin/Admin/Users", "", nil))
	if !strings.Contains(string(body), `"Profiles":[{"Id":"3~30","Name":"Main","Primary":true},{"Id":"3~31","Name":"Kids","Primary":false}]`) {
		t.Fatalf("users must list their profiles: %s", body)
	}
	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/PushDefaults/3~31", "", map[string]any{"overwrite": "true"}); code != 200 {
		t.Fatalf("push to one profile = %d", code)
	}
	if _, env := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil); env["tv"] != nil {
		t.Fatalf("the picked profile must be reset: %v", env)
	}
	if _, env := call(t, s, userMain, "GET", "/Moonfin/Settings", "", nil); env["tv"] == nil {
		t.Fatalf("the account's other profile must stay: %v", env)
	}
	if code, got := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Users/3~31", "", nil); code != 200 || got["profilesRemoved"] != 1.0 {
		t.Fatalf("delete one profile = %d %v", code, got)
	}
	if code, _ := call(t, s, userMain, "GET", "/Moonfin/Settings", "", nil); code != 200 {
		t.Fatal("the account's other profile must keep its settings")
	}
	if code, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Users/x~31", "", nil); code != 400 {
		t.Fatalf("a malformed target is refused, got %d", code)
	}
}

func TestDeleteUserRemovesEveryProfile(t *testing.T) {
	s := newTestServer()
	for _, c := range []caller{userMain, userKids, other} {
		call(t, s, c, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"a":1}}`, nil)
		call(t, s, c, "POST", "/Moonfin/Collections/42/Order", `["a"]`, nil)
	}
	if code, _ := call(t, s, userMain, "DELETE", "/Moonfin/Admin/Users/3", "", nil); code != http.StatusForbidden {
		t.Fatalf("only an admin may remove a user's data, got %d", code)
	}
	if code, got := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Users/3", "", nil); code != 200 || got["profilesRemoved"] != 2.0 {
		t.Fatalf("delete = %d %v", code, got)
	}
	for _, c := range []caller{userMain, userKids} {
		if code, _ := call(t, s, c, "GET", "/Moonfin/Settings", "", nil); code != http.StatusNotFound {
			t.Fatalf("%v kept settings", c)
		}
		if raw := readAll(t, serve(context.Background(), s, c, "GET", "/Moonfin/Collections/42/Order", "", nil)); string(bytes.TrimSpace(raw)) != "[]" {
			t.Fatalf("%v kept a collection order: %s", c, raw)
		}
	}
	if code, _ := call(t, s, other, "GET", "/Moonfin/Settings", "", nil); code != 200 {
		t.Fatal("another account's settings must stay")
	}
	var index []indexEntry
	if _, err := s.loadJSON(context.Background(), keyIndex, &index); err != nil || len(index) != 1 || index[0].UserID != 4 {
		t.Fatalf("index = %v %v", index, err)
	}
}

func TestStorageLimitLeavesNoPhantomProfile(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{"DefaultUserSettings": map[string]any{"b": 2}})
	refused := 0
	for i := range store.MaxKeys {
		if code, _ := call(t, s, caller{user: 100 + i, profile: "P"}, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"a":1}}`, nil); code != 200 {
			refused = 100 + i
			break
		}
	}
	if refused == 0 {
		t.Fatal("the key limit was never reached")
	}
	var index []indexEntry
	if _, err := s.loadJSON(context.Background(), keyIndex, &index); err != nil {
		t.Fatal(err)
	}
	if slices.ContainsFunc(index, func(e indexEntry) bool { return e.UserID == refused }) {
		t.Fatal("a refused save must not leave its profile in the index")
	}
	for _, q := range []map[string]any{nil, {"overwrite": "true"}} {
		if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/PushDefaults", "", q); code != 200 {
			t.Fatalf("push %v at the key limit = %d %v", q, code, got)
		}
	}
}

func TestWholeEnvelopeSaveKeepsSyncOn(t *testing.T) {
	s := newTestServer()
	call(t, s, userMain, "POST", "/Moonfin/Settings", `{"settings":{"global":{"a":1}},"mergeMode":"replace"}`, nil)
	if _, env := call(t, s, userMain, "GET", "/Moonfin/Settings", "", nil); env["syncEnabled"] != true {
		t.Fatalf("a replace without syncEnabled must store it on: %v", env)
	}
	call(t, s, userMain, "POST", "/Moonfin/Settings", `{"settings":{"syncEnabled":false}}`, nil)
	if _, env := call(t, s, userMain, "GET", "/Moonfin/Settings", "", nil); env["syncEnabled"] != false {
		t.Fatalf("a merge must keep the sent syncEnabled: %v", env)
	}
}

func TestDetailsBlurRoundTrip(t *testing.T) {
	s := newTestServer()
	code, got := call(t, s, userMain, "POST", "/Moonfin/Settings/detailsScreenBlur/tv", `{"detailsScreenBlur":"55"}`, nil)
	if code != 200 || got["DetailsScreenBlur"] != "40" {
		t.Fatalf("blur save = %d %v", code, got)
	}
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Settings/detailsScreenBlur/tv", "", nil); got["DetailsScreenBlur"] != "40" {
		t.Fatalf("blur read = %v", got)
	}
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Settings/detailsScreenBlur", `{"detailsScreenBlur":"lots"}`, nil); code != 400 {
		t.Fatalf("non-numeric blur = %d", code)
	}
	// Smart-TV still pushes the old int field, so the string field every app syncs wins.
	call(t, s, userMain, "POST", "/Moonfin/Settings/Profile/mobile", `{"profile":{"detailsScreenBlur":"5","detailsBackdropBlur":30}}`, nil)
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Settings/detailsScreenBlur/mobile", "", nil); got["DetailsScreenBlur"] != "5" {
		t.Fatalf("detailsScreenBlur must win over detailsBackdropBlur: %v", got)
	}
	call(t, s, userMain, "POST", "/Moonfin/Settings/Profile/desktop", `{"profile":{"detailsBackdropBlur":15}}`, nil)
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Settings/detailsScreenBlur/desktop", "", nil); got["DetailsScreenBlur"] != "15" {
		t.Fatalf("an old client's detailsBackdropBlur must still be read: %v", got)
	}
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Settings/detailsScreenOpacity", "", nil); got["DetailsScreenOpacity"] != 90.0 {
		t.Fatalf("default opacity = %v", got)
	}
}

func TestSyncDisabledTurnsSettingsOff(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{"EnableSettingsSync": false, "TmdbApiKey": " k "})
	if code, _ := call(t, s, userMain, "GET", "/Moonfin/Settings/Resolved/tv", "", nil); code != http.StatusServiceUnavailable {
		t.Fatalf("resolved = %d", code)
	}
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Ping", "", nil); got["settingsSyncEnabled"] != false || got["tmdbAvailable"] != true {
		t.Fatalf("ping = %v", got)
	}
}

func TestMessagesReachTheirAudience(t *testing.T) {
	s := newTestServer()
	post := func(body string) map[string]any {
		t.Helper()
		code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Messages", body, nil)
		if code != 200 {
			t.Fatalf("post %s = %d %v", body, code, got)
		}
		return got["item"].(map[string]any)
	}
	post(`{"title":"For all","color":"purple","actionUrl":"javascript:alert(1)","actionLabel":"Go"}`)
	post(`{"title":"For admins","audience":"admins"}`)
	post(`{"title":"For user 3","audience":"users","targetUserIds":["3","x","3"]}`)
	post(`{"title":"Over","endUtc":"2000-01-01T00:00:00Z"}`)
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Admin/Messages", `{"title":"x"}`, nil); code != 403 {
		t.Fatal("a user must not post messages")
	}

	titles := func(c caller) []string {
		_, got := call(t, s, c, "GET", "/Moonfin/Messages", "", nil)
		var out []string
		for _, item := range got["items"].([]any) {
			out = append(out, item.(map[string]any)["Title"].(string))
		}
		return out
	}
	if got := strings.Join(titles(userKids), ","); got != "For user 3,For all" {
		t.Errorf("user 3 sees %q", got)
	}
	if got := strings.Join(titles(other), ","); got != "For all" {
		t.Errorf("user 4 sees %q", got)
	}
	if got := strings.Join(titles(adminKid), ","); got != "For all" {
		t.Errorf("an admin's child profile sees %q", got)
	}
	if got := strings.Join(titles(adminMain), ","); got != "For admins,For all" {
		t.Errorf("admin sees %q", got)
	}

	_, all := call(t, s, adminMain, "GET", "/Moonfin/Admin/Messages", "", nil)
	first := all["items"].([]any)[2].(map[string]any)
	if first["Color"] != "white" || first["ActionUrl"] != nil || first["ActionLabel"] != nil {
		t.Errorf("sanitize let through %v", first)
	}
	if code, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Messages/"+first["Id"].(string), "", nil); code != 200 {
		t.Fatal("delete failed")
	}
	if code, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Messages/nope", "", nil); code != 404 {
		t.Fatal("deleting a missing message must 404")
	}
}

func TestDeletingNothingUsesNoStorage(t *testing.T) {
	kv := store.NewMemKV()
	s := NewServer("1", testHost(kv))
	for i := range 5 {
		c := caller{user: 10 + i, profile: "P"}
		if code, _ := call(t, s, c, "DELETE", "/Moonfin/Settings", "", nil); code != 200 {
			t.Fatalf("delete = %d", code)
		}
	}
	if _, found, _ := kv.Get(context.Background(), settingsKey(Identity{UserID: 10, ProfileName: "P"})); found {
		t.Fatal("deleting settings that were never stored must not write a key")
	}
}

// saveConfig saves plugin settings the way the admin page does.
func saveConfig(t *testing.T, s *Server, config map[string]any) {
	t.Helper()
	body, _ := json.Marshal(config)
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Configuration", string(body), nil); code != http.StatusNoContent {
		t.Fatalf("save config = %d %v", code, got)
	}
}

func TestAdminConfigurationRoundTrip(t *testing.T) {
	s := newTestServer()
	call(t, s, adminMain, "POST", "/Moonfin/Admin/Messages", `{"title":"Hi"}`, nil)
	_, got := call(t, s, adminMain, "GET", "/Moonfin/Admin/Configuration", "", nil)
	if got["EnableSettingsSync"] != true || got["MdblistOfficialListsMaxItems"] != 250.0 || len(got["Messages"].([]any)) != 1 {
		t.Fatalf("a fresh install must answer Jellyfin's defaults and the stored messages: %v", got)
	}

	got["TmdbApiKey"] = "k"
	got["DefaultUserSettings"] = map[string]any{"NavbarPosition": "bottom", "x": nil}
	got["Messages"] = []any{}
	saveConfig(t, s, got)

	_, again := call(t, s, adminMain, "GET", "/Moonfin/Admin/Configuration", "", nil)
	if again["TmdbApiKey"] != "k" || len(again["Messages"].([]any)) != 1 {
		t.Fatalf("saving the page must keep its fields and leave messages alone: %v", again)
	}
	if d := again["DefaultUserSettings"].(map[string]any); d["navbarPosition"] != "bottom" || len(d) != 1 {
		t.Fatalf("defaults must be stored cleaned: %v", d)
	}
	if _, ping := call(t, s, userKids, "GET", "/Moonfin/Ping", "", nil); ping["tmdbAvailable"] != true {
		t.Fatal("ping must read the saved key")
	}
}

func TestAdminUsersComeFromSyncedProfiles(t *testing.T) {
	s := newTestServer()
	for _, c := range []caller{userMain, userKids, adminMain} {
		call(t, s, c, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"a":1}}`, nil)
	}
	resp := serve(context.Background(), s, adminMain, "GET", "/Moonfin/Admin/Users", "", nil)
	var users []map[string]any
	if err := json.Unmarshal(readAll(t, resp), &users); err != nil {
		t.Fatal(err)
	}
	if len(users) != 2 || users[0]["Id"] != "3" || users[0]["Name"] != "pat" || users[1]["Name"] != "Account 2" ||
		users[1]["Policy"].(map[string]any)["IsAdministrator"] != true {
		t.Fatalf("users = %v", users)
	}
}

func TestAdminPageServesTheJellyfinPage(t *testing.T) {
	s := newTestServer()
	page := string(readAll(t, serve(context.Background(), s, adminMain, "GET", "/admin", "", nil)))
	for _, want := range []string{`<script src="admin-assets/host.js?v=1.2.3">`, `id="MoonfinConfigPage"`, "MoonfinConfig.pluginUniqueId",
		`id="DefaultLiveTvCategoryDisplay"`,
		`window.moonbaseHost = {"name":"Silo"};`, `href="/admin/plugins" title="Back to Silo"`, "Moonbase 1.2.3 for Silo"} {
		if !strings.Contains(page, want) {
			t.Errorf("page is missing %q", want)
		}
	}
	for _, asset := range []string{"/admin-assets/host.js", "/admin-assets/host.css", "/admin-assets/fonts/MaterialIcons-Regular.woff2", "/Moonfin/Assets/icon.png"} {
		resp := serve(context.Background(), s, adminMain, "GET", asset, "", nil)
		if resp.StatusCode != 200 || resp.Header.Get("Content-Type") == "" || len(readAll(t, resp)) == 0 {
			t.Errorf("%s = %d %q", asset, resp.StatusCode, resp.Header.Get("Content-Type"))
		}
	}
	if resp := serve(context.Background(), s, adminMain, "GET", "/admin-assets/configPage.html", "", nil); resp.StatusCode != 404 {
		t.Error("the raw page must not be served as an asset")
	}
}

// Values saved on Silo's form by earlier releases still count until the
// page is first saved.
func TestOldFormValuesReachTheRoutes(t *testing.T) {
	s := newTestServer()
	entries := byCard(t, map[string]any{
		"EnableSettingsSync": true, "TmdbApiKey": "native-key", "SeerrEnabled": true,
		"navbarPosition": "bottom", "use24HourClock": "true", "confirmExit": "",
		"mediaBarItemCount": "10", "browsingBlur": 12.0, "themeMusicVolume": 40.0,
		"mediaSegmentActionIntro": "skip", "mediaSegmentActionOutro": "askToSkip",
		"bottomNavbarTab1": "home", "bottomNavbarTab2": "", "bottomNavbarTab3": "home",
		"seasonalRowShownHolidays": []any{"christmas"},
	})
	s.SetNative(entries)
	_, got := call(t, s, userKids, "GET", "/Moonfin/Settings/Resolved/tv", "", nil)
	want := map[string]any{"navbarPosition": "bottom", "use24HourClock": true, "mediaBarItemCount": 10.0,
		"browsingBlur": "12", "themeMusicVolume": 40.0, "tmdbApiKey": "native-key",
		"mediaSegmentActions": "intro:skip,outro:askToSkip"}
	for k, v := range want {
		if got[k] != v {
			t.Errorf("%s = %#v, want %#v", k, got[k], v)
		}
	}
	if _, set := got["confirmExit"]; set {
		t.Error("Not set must stay unset")
	}
	if tabs, _ := got["bottomNavbarTabs"].([]any); len(tabs) != 1 || tabs[0] != "home" {
		t.Errorf("bottom tabs must skip blanks and repeats: %v", got["bottomNavbarTabs"])
	}
	if hidden, _ := got["seasonalRowHiddenHolidays"].([]any); len(hidden) == 0 || slices.Contains(hidden, any("christmas")) {
		t.Errorf("hidden holidays must be every holiday not ticked: %v", got["seasonalRowHiddenHolidays"])
	}
}

// byCard puts form values on the cards the generated table assigns them to.
func byCard(t *testing.T, values map[string]any) map[string]map[string]any {
	t.Helper()
	out := map[string]map[string]any{}
	for k, v := range values {
		i := slices.IndexFunc(formFields, func(f formField) bool { return f.Field == k })
		if i < 0 {
			t.Fatalf("%s isn't on the form", k)
		}
		if out[formFields[i].Entry] == nil {
			out[formFields[i].Entry] = map[string]any{}
		}
		out[formFields[i].Entry][k] = v
	}
	return out
}

func TestPageSaveKeepsTheOldFormValues(t *testing.T) {
	s := newTestServer()
	s.SetNative(byCard(t, map[string]any{"TmdbApiKey": "form-key", "navbarPosition": "bottom", "use24HourClock": "true"}))
	_, cfg := call(t, s, adminMain, "GET", "/Moonfin/Admin/Configuration", "", nil)
	if cfg["TmdbApiKey"] != "form-key" || cfg["DefaultUserSettings"].(map[string]any)["navbarPosition"] != "bottom" {
		t.Fatalf("the page must read the old form's values: %v", cfg)
	}
	delete(cfg["DefaultUserSettings"].(map[string]any), "use24HourClock")
	saveConfig(t, s, cfg)

	_, again := call(t, s, adminMain, "GET", "/Moonfin/Admin/Configuration", "", nil)
	d := again["DefaultUserSettings"].(map[string]any)
	if again["TmdbApiKey"] != "form-key" || d["navbarPosition"] != "bottom" {
		t.Fatalf("a page save must keep what it read: %v", again)
	}
	if _, back := d["use24HourClock"]; back {
		t.Fatal("a value cleared on the page must not come back from the old form")
	}
	if _, shown := again[keyFormMoved]; shown {
		t.Fatal("the marker is internal")
	}
}

func theme(t *testing.T, id, name string) string {
	t.Helper()
	raw, err := os.ReadFile("testdata/theme.json")
	if err != nil {
		t.Fatal(err)
	}
	var m map[string]any
	_ = json.Unmarshal(raw, &m)
	m["id"], m["displayName"] = id, name
	out, _ := json.Marshal(m)
	return string(out)
}

func TestThemes(t *testing.T) {
	// Silo's store, where themes must stay out of the packed buckets.
	s := NewServer("1.2.3", testHost(&store.Packed{KV: store.NewMemKV(), Pack: PerProfileKey}))
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Admin/Themes", theme(t, "dusk", "Dusk"), nil); code != http.StatusForbidden {
		t.Fatalf("only an admin may upload, got %d", code)
	}
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", `{"id":"x"}`, nil); code != 400 || len(got["errors"].([]any)) == 0 {
		t.Fatalf("an invalid theme must be refused with its errors: %d %v", code, got)
	}
	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", theme(t, "moonfin", "Mine"), nil); code != 400 {
		t.Fatal("a built-in theme id must be refused")
	}
	big := `{"id":"big","displayName":"` + strings.Repeat("x", themes.MaxBytes) + `"}`
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", big, nil); code != 400 || !strings.Contains(fmt.Sprint(got["errors"]), "exceeds max size") {
		t.Fatalf("an oversized theme must say it's too big: %d %v", code, got)
	}
	for i, name := range []string{"Eve", "Dawn", "Cobalt", "Birch", "Amber"} {
		if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", theme(t, fmt.Sprintf("t%d", i), name), nil); code != 200 || got["success"] != true {
			t.Fatalf("upload %s = %d %v", name, code, got)
		}
	}
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", theme(t, "t5", "Extra"), nil); code != 400 {
		t.Fatalf("a sixth theme must be refused: %d %v", code, got)
	}
	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", theme(t, "t0", "Eve 2"), nil); code != 200 {
		t.Fatal("replacing a theme must work at the limit")
	}

	resp := serve(context.Background(), s, userKids, "GET", "/Moonfin/Themes", "", nil)
	var list []map[string]any
	if err := json.Unmarshal(readAll(t, resp), &list); err != nil || len(list) != 5 || list[0]["displayName"] != "Amber" || list[4]["displayName"] != "Eve 2" {
		t.Fatalf("themes = %d %v", len(list), err)
	}
	if code, got := call(t, s, userKids, "GET", "/Moonfin/Themes/T3", "", nil); code != 200 || got["displayName"] != "Birch" {
		t.Fatalf("one theme = %d %v", code, got)
	}
	_, admin := call(t, s, adminMain, "GET", "/Moonfin/Admin/Themes", "", nil)
	if items := admin["items"].([]any); len(items) != 5 || items[0].(map[string]any)["checksumSha256"] == "" {
		t.Fatalf("admin list = %v", admin)
	}
	raw, _, _ := s.kv.Get(context.Background(), keyThemes)
	if len(raw) > 4<<10 {
		t.Errorf("five themes take %d bytes stored, want them compressed", len(raw))
	}

	if code, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Themes/t3", "", nil); code != 200 {
		t.Fatal("delete failed")
	}
	if code, _ := call(t, s, userKids, "GET", "/Moonfin/Themes/t3", "", nil); code != 404 {
		t.Fatal("a deleted theme must be gone")
	}
	if code, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Themes/t3", "", nil); code != 404 {
		t.Fatal("deleting a missing theme must answer 404")
	}
}

func TestThemeVersions(t *testing.T) {
	s := newTestServer()
	var m map[string]any
	_ = json.Unmarshal([]byte(theme(t, "dusk", "Dusk")), &m)
	m["schemaVersion"], m["navSurface"], m["edgeGlow"] = 2, "glass", true
	m["layout"] = map[string]any{"tv": map[string]any{"navbarPosition": "left"}}
	body, _ := json.Marshal(m)
	code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", string(body), nil)
	if _, isList := got["warnings"].([]any); code != 200 || !isList {
		t.Fatalf("a version 2 upload must pass and list its warnings: %d %v", code, got)
	}
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", "{nope", nil); code != 400 || got["error"] == nil || len(got["errors"].([]any)) == 0 {
		t.Fatalf("bad JSON must answer with error and errors: %d %v", code, got)
	}

	list := func(query map[string]any) map[string]any {
		var out []map[string]any
		if err := json.Unmarshal(readAll(t, serve(context.Background(), s, userMain, "GET", "/Moonfin/Themes", "", query)), &out); err != nil || len(out) != 1 {
			t.Fatalf("themes = %v %v", out, err)
		}
		return out[0]
	}
	byID := func(query map[string]any) map[string]any {
		_, got := call(t, s, userMain, "GET", "/Moonfin/Themes/dusk", "", query)
		return got
	}
	for name, got := range map[string]map[string]any{"list": list(nil), "by id": byID(nil)} {
		if got["schemaVersion"] != 1.0 || got["transparentNavbarSurface"] != true || got["edgeGlow"] != true || got["layout"] == nil {
			t.Errorf("%s: a 3.1 app must get the version 1 copy with every key kept, got %v", name, got)
		}
	}
	for name, got := range map[string]map[string]any{"list": list(map[string]any{"schemaVersion": 2}), "by id": byID(map[string]any{"schemaVersion": "2"})} {
		if _, added := got["transparentNavbarSurface"]; got["schemaVersion"] != 2.0 || added {
			t.Errorf("%s: schemaVersion=2 must get the stored file, got %v", name, got)
		}
	}
}

func TestReservedThemeIDs(t *testing.T) {
	s := newTestServer()
	for _, id := range []string{"moonfin", "neon_pulse", "glass", "8bit_hero"} {
		if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/Themes", theme(t, id, "Mine"), nil); code != 400 || !strings.Contains(fmt.Sprint(got["errors"]), "built-in") {
			t.Fatalf("%s must be refused as a built-in id: %d %v", id, code, got)
		}
	}

	// A glass theme uploaded before the id was reserved.
	ctx := context.Background()
	set, _ := s.loadThemes(ctx)
	set.Items = append(set.Items, themeEntry{ID: "glass", DisplayName: "Old Glass", FileName: "glass.json"})
	set.Themes["glass"] = json.RawMessage(theme(t, "glass", "Old Glass"))
	if err := s.saveThemes(ctx, set); err != nil {
		t.Fatal(err)
	}
	if code, _ := call(t, s, userMain, "GET", "/Moonfin/Themes/glass", "", nil); code != 404 {
		t.Fatalf("apps must never get a theme under a reserved id, got %d", code)
	}
	resp := serve(ctx, s, userMain, "GET", "/Moonfin/Themes", "", nil)
	if body := strings.TrimSpace(string(readAll(t, resp))); body != "[]" {
		t.Fatalf("the list must leave out a reserved id, got %s", body)
	}
	if _, admin := call(t, s, adminMain, "GET", "/Moonfin/Admin/Themes", "", nil); len(admin["items"].([]any)) != 1 {
		t.Fatalf("admins must still see it so they can delete it: %v", admin)
	}
	if code, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/Themes/glass", "", nil); code != 200 {
		t.Fatalf("an old upload under a reserved id must stay deletable, got %d", code)
	}
}

func TestCollectionOrderIsKeptPerUser(t *testing.T) {
	kv := store.NewMemKV()
	s := NewServer("1", testHost(kv))
	order := func(c caller) []string {
		var ids []string
		if err := json.Unmarshal(readAll(t, serve(context.Background(), s, c, "GET", "/Moonfin/Collections/42/Order", "", nil)), &ids); err != nil {
			t.Fatal(err)
		}
		return ids
	}
	if got := order(userMain); got == nil || len(got) != 0 {
		t.Fatalf("no order yet must be an empty list, got %#v", got)
	}
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Collections/42/Order", `[" b ","a","b","",""]`, nil); code != 204 {
		t.Fatalf("save = %d", code)
	}
	if got := order(userMain); !reflect.DeepEqual(got, []string{"b", "a"}) {
		t.Fatalf("order = %v, want blanks and repeats dropped", got)
	}
	if got := order(userKids); len(got) != 0 {
		t.Fatalf("another profile sees %v", got)
	}
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Collections/42/Order", `[]`, nil); code != 204 || len(order(userMain)) != 0 {
		t.Fatal("an empty list must clear the order")
	}
	if code, _ := call(t, s, userKids, "POST", "/Moonfin/Collections/7/Order", `[]`, nil); code != 204 {
		t.Fatal("clearing nothing must still succeed")
	}
	if _, found, _ := kv.Get(context.Background(), ordersKey(Identity{UserID: 3, ProfileID: "31"})); found {
		t.Fatal("clearing an order that was never saved must not use a key")
	}
	call(t, s, userMain, "POST", "/Moonfin/Collections/42/Order", `["a","b"]`, nil)
	call(t, s, userMain, "POST", "/Moonfin/Collections/43/Order", `["c"]`, nil)
	if got := order(userMain); !reflect.DeepEqual(got, []string{"a", "b"}) {
		t.Fatalf("a second collection's order changed the first: %v", got)
	}
	long := `["` + strings.Repeat("9", maxOrderItemID+1) + `","d"]`
	call(t, s, userMain, "POST", "/Moonfin/Collections/42/Order", long, nil)
	if got := order(userMain); !reflect.DeepEqual(got, []string{"d"}) {
		t.Fatalf("an overlong item id must be dropped: %v", got)
	}
	ids := make([]string, 1500)
	for i := range ids {
		ids[i] = fmt.Sprintf(`"%019d"`, i)
	}
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Collections/44/Order", "["+strings.Join(ids, ",")+"]", nil); code != 204 {
		t.Fatalf("a large order within the cap = %d", code)
	}
	for c, code := 45, 0; code != http.StatusRequestEntityTooLarge; c++ {
		if c > 60 {
			t.Fatal("a profile's orders must have a size cap")
		}
		code, _ = call(t, s, userMain, "POST", fmt.Sprintf("/Moonfin/Collections/%d/Order", c), "["+strings.Join(ids, ",")+"]", nil)
	}
	if got := order(userMain); !reflect.DeepEqual(got, []string{"d"}) {
		t.Fatalf("a refused order must leave the saved ones alone: %v", got)
	}
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Collections/日本/Order", `["x"]`, nil); code != 400 {
		t.Fatal("an id with no ASCII letters or digits must be refused")
	}
	if code, _ := call(t, s, anon, "GET", "/Moonfin/Collections/42/Order", "", nil); code != 401 {
		t.Fatal("orders need a signed-in caller")
	}
}

func TestWatchPartyStoreKeepsLiveRooms(t *testing.T) {
	s := newTestServer()
	room := func(i int) string { return fmt.Sprintf("00000000-0000-4000-8000-%012d", i) }
	avatar := `{"url":"/avatars/presets/fox.svg"}`
	for i := 0; i < watchPartyRoomsPerAccount; i++ {
		if code, _ := call(t, s, other, "PUT", "/Moonfin/WatchParty/"+room(i)+"/Avatar", avatar, nil); code != 200 {
			t.Fatalf("room %d refused with %d", i, code)
		}
	}
	if code, _ := call(t, s, other, "PUT", "/Moonfin/WatchParty/"+room(99)+"/Avatar", avatar, nil); code != http.StatusServiceUnavailable {
		t.Fatalf("an account past its share of rooms is refused, got %d", code)
	}
	if code, _ := call(t, s, other, "PUT", "/Moonfin/WatchParty/"+room(0), `{"subtitle":null}`, nil); code != 200 {
		t.Fatalf("its existing rooms still take changes, got %d", code)
	}
	if code, _ := call(t, s, userMain, "PUT", "/Moonfin/WatchParty/"+room(0)+"/Avatar", avatar, nil); code != 200 {
		t.Fatalf("other members join its rooms, got %d", code)
	}
	if code, _ := call(t, s, userMain, "PUT", "/Moonfin/WatchParty/"+room(99)+"/Avatar", avatar, nil); code != 200 {
		t.Fatalf("another account starts its own room, got %d", code)
	}
	if _, got := call(t, s, other, "GET", "/Moonfin/WatchParty/"+room(0), "", nil); got["avatars"] == nil {
		t.Fatalf("the oldest room is kept: %v", got)
	}
	if code, _ := call(t, s, other, "GET", "/Moonfin/WatchParty/"+strings.Repeat("-", 36), "", nil); code != 400 {
		t.Fatalf("a room id that isn't a UUID is refused, got %d", code)
	}
}

func TestWatchPartyEndingARoomFreesItsSlot(t *testing.T) {
	s := newTestServer()
	room := func(i int) string { return fmt.Sprintf("/Moonfin/WatchParty/00000000-0000-4000-8000-%012d", i) }
	avatar := `{"url":"/avatars/presets/fox.svg"}`
	for i := 0; i < watchPartyRoomsPerAccount; i++ {
		call(t, s, other, "PUT", room(i)+"/Avatar", avatar, nil)
	}
	if code, _ := call(t, s, userMain, "DELETE", room(0), "", nil); code != http.StatusForbidden {
		t.Fatalf("another account can't end a room, got %d", code)
	}
	if code, _ := call(t, s, other, "DELETE", room(0), "", nil); code != http.StatusNoContent {
		t.Fatalf("with no subtitles claimed, the account that stored it ends it, got %d", code)
	}
	if _, got := call(t, s, other, "GET", room(0), "", nil); len(got) != 0 {
		t.Fatalf("an ended room is gone: %v", got)
	}
	if code, _ := call(t, s, other, "PUT", room(99)+"/Avatar", avatar, nil); code != 200 {
		t.Fatalf("the freed slot takes a new room, got %d", code)
	}

	if code, _ := call(t, s, userMain, "PUT", room(1), `{"subtitle":{"off":true}}`, nil); code != 200 {
		t.Fatalf("the host claims the subtitles, got %d", code)
	}
	for _, c := range []caller{other, userKids} {
		if code, _ := call(t, s, c, "DELETE", room(1), "", nil); code != http.StatusForbidden {
			t.Fatalf("only the subtitles' owner ends a claimed room, profile %s got %d", c.profileID, code)
		}
	}
	if code, _ := call(t, s, userMain, "DELETE", room(1), "", nil); code != http.StatusNoContent {
		t.Fatalf("the host ends it, got %d", code)
	}
	if code, _ := call(t, s, userMain, "DELETE", room(1), "", nil); code != http.StatusNoContent {
		t.Fatalf("ending a room that's already gone succeeds, got %d", code)
	}
	if code, _ := call(t, s, userMain, "DELETE", "/Moonfin/WatchParty/not-a-room", "", nil); code != 400 {
		t.Fatalf("a malformed room id is refused, got %d", code)
	}
}

// A host without profiles (Plex) lists just the account, which is the whole
// of its settings.
func TestAdminUsersWithoutProfiles(t *testing.T) {
	s := newTestServer()
	plexUser := caller{user: 9, name: "al"}
	call(t, s, plexUser, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"a":1}}`, nil)
	body := readAll(t, serve(context.Background(), s, adminMain, "GET", "/Moonfin/Admin/Users", "", nil))
	if !strings.Contains(string(body), `"Id":"9","Name":"al","Policy":{"IsAdministrator":false},"Profiles":[]`) {
		t.Fatalf("users = %s", body)
	}
}

func TestUserSettingsChangesOneUserOnOneDeviceOrAll(t *testing.T) {
	s := newTestServer()
	for _, p := range []string{"tv", "mobile"} {
		call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/"+p, `{"profile":{"posterSize":"small","theme":"dark"}}`, nil)
	}
	call(t, s, other, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"posterSize":"small"}}`, nil)
	size := func(c caller, profile string) any {
		_, got := call(t, s, c, "GET", "/Moonfin/Settings/Resolved/"+profile, "", nil)
		return got["posterSize"]
	}
	post := func(body string) int {
		code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/UserSettings", body, nil)
		return code
	}

	if code := post(`{"userId":"3~31","profile":"tv","set":{"posterSize":"grandparents"}}`); code != 200 {
		t.Fatalf("one device = %d", code)
	}
	if size(userKids, "tv") != "grandparents" || size(userKids, "mobile") != "small" || size(other, "tv") != "small" {
		t.Fatal("a device change must reach only that user's device")
	}
	if code := post(`{"userId":"3~31","profile":"global","set":{"posterSize":"large"}}`); code != 200 {
		t.Fatalf("all devices = %d", code)
	}
	for _, p := range []string{"tv", "mobile", "desktop"} {
		if size(userKids, p) != "large" {
			t.Errorf("a global change must reach %s, got %v", p, size(userKids, p))
		}
	}
	if code := post(`{"userId":"3~31","profile":"tv","unset":["posterSize"],"set":{"theme":"light"}}`); code != 200 {
		t.Fatalf("unset = %d", code)
	}
	if code := post(`{"userId":"3~31","profile":"global","unset":["posterSize"]}`); code != 200 || size(userKids, "mobile") != nil {
		t.Fatalf("unset everywhere = %d %v", code, size(userKids, "mobile"))
	}
	for _, body := range []string{`{}`, `{"userId":"3~31","profile":"phone","set":{"a":1}}`, `{"userId":"3~31","profile":"tv"}`, `{"userId":"3~31","profile":"tv","set":{"tmdbApiKey":"x"}}`} {
		if code := post(body); code != 400 {
			t.Errorf("%s must be refused, got %d", body, code)
		}
	}
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Admin/UserSettings", `{}`, nil); code != 403 {
		t.Errorf("a user must not change settings for others, got %d", code)
	}
}

func TestTailoredSettingsSurviveApplyDefaults(t *testing.T) {
	s := newTestServer()
	for _, p := range []string{"tv", "mobile"} {
		call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/"+p, `{"profile":{"posterSize":"small","clockBehavior":"always"}}`, nil)
	}
	saveConfig(t, s, map[string]any{"DefaultUserSettings": map[string]any{"posterSize": "large", "clockBehavior": "never"}})
	admin := func(path, body string) map[string]any {
		code, got := call(t, s, adminMain, "POST", path, body, nil)
		if code != 200 {
			t.Fatalf("%s %s = %d %v", path, body, code, got)
		}
		return got
	}
	resolved := func(profile string) map[string]any {
		_, got := call(t, s, userKids, "GET", "/Moonfin/Settings/Resolved/"+profile, "", nil)
		return got
	}
	tailored := func() any {
		_, env := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil)
		return env["tailoredSettings"]
	}

	// Large is everyone's default, so only extraLarge on TV is tailored.
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"tv","set":{"posterSize":"extraLarge"}}`)
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"mobile","set":{"posterSize":"large"}}`)
	if got := tailored(); !reflect.DeepEqual(got, map[string]any{"tv": []any{"posterSize"}}) {
		t.Fatalf("tailored = %v", got)
	}
	// The app saving its whole file keeps the marks.
	call(t, s, userKids, "POST", "/Moonfin/Settings", `{"settings":{"tv":{"posterSize":"extraLarge"}},"mergeMode":"replace"}`, nil)
	if tailored() == nil {
		t.Fatal("a whole-file save from the app must keep the tailored settings")
	}
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"posterSize":"extraLarge","clockBehavior":"always"}}`, nil)
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/mobile", `{"profile":{"posterSize":"small"}}`, nil)

	got := admin("/Moonfin/Admin/ApplyDefaults", `{}`)
	if got["tailoredKept"] != 1.0 {
		t.Errorf("merge must report the kept tailored setting: %v", got)
	}
	if tv := resolved("tv"); tv["posterSize"] != "extraLarge" || tv["clockBehavior"] != "never" {
		t.Errorf("merge must keep the tailored setting and push the rest: %v %v", tv["posterSize"], tv["clockBehavior"])
	}
	if m := resolved("mobile"); m["posterSize"] != "large" {
		t.Errorf("a setting that isn't tailored gets the default: %v", m["posterSize"])
	}
	admin("/Moonfin/Admin/ApplyDefaults", `{"overwrite":true}`)
	if tv := resolved("tv"); tv["posterSize"] != "extraLarge" || tailored() == nil {
		t.Errorf("a full reset must keep tailored settings: %v %v", tv["posterSize"], tailored())
	}
	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/ApplyDefaults", `{"resetTailored":true}`, nil); code != 400 {
		t.Errorf("resetTailored without a full reset must be refused, got %d", code)
	}
	// Back to everyone's value, or Not set, it's an ordinary setting again.
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"tv","set":{"posterSize":"large"}}`)
	if tailored() != nil {
		t.Errorf("a value matching the default must clear the mark: %v", tailored())
	}

	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"tv","set":{"posterSize":"extraLarge"}}`)
	got = admin("/Moonfin/Admin/ApplyDefaults", `{"overwrite":true,"resetTailored":true}`)
	if tv := resolved("tv"); tv["posterSize"] != "large" || tailored() != nil || got["tailoredKept"] != 0.0 {
		t.Errorf("a full reset with resetTailored must drop them: %v %v %v", tv["posterSize"], tailored(), got)
	}
}

func TestTailoredMarksFollowTheValues(t *testing.T) {
	s := newTestServer()
	for _, p := range []string{"tv", "mobile"} {
		call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/"+p, `{"profile":{"posterSize":"small"}}`, nil)
	}
	admin := func(body string) {
		if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/UserSettings", body, nil); code != 200 {
			t.Fatalf("%s = %d %v", body, code, got)
		}
	}
	tailored := func() any {
		_, env := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil)
		return env["tailoredSettings"]
	}
	admin(`{"userId":"3~31","profile":"global","set":{"clockBehavior":"inMenus"}}`)
	// The app saves its whole file without the mobile profile: its marks go with it.
	call(t, s, userKids, "POST", "/Moonfin/Settings", `{"settings":{"tv":{"clockBehavior":"inMenus"}},"mergeMode":"replace"}`, nil)
	if got := tailored(); !reflect.DeepEqual(got, map[string]any{"tv": []any{"clockBehavior"}}) {
		t.Fatalf("marks after a whole-file save = %v", got)
	}
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/mobile", `{"profile":{"clockBehavior":"always"}}`, nil)
	admin(`{"userId":"3~31","profile":"global","unset":["clockBehavior"]}`)
	if got := tailored(); got != nil {
		t.Fatalf("Not set on all devices must clear every mark: %v", got)
	}
	// One key both set and unset is refused, whatever its casing.
	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"global","set":{"posterSize":"extraLarge"},"unset":["PosterSize"]}`, nil); code != 400 {
		t.Errorf("set and unset of one key = %d, want 400", code)
	}
}

func TestGuidePinSavesRespectTailoredSettings(t *testing.T) {
	s := newTestServer()
	if code, got := call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"clockBehavior":"never"}}`, nil); code != 200 {
		t.Fatalf("initialize = %d %v", code, got)
	}
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"global","set":{"clockBehavior":"inMenus"}}`, nil); code != 200 {
		t.Fatalf("tailor = %d %v", code, got)
	}
	path := "/Moonfin/Settings/Profile/global"
	if code, got := call(t, s, userKids, "POST", path, `{"profile":{},"liveTvSavedFilterChange":{"action":"add","filter":"group:News"}}`, nil); code != 200 {
		t.Fatalf("pin-only save = %d %v", code, got)
	}
	_, env := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil)
	if want := map[string]any{"global": []any{"clockBehavior"}}; !reflect.DeepEqual(env["tailoredSettings"], want) {
		t.Fatalf("marks after pin-only save = %v", env["tailoredSettings"])
	}
	if code, got := call(t, s, userKids, "POST", path, `{"profile":{"clockBehavior":"always"},"liveTvSavedFilterChange":{"action":"remove","filter":"group:News"}}`, nil); code != 200 {
		t.Fatalf("mixed save = %d %v", code, got)
	}
	_, env = call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil)
	global := env["global"].(map[string]any)
	if env["tailoredSettings"] != nil || global["clockBehavior"] != "always" || !reflect.DeepEqual(global["liveTvSavedFilters"], []any{}) {
		t.Fatalf("mixed save = %v", env)
	}
}

// A copied value is the other user's, so Apply Defaults no longer leaves it alone.
func TestCopySettingsEndsTailoring(t *testing.T) {
	s := newTestServer()
	call(t, s, adminMain, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"clockBehavior":"always"}}`, nil)
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"posterSize":"small"}}`, nil)
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"global","set":{"clockBehavior":"inMenus","posterSize":"large"}}`, nil); code != 200 {
		t.Fatalf("tailor = %d %v", code, got)
	}
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/CopySettings", `{"fromUserId":"2~20","toUserIds":["3~31"],"profiles":["global"],"keys":["clockBehavior"]}`, nil); code != 200 {
		t.Fatalf("copy = %d %v", code, got)
	}
	_, env := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil)
	if got := env["global"].(map[string]any)["clockBehavior"]; got != "always" {
		t.Fatalf("copied clockBehavior = %v", got)
	}
	if want := map[string]any{"global": []any{"posterSize"}}; !reflect.DeepEqual(env["tailoredSettings"], want) {
		t.Fatalf("marks after the copy = %v, want %v", env["tailoredSettings"], want)
	}
}

func TestTailoredReviewCases(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{"DefaultUserSettings": map[string]any{
		"posterSize": "large", "homeSections": []any{"resume"}, "homeRowOrder": []any{"resume"}}})
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"posterSize":"small"}}`, nil)
	admin := func(path, body string) map[string]any {
		code, got := call(t, s, adminMain, "POST", path, body, nil)
		if code != 200 {
			t.Fatalf("%s %s = %d %v", path, body, code, got)
		}
		return got
	}
	resolved := func(profile string) map[string]any {
		_, got := call(t, s, userKids, "GET", "/Moonfin/Settings/Resolved/"+profile, "", nil)
		return got
	}

	// All devices: protects a device profile that appears later.
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"global","set":{"posterSize":"extraLarge"}}`)
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/desktop", `{"profile":{"posterSize":"extraLarge"}}`, nil)
	admin("/Moonfin/Admin/ApplyDefaults", `{}`)
	if got := resolved("desktop")["posterSize"]; got != "extraLarge" {
		t.Errorf("a setting tailored for all devices must hold on a new device: %v", got)
	}

	// The home layout moves as a whole: a tailored homeSections keeps its order too.
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"tv","set":{"homeSections":["nextup"],"homeRowOrder":["resume"]}}`)
	admin("/Moonfin/Admin/ApplyDefaults", `{}`)
	if got := resolved("tv")["homeSections"]; !reflect.DeepEqual(got, []any{"nextup"}) {
		t.Errorf("Apply Defaults must keep a tailored home layout: %v", got)
	}

	// A deleted profile takes its marks with it.
	call(t, s, userKids, "DELETE", "/Moonfin/Settings/Profile/tv", "", nil)
	_, env := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil)
	if marks, _ := env["tailoredSettings"].(map[string]any); marks["tv"] != nil {
		t.Errorf("marks of a deleted profile must go: %v", marks)
	}

	// A full reset repairs settings that don't decode instead of failing on them.
	key := settingsKey(Identity{UserID: 3, ProfileID: "31"})
	if err := s.kv.Put(context.Background(), key, []byte("{not json")); err != nil {
		t.Fatal(err)
	}
	if got := admin("/Moonfin/Admin/ApplyDefaults", `{"overwrite":true}`); got["usersAffected"] == 0.0 {
		t.Errorf("a reset must rewrite unreadable settings: %v", got)
	}
	if got := resolved("tv")["posterSize"]; got != "large" {
		t.Errorf("after the reset: %v", got)
	}

	// Not set matches keys the way set does.
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"tv","set":{"posterSize":"small"}}`)
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"tv","unset":["PosterSize"]}`)
	if got := resolved("tv")["posterSize"]; got != "large" {
		t.Errorf("unset PosterSize must clear posterSize: %v", got)
	}
}

func TestResetKeepsTailoredByTheMergeRules(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{
		"DefaultUserSettings":   map[string]any{"posterSize": "large"},
		"DefaultDeviceSettings": map[string]any{"desktop": map[string]any{"posterSize": "medium", "homeSections": []any{"resume"}, "homeRowOrder": []any{"resume"}}},
	})
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/desktop", `{"profile":{"posterSize":"small"}}`, nil)
	admin := func(path, body string) {
		if code, got := call(t, s, adminMain, "POST", path, body, nil); code != 200 {
			t.Fatalf("%s %s = %d %v", path, body, code, got)
		}
	}
	resolved := func(profile string) map[string]any {
		_, got := call(t, s, userKids, "GET", "/Moonfin/Settings/Resolved/"+profile, "", nil)
		return got
	}
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"global","set":{"posterSize":"extraLarge"}}`)
	admin("/Moonfin/Admin/UserSettings", `{"userId":"3~31","profile":"desktop","set":{"homeSections":["nextup"]}}`)
	admin("/Moonfin/Admin/ApplyDefaults", `{"overwrite":true}`)
	got := resolved("desktop")
	if got["posterSize"] != "extraLarge" {
		t.Errorf("a reset must keep what's tailored for all devices over a device default: %v", got["posterSize"])
	}
	if !reflect.DeepEqual(got["homeSections"], []any{"nextup"}) || got["homeRowOrder"] != nil && !reflect.DeepEqual(got["homeRowOrder"], []any{"nextup"}) {
		t.Errorf("a reset must keep a tailored home layout whole: %v %v", got["homeSections"], got["homeRowOrder"])
	}
}

func TestApplyDefaultsPicksProfilesTargetsAndKeys(t *testing.T) {
	s := reminderServer(store.NewMemKV(), &reminderCatalog{})
	call(t, s, userMain, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"clockBehavior":"inMenus"}}`, nil)
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"theme":"dark"}}`, nil)
	call(t, s, other, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"theme":"dark"}}`, nil)
	saveConfig(t, s, map[string]any{
		"DefaultUserSettings":   map[string]any{"clockBehavior": "always", "use24HourClock": true},
		"DefaultDeviceSettings": map[string]any{"tv": map[string]any{"clockBehavior": "never", "keyboardStyle": "docked"}},
	})
	env := func(c caller) map[string]any {
		_, got := call(t, s, c, "GET", "/Moonfin/Settings", "", nil)
		return got
	}
	profile := func(env map[string]any, name string) map[string]any {
		p, _ := env[name].(map[string]any)
		return p
	}

	code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/ApplyDefaults", `{"profiles":["tv"],"userIds":["3~31"],"keys":["keyboardStyle"]}`, nil)
	if code != 200 || got["usersAffected"] != 1.0 {
		t.Fatalf("apply = %d %v", code, got)
	}
	if tv := profile(env(userKids), "tv"); !reflect.DeepEqual(tv, map[string]any{"keyboardStyle": "docked"}) {
		t.Fatalf("a device's own defaults must create its profile with only the picked keys: %v", tv)
	}
	if tv := profile(env(userMain), "tv"); tv["keyboardStyle"] != nil {
		t.Fatalf("a profile that wasn't picked must stay as it was: %v", tv)
	}

	tv, phone, unrelated := make(chan []byte, 2), make(chan []byte, 2), make(chan []byte, 2)
	s.notify.streams = map[int]map[chan []byte]struct{}{
		userMain.user: {tv: {}, phone: {}}, other.user: {unrelated: {}},
	}
	code, got = call(t, s, adminMain, "POST", "/Moonfin/Admin/ApplyDefaults", `{"profiles":["global"],"userIds":["3"]}`, nil)
	if code != 200 || got["usersAffected"] != 2.0 || got["liveRefreshDeliveries"] != 2.0 {
		t.Fatalf("apply to an account = %d %v", code, got)
	}
	if len(tv) != 1 || len(phone) != 1 || len(unrelated) != 0 ||
		string(<-tv) != `{"type":"settingsUpdated"}` || string(<-phone) != `{"type":"settingsUpdated"}` {
		t.Fatal("each connected device of the affected account should receive one settings update")
	}
	code, got = call(t, s, adminMain, "POST", "/Moonfin/Admin/ApplyDefaults", `{"profiles":["global"],"userIds":["3~32"]}`, nil)
	if code != 200 || got["usersAffected"] != 0.0 || got["liveRefreshDeliveries"] != 0.0 || len(tv) != 0 || len(phone) != 0 {
		t.Fatalf("applying defaults to a missing named profile refreshed another profile: %d %v", code, got)
	}
	main := env(userMain)
	if profile(main, "global")["clockBehavior"] != "always" || profile(env(userKids), "global")["clockBehavior"] != "always" {
		t.Fatalf("an account target must reach each of its profiles: %v", main)
	}
	if tv := profile(main, "tv"); tv["clockBehavior"] != "inMenus" || tv["use24HourClock"] != true {
		t.Fatalf("global defaults must skip what the tv defaults set in the tv profile: %v", tv)
	}
	if theme := profile(env(other), "global")["clockBehavior"]; theme != nil {
		t.Fatalf("an account that wasn't picked must stay as it was: %v", theme)
	}

	for _, body := range []string{`{"overwrite":true,"keys":["a"]}`, `{"profiles":["phone"]}`, `{"userIds":[]}`, `{"userIds":["x~1"]}`, `{"profiles":["mobile"]}`} {
		if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/ApplyDefaults", body, nil); code != 400 {
			t.Errorf("%s must be refused, got %d", body, code)
		}
	}
	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Admin/ApplyDefaults", `{}`, nil); code != 403 {
		t.Errorf("a user must not apply defaults, got %d", code)
	}
}

func TestApplyDefaultsRefreshesViewersWithoutStoredSettings(t *testing.T) {
	s := reminderServer(store.NewMemKV(), &reminderCatalog{})
	saveConfig(t, s, M{"DefaultUserSettings": M{"liveTvSavedFilters": []any{"group:Sports"}}})
	for _, overwrite := range []bool{false, true} {
		for _, targeted := range []bool{false, true} {
			tv, phone := make(chan []byte, 2), make(chan []byte, 2)
			s.notify.streams = map[int]map[chan []byte]struct{}{userMain.user: {tv: {}}, other.user: {phone: {}}}
			params, deliveries := M{"overwrite": overwrite}, 2
			if targeted {
				params["userIds"], deliveries = []string{"3"}, 1
			}
			got := postGuideSettings(t, s, adminMain, "/Moonfin/Admin/ApplyDefaults", params, 200)
			if got["usersAffected"] != 0.0 || got["liveRefreshDeliveries"] != float64(deliveries) || len(tv) != 1 || len(phone) != deliveries-1 {
				t.Fatalf("apply %v: response %v, TV %d, phone %d", params, got, len(tv), len(phone))
			}
		}
	}
}

func TestCopySettingsBetweenProfiles(t *testing.T) {
	s := newTestServer()
	call(t, s, adminMain, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"keyboardStyle":"glass","tmdbApiKey":"admin-key","hiddenNextUpSeries":"{\"admin-series\":\"1\"}"}}`, nil)
	call(t, s, adminMain, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"subtitleMode":"always"}}`, nil)
	call(t, s, other, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"use24HourClock":true,"tmdbApiKey":"own-key"}}`, nil)
	call(t, s, other, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"keyboardStyle":"classic"}}`, nil)
	for _, c := range []caller{userMain, userKids} {
		call(t, s, c, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"a":1}}`, nil)
	}

	if code, got := call(t, s, adminMain, "GET", "/Moonfin/Settings/2~20", "", nil); code != 200 || got["global"].(map[string]any)["keyboardStyle"] != "glass" {
		t.Fatalf("an admin must read one profile's settings: %d %v", code, got)
	}
	if code, _ := call(t, s, adminMain, "GET", "/Moonfin/Settings/3", "", nil); code != 400 {
		t.Errorf("an account with two profiles must ask for one of them, got %d", code)
	}
	if code, _ := call(t, s, userMain, "GET", "/Moonfin/Settings/2~20", "", nil); code != 403 {
		t.Errorf("a user must not read someone else's settings, got %d", code)
	}

	code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/CopySettings", `{"fromUserId":"2~20","toUserIds":["4"],"profiles":["global"],"keys":["keyboardStyle","tmdbApiKey","hiddenNextUpSeries"]}`, nil)
	if code != 200 || got["usersAffected"] != 1.0 {
		t.Fatalf("copy = %d %v", code, got)
	}
	_, env := call(t, s, other, "GET", "/Moonfin/Settings", "", nil)
	global := env["global"].(map[string]any)
	if global["keyboardStyle"] != "glass" || global["use24HourClock"] != true || global["tmdbApiKey"] != "own-key" || global["hiddenNextUpSeries"] != nil {
		t.Fatalf("copy must merge the picked preferences and leave personal data behind: %v", global)
	}

	if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/CopySettings", `{"fromUserId":"2~20","toUserIds":["4"],"profiles":["tv"],"replace":true}`, nil); code != 200 {
		t.Fatalf("replace = %d", code)
	}
	_, env = call(t, s, other, "GET", "/Moonfin/Settings", "", nil)
	if !reflect.DeepEqual(env["tv"], map[string]any{"subtitleMode": "always"}) {
		t.Fatalf("replace must make the profile an exact copy: %v", env["tv"])
	}

	for body, want := range map[string]int{
		`{"fromUserId":"3","toUserIds":["4"]}`:                             400,
		`{"fromUserId":"9","toUserIds":["4"]}`:                             404,
		`{"fromUserId":"2~20","toUserIds":[]}`:                             400,
		`{"fromUserId":"2~20","toUserIds":["4"],"keys":[],"replace":true}`: 400,
	} {
		if code, _ := call(t, s, adminMain, "POST", "/Moonfin/Admin/CopySettings", body, nil); code != want {
			t.Errorf("%s = %d, want %d", body, code, want)
		}
	}
}

func TestPinAwareDevicesSeeAdminCopiesAndResets(t *testing.T) {
	s := newTestServer()
	const path = "/Moonfin/Settings/Profile/global"
	query := M{"includeLiveTvSavedFilters": true}
	postGuideSettings(t, s, other, path, guideEdit("add", "group:Old"), 200)
	postGuideSettings(t, s, adminMain, path, guideEdit("add", "group:News"), 200)
	postGuideSettings(t, s, adminMain, "/Moonfin/Admin/CopySettings", M{
		"fromUserId": "2~20", "toUserIds": []string{"4"}, "profiles": []string{"global"}, "keys": []string{"liveTvSavedFilters"},
	}, 200)
	assertResolvedGuidePins(t, s, other, query, "group:News")
	call(t, s, other, "DELETE", "/Moonfin/Settings", "", nil)
	assertResolvedGuidePins(t, s, other, query)
}

func TestPingCarriesADevicesDefaults(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{
		"DefaultUserSettings":   map[string]any{"a": 1, "b": 1},
		"DefaultDeviceSettings": map[string]any{"tv": map[string]any{"a": 2}},
	})
	_, tv := call(t, s, userMain, "GET", "/Moonfin/Ping", "", map[string]any{"profile": "tv"})
	_, shared := call(t, s, userMain, "GET", "/Moonfin/Ping", "", nil)
	if !reflect.DeepEqual(tv["defaultSettings"], map[string]any{"a": 2.0, "b": 1.0}) || shared["defaultSettings"].(map[string]any)["a"] != 1.0 {
		t.Fatalf("ping must lay the device's defaults over the shared ones: tv %v shared %v", tv["defaultSettings"], shared["defaultSettings"])
	}
}

// The user changing a tailored setting in the app takes it back: the mark goes,
// and a change synced to Global reaches every device.
func TestAppChangeEndsTheTailoring(t *testing.T) {
	s := newTestServer()
	for _, p := range []string{"tv", "mobile"} {
		call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/"+p, `{"profile":{"focusColor":"eightBitGold"}}`, nil)
	}
	admin := func(body string) {
		if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/UserSettings", body, nil); code != 200 {
			t.Fatalf("%s = %d %v", body, code, got)
		}
	}
	tailored := func() any {
		_, env := call(t, s, userKids, "GET", "/Moonfin/Settings", "", nil)
		return env["tailoredSettings"]
	}
	focus := func(profile string) any {
		_, got := call(t, s, userKids, "GET", "/Moonfin/Settings/Resolved/"+profile, "", nil)
		return got["focusColor"]
	}

	admin(`{"userId":"3~31","profile":"global","set":{"focusColor":"charcoal"}}`)
	// Unchanged values in the app's push don't count.
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"focusColor":"charcoal"}}`, nil)
	if tailored() == nil {
		t.Fatal("a push with the tailored value unchanged must keep the mark")
	}
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"focusColor":"indigo"}}`, nil)
	if got := tailored(); got != nil {
		t.Errorf("marks after the user changed it on Global = %v", got)
	}
	for _, p := range []string{"global", "tv", "mobile"} {
		if got := focus(p); got != "indigo" {
			t.Errorf("%s focus = %v, want the user's indigo", p, got)
		}
	}

	admin(`{"userId":"3~31","profile":"tv","set":{"focusColor":"charcoal"}}`)
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"focusColor":"teal"}}`, nil)
	if got := tailored(); got != nil {
		t.Errorf("marks after the user changed it on TV = %v", got)
	}
	if got := focus("tv"); got != "teal" {
		t.Errorf("tv focus = %v, want teal", got)
	}

	marks := func() map[string]any {
		got, _ := tailored().(map[string]any)
		return got
	}
	// Tailored for all devices, changed on TV: TV and the all-devices mark are the user's again,
	// mobile keeps its own mark.
	admin(`{"userId":"3~31","profile":"global","set":{"focusColor":"charcoal"}}`)
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/tv", `{"profile":{"focusColor":"indigo"}}`, nil)
	if got := marks(); !reflect.DeepEqual(got, map[string]any{"mobile": []any{"focusColor"}}) {
		t.Errorf("marks after a TV change of an all-devices setting = %v", got)
	}

	// A value tailored for TV alone survives the user's Global change.
	admin(`{"userId":"3~31","profile":"global","set":{"focusColor":"charcoal"}}`)
	admin(`{"userId":"3~31","profile":"tv","set":{"focusColor":"teal"}}`)
	call(t, s, userKids, "POST", "/Moonfin/Settings/Profile/global", `{"profile":{"focusColor":"indigo"}}`, nil)
	if got := focus("tv"); got != "teal" {
		t.Errorf("tv focus after a Global change = %v, want the admin's TV-only teal", got)
	}
	if got := focus("mobile"); got != "indigo" {
		t.Errorf("mobile focus after a Global change = %v, want indigo", got)
	}
	if got := marks(); !reflect.DeepEqual(got, map[string]any{"tv": []any{"focusColor"}}) {
		t.Errorf("marks after a Global change = %v", got)
	}
}
