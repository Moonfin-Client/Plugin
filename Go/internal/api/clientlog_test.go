package api

import (
	"bytes"
	"compress/gzip"
	"context"
	"fmt"
	"io"
	"log/slog"
	"math/rand/v2"
	"net/http/httptest"
	"regexp"
	"strings"
	"testing"
	"time"
	"unicode/utf8"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

func postReport(s *Server, c caller, auth, body string) *httptest.ResponseRecorder {
	r := httptest.NewRequest("POST", "/Moonfin/ClientLog/Document", strings.NewReader(body))
	for k, v := range c.headers() {
		r.Header.Set(k, v)
	}
	r.Header.Set("Content-Type", "text/plain; charset=utf-8")
	if auth != "" {
		r.Header.Set("Authorization", auth)
	}
	w := httptest.NewRecorder()
	s.ServeHTTP(w, r)
	return w
}

func TestClientLogGoesToTheLog(t *testing.T) {
	var logged bytes.Buffer
	prev := slog.Default()
	slog.SetDefault(slog.New(slog.NewTextHandler(&logged, nil)))
	t.Cleanup(func() { slog.SetDefault(prev) })

	s := newTestServer()
	if _, ping := call(t, s, userMain, "GET", "/Moonfin/Ping", "", nil); ping["clientLogSupported"] != true {
		t.Fatalf("uploads are on by default: %v", ping)
	}
	if w := postReport(s, anon, "", "report"); w.Code != 401 {
		t.Fatalf("anonymous = %d", w.Code)
	}
	auth := `MediaBrowser Client="Moonfin for Android TV", Device="Shield", DeviceId="dev-1", Version="1.2.3", Token="secret-token"`
	w := postReport(s, userMain, auth, "first line\nCRASH here")
	if w.Code != 200 || !regexp.MustCompile(`^\{"FileName":"upload_Moonfin-for-Android-TV_1\.2\.3_\d{8}T\d{9}\.txt"\}$`).MatchString(strings.TrimSpace(w.Body.String())) {
		t.Fatalf("upload = %d %s", w.Code, w.Body)
	}
	out := logged.String()
	for _, want := range []string{"client log uploaded", "user=pat", "profile=Main", `"Moonfin for Android TV"`, "device=Shield", "deviceId=dev-1", `CRASH here`, "truncated=false"} {
		if !strings.Contains(out, want) {
			t.Errorf("log lacks %q: %s", want, out)
		}
	}
	if strings.Contains(out, "secret-token") {
		t.Fatal("the caller's token must never reach the log")
	}

	if w := postReport(s, userMain, "", ""); w.Code != 400 {
		t.Fatalf("empty report = %d", w.Code)
	}
	if w := postReport(s, userMain, "", strings.Repeat("x", maxClientLogBytes+1)); w.Code != 413 {
		t.Fatalf("oversized report = %d", w.Code)
	}
}

func TestClientLogUploadsCanBeTurnedOff(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{"EnableClientLogUpload": false})
	if _, ping := call(t, s, userMain, "GET", "/Moonfin/Ping", "", nil); ping["clientLogSupported"] != false {
		t.Fatalf("ping = %v", ping)
	}
	if w := postReport(s, userMain, "", "report"); w.Code != 503 || !strings.Contains(w.Body.String(), `"Error":"Client log upload is disabled"`) {
		t.Fatalf("disabled upload = %d %s", w.Code, w.Body)
	}
}

func TestClientLogUploadsAreCappedPerAccount(t *testing.T) {
	s := newTestServer()
	for i := range maxClientLogsAnHour {
		if w := postReport(s, userMain, "", "report"); w.Code != 200 {
			t.Fatalf("upload %d = %d", i+1, w.Code)
		}
	}
	if w := postReport(s, userKids, "", "report"); w.Code != 429 {
		t.Fatalf("another profile of the same account = %d", w.Code)
	}
	if w := postReport(s, other, "", "report"); w.Code != 200 {
		t.Fatalf("another account = %d", w.Code)
	}
}

func TestLoggedReportKeepsTheNewestWholeLines(t *testing.T) {
	if got, cut := loggedReport("short"); got != "short" || cut {
		t.Fatalf("short report = %q %v", got, cut)
	}
	long := strings.Repeat("old line é\n", maxLoggedReport/5) + "newest"
	got, cut := loggedReport(long)
	if !cut || len(got) > maxLoggedReport || !strings.HasPrefix(got, "old line é\n") || !strings.HasSuffix(got, "newest") {
		t.Fatalf("long report kept %d bytes starting %q", len(got), got[:20])
	}
	if logNamePart("  ", "client") != "client" || logNamePart("Moonfin  for/Android TV", "x") != "Moonfin-forAndroid-TV" ||
		len(logNamePart(strings.Repeat("a", 50), "x")) != 32 {
		t.Fatal("file name parts must match the Emby plugin's")
	}
}

func keptReports(t *testing.T, s *Server) []any {
	t.Helper()
	status, body := call(t, s, adminMain, "GET", "/Moonfin/Admin/ClientLogs", "", nil)
	if status != 200 {
		t.Fatalf("list = %d", status)
	}
	reports, _ := body["Reports"].([]any)
	return reports
}

func TestClientLogsKeepTheNewestFive(t *testing.T) {
	s := newTestServer()
	for i := range 7 {
		if w := postReport(s, userMain, "", fmt.Sprintf("report %d", i)); w.Code != 200 {
			t.Fatalf("upload %d = %d", i, w.Code)
		}
		time.Sleep(2 * time.Millisecond)
	}
	reports := keptReports(t, s)
	if len(reports) != clientLogSlots {
		t.Fatalf("kept %d reports, want %d", len(reports), clientLogSlots)
	}
	newest := reports[0].(map[string]any)
	resp := serve(context.Background(), s, adminMain, "GET", "/Moonfin/Admin/ClientLogs/"+newest["Id"].(string), "", nil)
	if got := string(readAll(t, resp)); got != "report 6" {
		t.Fatalf("newest report = %q", got)
	}
	oldest := reports[len(reports)-1].(map[string]any)
	resp = serve(context.Background(), s, adminMain, "GET", "/Moonfin/Admin/ClientLogs/"+oldest["Id"].(string), "", map[string]any{"download": "1"})
	if got := string(readAll(t, resp)); got != "report 2" {
		t.Fatalf("oldest kept report = %q", got)
	}
	if cd := resp.Header.Get("Content-Disposition"); !strings.HasPrefix(cd, "attachment;") {
		t.Fatalf("download disposition = %q", cd)
	}
	if status, _ := call(t, s, userMain, "GET", "/Moonfin/Admin/ClientLogs", "", nil); status != 403 {
		t.Fatalf("non-admin list = %d", status)
	}
	if status, _ := call(t, s, userMain, "GET", "/Moonfin/Admin/ClientLogs/"+newest["Id"].(string), "", nil); status != 403 {
		t.Fatalf("non-admin read = %d", status)
	}

	if status, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/ClientLogs/"+newest["Id"].(string), "", nil); status != 204 {
		t.Fatalf("delete = %d", status)
	}
	if status, _ := call(t, s, adminMain, "GET", "/Moonfin/Admin/ClientLogs/"+newest["Id"].(string), "", nil); status != 404 {
		t.Fatalf("deleted report read = %d", status)
	}
	if n := len(keptReports(t, s)); n != clientLogSlots-1 {
		t.Fatalf("after delete kept %d", n)
	}
	// The freed slot takes the next report, and the rest stay.
	postReport(s, userMain, "", "report 7")
	if n := len(keptReports(t, s)); n != clientLogSlots {
		t.Fatalf("after refill kept %d", n)
	}
}

func TestClientLogTooBigToKeepLosesItsOldestLines(t *testing.T) {
	var b strings.Builder
	rnd := rand.New(rand.NewPCG(1, 2))
	for i := 0; b.Len() < maxClientLogBytes-200; i++ {
		fmt.Fprintf(&b, "%06d %016x%016x%016x\n", i, rnd.Uint64(), rnd.Uint64(), rnd.Uint64())
	}
	report := b.String()
	packed, kept, err := packClientLog([]byte(report))
	if err != nil {
		t.Fatal(err)
	}
	if len(packed) > store.MaxValueBytes || kept >= len(report) {
		t.Fatalf("packed %d bytes keeping %d of %d", len(packed), kept, len(report))
	}
	zr, _ := gzip.NewReader(bytes.NewReader(packed))
	got, _ := io.ReadAll(zr)
	if len(got) != kept || !strings.HasSuffix(report, string(got)) || report[len(report)-kept-1] != '\n' {
		t.Fatalf("kept text isn't the report's newest whole lines")
	}

	s := newTestServer()
	if w := postReport(s, userMain, "", report); w.Code != 200 {
		t.Fatalf("upload = %d", w.Code)
	}
	entry := keptReports(t, s)[0].(map[string]any)
	if entry["Truncated"] != true || entry["Bytes"] != float64(len(report)) {
		t.Fatalf("entry = %v", entry)
	}
	resp := serve(context.Background(), s, adminMain, "GET", "/Moonfin/Admin/ClientLogs/"+entry["Id"].(string), "", nil)
	if got := string(readAll(t, resp)); got != report[len(report)-kept:] {
		t.Fatalf("stored report isn't the newest whole lines (%d bytes)", len(got))
	}
}

func TestClientLogClipsLongHeaders(t *testing.T) {
	s := newTestServer()
	entry := storedClientLog{UserAgent: strings.Repeat("é", 400), Client: strings.Repeat("x", 2000)}
	if err := s.keepClientLog(context.Background(), entry, []byte("report")); err != nil {
		t.Fatal(err)
	}
	got := keptReports(t, s)[0].(map[string]any)
	ua, client := got["UserAgent"].(string), got["Client"].(string)
	if len(ua) > 512 || !utf8.ValidString(ua) || len(client) != 512 {
		t.Fatalf("kept UserAgent %d bytes, Client %d bytes", len(ua), len(client))
	}
}

func TestClientLogsStartOverFromAnUnreadableIndex(t *testing.T) {
	kv := store.NewMemKV()
	s := NewServer("1.2.3", testHost(kv))
	_, body := call(t, s, adminMain, "GET", "/Moonfin/Admin/ClientLogs", "", nil)
	if reports, ok := body["Reports"].([]any); !ok || len(reports) != 0 {
		t.Fatalf("empty list = %v", body["Reports"])
	}
	_ = kv.Put(context.Background(), keyClientLogIndex, []byte("{not json"))
	if w := postReport(s, userMain, "", "after"); w.Code != 200 {
		t.Fatalf("upload = %d", w.Code)
	}
	if n := len(keptReports(t, s)); n != 1 {
		t.Fatalf("kept %d after a bad index", n)
	}
}

// failingKV refuses writes to one key while fail is set.
type failingKV struct {
	store.KV
	key  string
	fail bool
}

func (f *failingKV) Put(ctx context.Context, key string, value []byte) error {
	if f.fail && key == f.key {
		return fmt.Errorf("refused %s", key)
	}
	return f.KV.Put(ctx, key, value)
}

func TestClientLogsNeverListAReportWithAnothersText(t *testing.T) {
	kv := &failingKV{KV: store.NewMemKV(), key: clientLogSlotKey(0)}
	s := NewServer("1.2.3", testHost(kv))
	for i := range clientLogSlots {
		postReport(s, userMain, "", fmt.Sprintf("report %d", i))
		time.Sleep(2 * time.Millisecond)
	}
	// The next report goes in the oldest's slot, and that write fails.
	kv.fail = true
	if w := postReport(s, userMain, "", "report new"); w.Code != 200 {
		t.Fatalf("upload = %d", w.Code)
	}
	reports := keptReports(t, s)
	for _, r := range reports {
		entry := r.(map[string]any)
		resp := serve(context.Background(), s, adminMain, "GET", "/Moonfin/Admin/ClientLogs/"+entry["Id"].(string), "", nil)
		if got := string(readAll(t, resp)); got == "report new" || got == "report 0" {
			t.Fatalf("listed report reads %q", got)
		}
	}
	if len(reports) != clientLogSlots-1 {
		t.Fatalf("kept %d", len(reports))
	}
	// A delete whose slot can't be emptied fails and stays listed.
	first := reports[0].(map[string]any)
	kv.key = clientLogSlotKey(int(first["Slot"].(float64)))
	if status, _ := call(t, s, adminMain, "DELETE", "/Moonfin/Admin/ClientLogs/"+first["Id"].(string), "", nil); status != 500 {
		t.Fatalf("failed delete = %d", status)
	}
	if n := len(keptReports(t, s)); n != clientLogSlots-1 {
		t.Fatalf("after failed delete kept %d", n)
	}
}
