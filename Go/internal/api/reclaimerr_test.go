package api

import (
	"bytes"
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

type reclaimerrFakeCatalog struct {
	fakeCatalog
	byTmdb map[string]string
	items  map[string]json.RawMessage
}

func (c reclaimerrFakeCatalog) ReclaimerrMatch(_ context.Context, _ Identity, queries []ReclaimerrLookup) ([]string, error) {
	out := make([]string, len(queries))
	for i, q := range queries {
		if key := c.byTmdb[q.TmdbID]; key != "" {
			out[i] = key
		}
	}
	return out, nil
}

func (c reclaimerrFakeCatalog) SmartItems(_ context.Context, _ Identity, keys []string) (map[string]json.RawMessage, error) {
	out := map[string]json.RawMessage{}
	for _, k := range keys {
		if raw, ok := c.items[k]; ok {
			out[k] = raw
		}
	}
	return out, nil
}

func TestReclaimerrLeavingSoonAndTestEndpoint(t *testing.T) {
	now := time.Now().UTC()
	deleteSoon := now.Add(48 * time.Hour).Format(time.RFC3339)

	reclaimerr := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		if r.URL.Path == "/api/version" {
			_, _ = w.Write([]byte(`{"version":"0.6.19"}`))
			return
		}
		if r.Header.Get("Authorization") != "Bearer secret-tok" {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		switch r.URL.Path {
		case "/api/v1/leaving-soon":
			_, _ = w.Write([]byte(`{"items":[{"title":"Dune","media_type":"movie","delete_at":"` + deleteSoon + `","rule_name":"Unwatched 90d","scope":{"tmdb_id":438631}}],"total":1,"page":1,"pages":1}`))
		case "/api/v1/candidates":
			_, _ = w.Write([]byte(`{"items":[{"title":"Arrival","media_type":"movie","tmdb_id":329865,"rule_name":"Low bitrate"}]}`))
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
	t.Cleanup(reclaimerr.Close)

	cat := reclaimerrFakeCatalog{
		byTmdb: map[string]string{"438631": "101", "329865": "202"},
		items: map[string]json.RawMessage{
			"101": json.RawMessage(`{"ratingKey":"101","title":"Dune","type":"movie"}`),
			"202": json.RawMessage(`{"ratingKey":"202","title":"Arrival","type":"movie"}`),
		},
	}

	kv := store.NewMemKV()
	srv := NewServer("3.1.1", Host{
		Name:    "Plex",
		KV:      kv,
		Catalog: cat,
		Identify: func(*http.Request) (Identity, error) {
			return Identity{UserID: 1, Admin: true, UserName: "admin"}, nil
		},
	})

	cfgBody, _ := json.Marshal(M{
		"ReclaimerrEnabled":           true,
		"ReclaimerrUrl":               reclaimerr.URL,
		"ReclaimerrApiToken":          "secret-tok",
		"ReclaimerrIncludeCandidates": true,
		"ReclaimerrCacheMinutes":      5,
	})
	saveReq := httptest.NewRequest(http.MethodPost, "/Moonfin/Admin/Configuration", bytes.NewReader(cfgBody))
	saveRec := httptest.NewRecorder()
	srv.ServeHTTP(saveRec, saveReq)
	if saveRec.Code != http.StatusNoContent {
		t.Fatalf("save config: got %d", saveRec.Code)
	}

	// Token must be masked on GET configuration.
	getCfgRec := httptest.NewRecorder()
	srv.ServeHTTP(getCfgRec, httptest.NewRequest(http.MethodGet, "/Moonfin/Admin/Configuration", nil))
	var cfgOut M
	if err := json.Unmarshal(getCfgRec.Body.Bytes(), &cfgOut); err != nil {
		t.Fatal(err)
	}
	if cfgOut["ReclaimerrApiToken"] != secretMask {
		t.Fatalf("expected masked ReclaimerrApiToken, got %v", cfgOut["ReclaimerrApiToken"])
	}

	// Ping should advertise reclaimerrAvailable: true.
	pingRec := httptest.NewRecorder()
	srv.ServeHTTP(pingRec, httptest.NewRequest(http.MethodGet, "/Moonfin/Ping", nil))
	var ping M
	if err := json.Unmarshal(pingRec.Body.Bytes(), &ping); err != nil {
		t.Fatal(err)
	}
	if ping["reclaimerrAvailable"] != true {
		t.Fatalf("expected reclaimerrAvailable=true, got %v", ping["reclaimerrAvailable"])
	}

	// LeavingSoon should return scheduled Dune first, then candidate Arrival.
	rowRec := httptest.NewRecorder()
	srv.ServeHTTP(rowRec, httptest.NewRequest(http.MethodGet, "/Moonfin/Reclaimerr/LeavingSoon", nil))
	if rowRec.Code != http.StatusOK {
		t.Fatalf("leaving soon: got %d", rowRec.Code)
	}
	var row struct {
		Items []M `json:"items"`
	}
	if err := json.Unmarshal(rowRec.Body.Bytes(), &row); err != nil {
		t.Fatal(err)
	}
	if len(row.Items) != 2 {
		t.Fatalf("expected 2 items, got %d", len(row.Items))
	}
	if row.Items[0]["title"] != "Dune" || row.Items[0]["ReclaimerrStatus"] != "scheduled" {
		t.Fatalf("unexpected first item: %+v", row.Items[0])
	}
	if row.Items[1]["title"] != "Arrival" || row.Items[1]["ReclaimerrStatus"] != "candidate" {
		t.Fatalf("unexpected second item: %+v", row.Items[1])
	}

	// Test endpoint with masked token should reuse saved token and succeed.
	testReq := httptest.NewRequest(http.MethodPost, "/Moonfin/Reclaimerr/Test", bytes.NewReader([]byte(`{"url":"`+reclaimerr.URL+`","apiToken":"********"}`)))
	testRec := httptest.NewRecorder()
	srv.ServeHTTP(testRec, testReq)
	var testOut M
	if err := json.Unmarshal(testRec.Body.Bytes(), &testOut); err != nil {
		t.Fatal(err)
	}
	if testOut["ok"] != true || testOut["version"] != "0.6.19" {
		t.Fatalf("unexpected test result: %+v", testOut)
	}
}
