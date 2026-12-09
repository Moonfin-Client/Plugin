package api

import (
	"net/http"
	"testing"
	"time"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

func TestKidsAskFirstAnswerStandsAndCooldown(t *testing.T) {
	var store kidsAskStore
	now := time.Date(2026, 12, 9, 18, 0, 0, 0, time.UTC)
	grownUps := []kidsGrownUp{{UserID: 1, Title: "Mom"}, {UserID: 2, Title: "Tio"}}
	ask, fresh := store.open(9, "Mia", grownUps, now)
	if !fresh {
		t.Fatal("first ask should be fresh")
	}
	if again, fresh := store.open(9, "Mia", grownUps, now.Add(20*time.Second)); fresh || again.ID != ask.ID {
		t.Fatal("asking again inside the cooldown should reuse the ask")
	}
	yes, no := true, false
	if _, ok := store.get(ask.ID, 9, now, &yes); ok {
		t.Fatal("the child can't answer their own ask")
	}
	if _, ok := store.get(ask.ID, 5, now, nil); ok {
		t.Fatal("a stranger can't see the ask")
	}
	if a, _ := store.get(kidsAskPushPrefix+ask.ID, 2, now, &no); a.Status != "denied" || a.AnsweredBy != "Tio" {
		t.Fatalf("got %+v", a)
	}
	if a, _ := store.get(ask.ID, 1, now, &yes); a.Status != "denied" {
		t.Fatal("the first answer should stand")
	}
	if a, ok := store.get(ask.ID, 9, now, nil); !ok || a.Status != "denied" {
		t.Fatal("the child should read the answer")
	}
	if _, ok := store.get(ask.ID, 9, now.Add(20*time.Minute), nil); ok {
		t.Fatal("asks should expire")
	}
}

// The admin picks the grown-ups, the child asks, the grown-up's phone gets
// it with Approve and Deny, and only the grown-up's answer counts. A host
// with no notification center has no routes.
func TestKidsAskThroughTheRoutes(t *testing.T) {
	relay := newFakeRelay(t)
	host := testHost(store.NewMemKV())
	host.Notify = true
	s := NewServer("1.2.3", host)
	saveConfig(t, s, map[string]any{"PushRelayUrl": relay.URL, "PushRelayAppKey": "relay-key"})
	call(t, s, adminMain, "POST", "/Moonfin/Notifications/Register", `{"token":"dad-phone","deviceId":"d2","platform":"ios"}`, nil)

	if code, _ := call(t, s, userMain, "POST", "/Moonfin/Notifications/KidsAsk", `{"profile":"mobile"}`, nil); code != http.StatusNotFound {
		t.Fatalf("no grown-ups set, ask = %d", code)
	}
	call(t, s, userMain, "POST", "/Moonfin/Settings/Profile/mobile", `{"profile":{"kidsModeEnabled":true}}`, nil)
	set := `{"userId":"3","profile":"global","set":{"kidsModeGrownUps":[{"userId":"2","title":"Dad"},{"userId":"3","title":"Me"},{"userId":"","title":"Nobody"}]}}`
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Admin/UserSettings", set, nil); code >= 300 {
		t.Fatalf("set grown-ups = %d %v", code, got)
	}

	code, ask := call(t, s, userMain, "POST", "/Moonfin/Notifications/KidsAsk", `{"profile":"mobile"}`, nil)
	if code != http.StatusOK || ask["status"] != "pending" {
		t.Fatalf("ask = %d %v", code, ask)
	}
	id := ask["id"].(string)
	sends := relay.sent()
	if len(sends) != 1 || sends[0]["route"] != "/kids-ask/"+id || sends[0]["apnsCategory"] != "seerr_request" ||
		sends[0]["data"].(map[string]any)["requestId"] != kidsAskPushPrefix+id {
		t.Fatalf("push = %v", sends)
	}

	if code, _ := call(t, s, other, "POST", "/Moonfin/Notifications/KidsAsk/"+id, `{"approve":true}`, nil); code != http.StatusNotFound {
		t.Fatalf("a stranger answered: %d", code)
	}
	if code, got := call(t, s, adminMain, "POST", "/Moonfin/Notifications/KidsAsk/"+id, `{"approve":true}`, nil); code != http.StatusOK || got["status"] != "approved" || got["answeredBy"] != "Dad" {
		t.Fatalf("answer = %d %v", code, got)
	}
	if _, got := call(t, s, userMain, "GET", "/Moonfin/Notifications/KidsAsk/"+id, "", nil); got["status"] != "approved" {
		t.Fatalf("the child reads %v", got)
	}

	if code, _ := call(t, newTestServer(), userMain, "POST", "/Moonfin/Notifications/KidsAsk", `{"profile":"mobile"}`, nil); code != http.StatusNotFound {
		t.Fatalf("Silo ask = %d", code)
	}
}
