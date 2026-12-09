package api

import (
	"context"
	"regexp"
	"slices"
	"testing"
	"time"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

func TestTemplatesLeaveOutOptionalTextAndKeepUnknownPlaceholders(t *testing.T) {
	movie := notifyTemplates[slices.IndexFunc(notifyTemplates, func(t notifyTemplate) bool { return t.Key == "newMovie" })]
	for _, c := range []struct {
		text   string
		values map[string]string
		want   string
	}{
		{movie.Body, map[string]string{"title": "Dune"}, "Dune was added"},
		{movie.Body, map[string]string{"title": "Dune", "year": "2021"}, "Dune (2021) was added"},
		{"{title} {typo}", map[string]string{"title": "Dune"}, "Dune {typo}"},
		{"  {title}   is   here ", map[string]string{"title": "Dune"}, "Dune is here"},
		{"   ", map[string]string{"title": "Dune"}, ""},
	} {
		if got := fillTemplate(c.text, movie, c.values); got != c.want {
			t.Errorf("fill(%q) = %q, want %q", c.text, got, c.want)
		}
	}
	cfg := Config{NotificationTemplates: map[string]templateOverride{"newMovie": {Title: "Fresh: {title}", Body: "[[{year}]]"}}}
	_, title, body := composeNotification(cfg, "newMovie", map[string]string{"title": "Dune"})
	if title != "Fresh: Dune" || body != "Dune was added" {
		t.Fatalf("override = %q %q, want the admin's title and the built-in body for a blank render", title, body)
	}
}

// Only the fields a save carries change, so the rest keep following the
// admin's defaults.
func TestPrefsKeepTheAdminDefaultUntilTheUserChooses(t *testing.T) {
	s := reminderServer(store.NewMemKV(), &reminderCatalog{})
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Notifications/Prefs", "", nil); got["notifyOnNewMedia"] != false || got["newMediaScope"] != "all" || got["quietHoursStart"] != "22:00" {
		t.Fatalf("built-in = %v", got)
	}
	saveConfig(t, s, map[string]any{"DefaultNotifyOnNewMedia": true, "DefaultNewMediaScope": "watching"})
	call(t, s, userMain, "POST", "/Moonfin/Notifications/Prefs", `{"quietHoursEnabled":true,"utcOffsetMinutes":-300}`, nil)
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Notifications/Prefs", "", nil); got["notifyOnNewMedia"] != true || got["newMediaScope"] != "watching" || got["quietHoursEnabled"] != true {
		t.Fatalf("admin default = %v", got)
	}
	call(t, s, userMain, "POST", "/Moonfin/Notifications/Prefs", `{"notifyOnNewMedia":false,"newMediaLibraryIds":["2","2","7"]}`, nil)
	_, got := call(t, s, userMain, "GET", "/Moonfin/Notifications/Prefs", "", nil)
	if got["notifyOnNewMedia"] != false || len(got["newMediaLibraryIds"].([]any)) != 2 {
		t.Fatalf("own choice = %v", got)
	}
	for _, bad := range []string{`{"newMediaScope":"some"}`, `{"quietHoursStart":"25:00"}`, `{"notifyOnIssues":"yes"}`, `{"utcOffsetMinutes":900}`, `{"newMediaLibraryIds":[""]}`} {
		if code, _ := call(t, s, userMain, "POST", "/Moonfin/Notifications/Prefs", bad, nil); code != 400 {
			t.Errorf("%s = %d, want 400", bad, code)
		}
	}
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Notifications/Prefs", "", nil); got["notifyOnNewMedia"] != false {
		t.Fatalf("a refused save changed something: %v", got)
	}
}

func TestQuietHoursRunPastMidnightOnTheUsersClock(t *testing.T) {
	e := effectivePrefs{QuietHours: true, QuietStart: "22:00", QuietEnd: "07:00", UTCOffsetMinutes: -300}
	at := func(hhmm string) time.Time {
		t, _ := time.Parse("15:04", hhmm)
		return time.Date(2026, 12, 9, t.Hour(), t.Minute(), 0, 0, time.UTC)
	}
	for utc, want := range map[string]bool{"03:00": true, "11:59": true, "12:00": false, "02:59": false} {
		if got := e.quietAt(at(utc)); got != want {
			t.Errorf("%s UTC = %v, want %v", utc, got, want)
		}
	}
	if (effectivePrefs{QuietHours: true, QuietStart: "08:00", QuietEnd: "08:00"}).quietAt(at("08:00")) {
		t.Error("a window that starts and ends together should be off")
	}
}

func TestRepeatsAreDroppedButASecondBatchIsNot(t *testing.T) {
	var d notifyDedupe
	now := time.Now()
	if !d.shouldSend(3, catNewMedia, "", "/item/9", now) || d.shouldSend(3, catNewMedia, "", "/item/9", now.Add(30*time.Second)) {
		t.Fatal("the same notification within a minute should go once")
	}
	if !d.shouldSend(3, catNewMedia, "", "/item/9", now.Add(61*time.Second)) {
		t.Fatal("a second batch after a minute should go")
	}
	if d.shouldSend(3, catCalendar, "key", "/item/9", now.Add(2*time.Minute)) {
		t.Fatal("another source about the same item within 15 minutes should be dropped")
	}
	if !d.shouldSend(4, catCalendar, "key", "/item/9", now.Add(2*time.Minute)) {
		t.Fatal("another account should still hear it")
	}
}

// A push held for quiet hours lands in the history at once and goes to the
// phone as one summary when the hours end.
func TestQuietHoursHoldThePushAndSendASummary(t *testing.T) {
	ctx := context.Background()
	relay := newFakeRelay(t)
	s := reminderServer(store.NewMemKV(), &reminderCatalog{})
	saveConfig(t, s, map[string]any{"PushRelayUrl": relay.URL, "PushRelayAppKey": "relay-key"})
	call(t, s, userMain, "POST", "/Moonfin/Notifications/Register", `{"token":"phone","deviceId":"d1"}`, nil)
	call(t, s, userMain, "POST", "/Moonfin/Notifications/Prefs", `{"quietHoursEnabled":true,"quietHoursStart":"00:00","quietHoursEnd":"23:59"}`, nil)
	s.sendNotification(ctx, 3, userNotification{Category: catNewMedia, Title: "New in library", Body: "Dune was added", Route: "/item/1"})
	s.sendNotification(ctx, 3, userNotification{Category: catNewMedia, Title: "New in library", Body: "Arrival was added", Route: "/item/2"})
	if len(relay.sends) != 0 {
		t.Fatalf("pushed during quiet hours: %v", relay.sends)
	}
	_, history := call(t, s, userMain, "GET", "/Moonfin/Notifications/History", "", nil)
	if items := history["items"].([]any); len(items) != 2 || items[0].(map[string]any)["body"] != "Arrival was added" || history["unreadCount"] != 2.0 {
		t.Fatalf("history = %v", history)
	}
	s.releaseHeld(ctx, time.Now())
	if len(relay.sends) != 0 {
		t.Fatal("released while still quiet")
	}
	call(t, s, userMain, "POST", "/Moonfin/Notifications/Prefs", `{"quietHoursEnabled":false}`, nil)
	s.releaseHeld(ctx, time.Now())
	if len(relay.sends) != 1 || relay.sends[0]["body"] != "2 notifications came in during quiet hours" || relay.sends[0]["route"] != "/notifications" {
		t.Fatalf("summary = %v", relay.sends)
	}
	call(t, s, userMain, "POST", "/Moonfin/Notifications/History/Read", "", nil)
	if _, history := call(t, s, userMain, "GET", "/Moonfin/Notifications/History", "", map[string]any{"limit": "1"}); history["unreadCount"] != 0.0 || len(history["items"].([]any)) != 1 {
		t.Fatalf("after read = %v", history)
	}
	call(t, s, userMain, "DELETE", "/Moonfin/Notifications/History", "", nil)
	if _, history := call(t, s, userMain, "GET", "/Moonfin/Notifications/History", "", nil); len(history["items"].([]any)) != 0 {
		t.Fatalf("after clear = %v", history)
	}
}

// watchingCatalog says which accounts watch which shows.
type watchingCatalog struct {
	reminderCatalog
	watches map[int]bool
}

func (c *watchingCatalog) Watching(_ context.Context, userID int, _ string) (bool, error) {
	return c.watches[userID], nil
}

func newMediaAt(t *testing.T, at time.Time) *time.Time {
	t.Helper()
	now := at
	newMediaNow = func() time.Time { return now }
	t.Cleanup(func() { newMediaNow = time.Now })
	return &now
}

// A show's new episodes go out as one notification once nothing more has
// arrived for a minute, and only to accounts that can see them, picked the
// library, and (when they asked) watch the show.
func TestNewMediaGroupsEpisodesAndChecksEachAccount(t *testing.T) {
	ctx := context.Background()
	relay := newFakeRelay(t)
	catalog := &watchingCatalog{reminderCatalog: reminderCatalog{visible: map[int]bool{3: true, 5: true}}, watches: map[int]bool{3: true}}
	s := NewServer("1.2.3", func() Host { h := testHost(store.NewMemKV()); h.Catalog, h.Notify = catalog, true; return h }())
	saveConfig(t, s, map[string]any{"PushRelayUrl": relay.URL, "PushRelayAppKey": "relay-key"})
	pat := userMain
	sam := caller{user: 5, profileID: "50", profile: "Main"}
	call(t, s, pat, "POST", "/Moonfin/Notifications/Register", `{"token":"phone","deviceId":"d1"}`, nil)
	call(t, s, pat, "POST", "/Moonfin/Notifications/Prefs", `{"notifyOnNewMedia":true,"newMediaScope":"watching"}`, nil)
	call(t, s, other, "POST", "/Moonfin/Notifications/Prefs", `{"notifyOnNewMedia":true}`, nil)
	call(t, s, sam, "POST", "/Moonfin/Notifications/Prefs", `{"notifyOnNewMedia":true,"newMediaScope":"watching","newMediaLibraryIds":["1"]}`, nil)

	now := newMediaAt(t, time.Date(2026, 12, 9, 12, 0, 0, 0, time.UTC))
	w := newNewMediaWatch(*now)
	catalog.arrivals = []Arrival{
		{ItemID: "m1", Title: "Dune (2021)", Year: 2021, LibraryID: "1"},
		{ItemID: "e1", IsEpisode: true, SeriesID: "s1", SeriesTitle: "Severance", LibraryID: "2"},
		{ItemID: "e2", IsEpisode: true, SeriesID: "s1", SeriesTitle: "Severance", LibraryID: "2"},
	}
	s.pollNewMedia(ctx, catalog, w)
	*now = now.Add(30 * time.Second)
	catalog.arrivals = append(catalog.arrivals, Arrival{ItemID: "e3", IsEpisode: true, SeriesID: "s1", SeriesTitle: "Severance", LibraryID: "2"})
	s.pollNewMedia(ctx, catalog, w)
	if len(relay.sends) != 0 {
		t.Fatal("sent before the group went quiet")
	}
	*now = now.Add(61 * time.Second)
	s.pollNewMedia(ctx, catalog, w)

	_, patHistory := call(t, s, pat, "GET", "/Moonfin/Notifications/History", "", nil)
	bodies := map[string]string{}
	for _, raw := range patHistory["items"].([]any) {
		item := raw.(map[string]any)
		bodies[item["route"].(string)] = item["body"].(string)
	}
	if bodies["/item/m1"] != "Dune (2021) was added" || bodies["/item/s1"] != "Severance: 3 new episodes" || len(bodies) != 2 {
		t.Fatalf("pat heard %v", bodies)
	}
	if _, h := call(t, s, other, "GET", "/Moonfin/Notifications/History", "", nil); len(h["items"].([]any)) != 0 {
		t.Fatalf("an account that can't see the items heard %v", h["items"])
	}
	if _, h := call(t, s, sam, "GET", "/Moonfin/Notifications/History", "", nil); len(h["items"].([]any)) != 1 {
		t.Fatalf("sam picked library 1 and doesn't watch the show, so only the movie: %v", h["items"])
	}
	if len(relay.sends) != 2 {
		t.Fatalf("pushes = %v", relay.sends)
	}
	push := relay.sends[0]
	if push["channelId"] != "moonfin_new_media" || push["threadId"] != catNewMedia || !regexp.MustCompile(`^[0-9a-f]{32}$`).MatchString(push["collapseKey"].(string)) {
		t.Fatalf("push filing = %v", push)
	}

	*now = now.Add(time.Minute)
	s.pollNewMedia(ctx, catalog, w)
	if len(relay.sends) != 2 {
		t.Fatal("an item already announced went out again")
	}
}

func TestManyGroupsBecomeOneSummary(t *testing.T) {
	ctx := context.Background()
	catalog := &reminderCatalog{visible: map[int]bool{3: true}}
	s := reminderServer(store.NewMemKV(), catalog)
	call(t, s, userMain, "POST", "/Moonfin/Notifications/Prefs", `{"notifyOnNewMedia":true}`, nil)
	now := newMediaAt(t, time.Date(2026, 12, 9, 12, 0, 0, 0, time.UTC))
	w := newNewMediaWatch(*now)
	for _, id := range []string{"a", "b", "c", "d", "e", "f"} {
		catalog.arrivals = append(catalog.arrivals, Arrival{ItemID: id, Title: id})
	}
	catalog.arrivals = append(catalog.arrivals, Arrival{ItemID: "e1", IsEpisode: true, SeriesID: "s", SeriesTitle: "S"}, Arrival{ItemID: "e2", IsEpisode: true, SeriesID: "s", SeriesTitle: "S"})
	s.pollNewMedia(ctx, catalog, w)
	*now = now.Add(2 * time.Minute)
	s.pollNewMedia(ctx, catalog, w)
	_, h := call(t, s, userMain, "GET", "/Moonfin/Notifications/History", "", nil)
	if items := h["items"].([]any); len(items) != 1 || items[0].(map[string]any)["body"] != "8 new items were added to the library" {
		t.Fatalf("history = %v", h["items"])
	}

	for _, id := range []string{"g", "h", "i", "j", "k", "l"} {
		catalog.arrivals = append(catalog.arrivals, Arrival{ItemID: id, Title: id})
	}
	s.pollNewMedia(ctx, catalog, w)
	*now = now.Add(2 * time.Minute)
	s.pollNewMedia(ctx, catalog, w)
	_, h = call(t, s, userMain, "GET", "/Moonfin/Notifications/History", "", nil)
	if items := h["items"].([]any); len(items) != 2 || items[0].(map[string]any)["body"] != "6 new items were added to the library" {
		t.Fatalf("a second summary right after the first = %v", h["items"])
	}
}
