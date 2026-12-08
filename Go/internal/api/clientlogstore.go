package api

import (
	"bytes"
	"compress/gzip"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

// The newest reports are also kept, so an admin can read them on the Help
// tab without the host's log. They take a fixed set of slots, the oldest
// giving way to a new one, so nothing ever needs clearing out.
const (
	clientLogSlots    = 5
	keyClientLogIndex = "clientlogs"
	// clientLogWriteTimeout bounds the writes, which run on past a client
	// hanging up so they're never left half done.
	clientLogWriteTimeout = 30 * time.Second
)

func clientLogWriteContext(ctx context.Context) (context.Context, context.CancelFunc) {
	return context.WithTimeout(context.WithoutCancel(ctx), clientLogWriteTimeout)
}

func clientLogSlotKey(slot int) string { return "clientlog/" + strconv.Itoa(slot) }

// storedClientLog describes a kept report. The report itself is gzipped
// under its slot's key.
type storedClientLog struct {
	ID          string `json:"Id"`
	Slot        int    `json:"Slot"`
	FileName    string `json:"FileName"`
	UserID      int    `json:"UserId"`
	UserName    string `json:"UserName"`
	ProfileName string `json:"ProfileName,omitempty"`
	Client      string `json:"Client"`
	Device      string `json:"Device"`
	DeviceID    string `json:"DeviceId"`
	Version     string `json:"Version"`
	// UserAgent stands in on Silo, whose proxy passes it on but not the
	// MediaBrowser header the other fields come from.
	UserAgent  string    `json:"UserAgent,omitempty"`
	UploadedAt time.Time `json:"UploadedAt"`
	Bytes      int       `json:"Bytes"`
	KeptBytes  int       `json:"KeptBytes"`
	Truncated  bool      `json:"Truncated"`
}

func (s *Server) adminClientLogRoutes() {
	m := s.mux
	m.HandleFunc("GET /Moonfin/Admin/ClientLogs", s.admin(s.handleListClientLogs))
	m.HandleFunc("GET /Moonfin/Admin/ClientLogs/{id}", s.admin(s.handleGetClientLog))
	m.HandleFunc("DELETE /Moonfin/Admin/ClientLogs/{id}", s.admin(s.handleDeleteClientLog))
}

func (s *Server) loadClientLogIndex(ctx context.Context) ([]storedClientLog, error) {
	raw, found, err := s.kv.Get(ctx, keyClientLogIndex)
	if err != nil || !found || len(raw) == 0 {
		return nil, err
	}
	var logs []storedClientLog
	if err := json.Unmarshal(raw, &logs); err != nil {
		// Start over rather than lose every later report to it.
		slog.WarnContext(ctx, "kept client reports unreadable, starting over", "err", err)
		return nil, nil
	}
	return slices.DeleteFunc(logs, func(l storedClientLog) bool { return l.Slot < 0 || l.Slot >= clientLogSlots }), nil
}

func (s *Server) saveClientLogIndex(ctx context.Context, logs []storedClientLog) error {
	raw, err := json.Marshal(logs)
	if err != nil {
		return err
	}
	return s.kv.Put(ctx, keyClientLogIndex, raw)
}

// keepClientLog stores a report in a free slot, or the oldest report's.
func (s *Server) keepClientLog(ctx context.Context, entry storedClientLog, report []byte) error {
	packed, kept, err := packClientLog(report)
	if err != nil {
		return err
	}
	entry.ID = newMessageID()
	entry.Bytes = len(report)
	entry.KeptBytes = kept
	entry.Truncated = kept < len(report)
	// The header values come from the client; clip them so five entries
	// always fit the index's one stored value.
	for _, v := range []*string{&entry.Client, &entry.Device, &entry.DeviceID, &entry.Version, &entry.UserAgent} {
		*v = clipClientLogField(*v)
	}

	ctx, cancel := clientLogWriteContext(ctx)
	defer cancel()
	s.clientLogMu.Lock()
	defer s.clientLogMu.Unlock()
	logs, err := s.loadClientLogIndex(ctx)
	if err != nil {
		return err
	}
	used := map[int]bool{}
	for _, l := range logs {
		used[l.Slot] = true
	}
	entry.Slot = -1
	for slot := range clientLogSlots {
		if !used[slot] {
			entry.Slot = slot
			break
		}
	}
	if entry.Slot < 0 {
		oldest := slices.MinFunc(logs, func(a, b storedClientLog) int { return a.UploadedAt.Compare(b.UploadedAt) })
		entry.Slot = oldest.Slot
		logs = slices.DeleteFunc(logs, func(l storedClientLog) bool { return l.Slot == oldest.Slot })
		// Drop the oldest from the index before its slot is reused, so a
		// failure part way never lists it with the new report's text.
		if err := s.saveClientLogIndex(ctx, logs); err != nil {
			return err
		}
	}
	if err := s.kv.Put(ctx, clientLogSlotKey(entry.Slot), packed); err != nil {
		return err
	}
	return s.saveClientLogIndex(ctx, append(logs, entry))
}

// clipClientLogField cuts v to at most 512 bytes, at a character boundary.
func clipClientLogField(v string) string {
	if len(v) <= 512 {
		return v
	}
	return strings.ToValidUTF8(v[:512], "")
}

// packClientLog gzips the report, dropping its oldest lines until it fits
// one stored value. It returns how many bytes of the report were kept.
func packClientLog(report []byte) ([]byte, int, error) {
	kept := report
	for range 8 {
		packed, err := gzipBytes(kept)
		if err != nil {
			return nil, 0, err
		}
		if len(packed) <= store.MaxValueBytes {
			return packed, len(kept), nil
		}
		// Aim a little under the limit, from how well this report compresses.
		keep := int(float64(len(kept)) * float64(store.MaxValueBytes) / float64(len(packed)) * 0.9)
		tail := kept[len(kept)-keep:]
		if i := bytes.IndexByte(tail, '\n'); i >= 0 && i < len(tail)-1 {
			tail = tail[i+1:]
		}
		// With no line break to cut at, don't start inside a character.
		for len(tail) > 0 && !utf8.RuneStart(tail[0]) {
			tail = tail[1:]
		}
		kept = tail
	}
	return nil, 0, fmt.Errorf("report doesn't fit in %d bytes", store.MaxValueBytes)
}

func gzipBytes(b []byte) ([]byte, error) {
	var buf bytes.Buffer
	zw, _ := gzip.NewWriterLevel(&buf, gzip.BestCompression)
	if _, err := zw.Write(b); err != nil {
		return nil, err
	}
	if err := zw.Close(); err != nil {
		return nil, err
	}
	return buf.Bytes(), nil
}

func (s *Server) findClientLog(ctx context.Context, id string) (storedClientLog, []storedClientLog, bool, error) {
	logs, err := s.loadClientLogIndex(ctx)
	if err != nil {
		return storedClientLog{}, nil, false, err
	}
	for _, l := range logs {
		if l.ID == id {
			return l, logs, true, nil
		}
	}
	return storedClientLog{}, logs, false, nil
}

func (s *Server) handleListClientLogs(w http.ResponseWriter, r *http.Request) {
	s.clientLogMu.Lock()
	logs, err := s.loadClientLogIndex(r.Context())
	s.clientLogMu.Unlock()
	if err != nil {
		writeError(w, http.StatusInternalServerError, "Couldn't read the kept reports")
		return
	}
	if logs == nil {
		logs = []storedClientLog{}
	}
	slices.SortFunc(logs, func(a, b storedClientLog) int { return b.UploadedAt.Compare(a.UploadedAt) })
	writeJSON(w, http.StatusOK, M{"Reports": logs, "Slots": clientLogSlots})
}

func (s *Server) handleGetClientLog(w http.ResponseWriter, r *http.Request) {
	// Hold the lock only while reading, so a client that stops reading the
	// response can't hold up uploads and deletes.
	s.clientLogMu.Lock()
	entry, _, found, err := s.findClientLog(r.Context(), r.PathValue("id"))
	var raw []byte
	var ok bool
	if err == nil && found {
		raw, ok, err = s.kv.Get(r.Context(), clientLogSlotKey(entry.Slot))
	}
	s.clientLogMu.Unlock()
	if err != nil && !found {
		writeError(w, http.StatusInternalServerError, "Couldn't read the kept reports")
		return
	}
	if !found {
		writeError(w, http.StatusNotFound, "No such report")
		return
	}
	if err != nil || !ok || len(raw) == 0 {
		writeError(w, http.StatusInternalServerError, "Couldn't read the report")
		return
	}
	zr, err := gzip.NewReader(bytes.NewReader(raw))
	if err != nil {
		writeError(w, http.StatusInternalServerError, "Couldn't read the report")
		return
	}
	report, err := io.ReadAll(zr)
	if err != nil {
		writeError(w, http.StatusInternalServerError, "Couldn't read the report")
		return
	}
	w.Header().Set("Content-Type", "text/plain; charset=utf-8")
	w.Header().Set("X-Content-Type-Options", "nosniff")
	if r.URL.Query().Get("download") != "" {
		w.Header().Set("Content-Disposition", `attachment; filename="`+strings.ReplaceAll(entry.FileName, `"`, "")+`"`)
	}
	_, _ = w.Write(report)
}

func (s *Server) handleDeleteClientLog(w http.ResponseWriter, r *http.Request) {
	ctx, cancel := clientLogWriteContext(r.Context())
	defer cancel()
	s.clientLogMu.Lock()
	defer s.clientLogMu.Unlock()
	entry, logs, found, err := s.findClientLog(ctx, r.PathValue("id"))
	if err != nil {
		writeError(w, http.StatusInternalServerError, "Couldn't read the kept reports")
		return
	}
	if !found {
		writeError(w, http.StatusNotFound, "No such report")
		return
	}
	// Empty the slot first, so a report shown as deleted is gone. Its key
	// stays for the next report to reuse.
	if err := s.kv.Put(ctx, clientLogSlotKey(entry.Slot), nil); err != nil {
		writeError(w, http.StatusInternalServerError, "Couldn't remove the report")
		return
	}
	logs = slices.DeleteFunc(logs, func(l storedClientLog) bool { return l.ID == entry.ID })
	if err := s.saveClientLogIndex(ctx, logs); err != nil {
		writeError(w, http.StatusInternalServerError, "Couldn't remove the report")
		return
	}
	w.WriteHeader(http.StatusNoContent)
}
