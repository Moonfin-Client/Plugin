package api

import (
	"bytes"
	"cmp"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

// The settings stream and phone pushes, on hosts that set Host.Notify. Pushes
// go through the hosted relay, which holds the Firebase account, the same way
// the Jellyfin plugin sends them by default.

const keyPushDevices = "push-devices"

// builtInRelayKey is the relay key a build is stamped with through
// -ldflags "-X github.com/Moonfin-Client/Plugin/Go/internal/api.builtInRelayKey=...".
// Without one, push needs the Push Relay Key setting.
var builtInRelayKey string

const (
	streamHeartbeat   = 30 * time.Second
	maxDevicesPerUser = 10
	maxPushToken      = 1024
)

var relayClient = &http.Client{Timeout: 15 * time.Second}

type notifier struct {
	on bool

	mu      sync.Mutex
	streams map[int]map[chan []byte]struct{}

	// devicesMu serializes changes to the stored push devices.
	devicesMu sync.Mutex
}

type pushDevice struct {
	Token    string `json:"token"`
	Platform string `json:"platform,omitempty"`
	DeviceID string `json:"deviceId,omitempty"`
}

func (s *Server) notificationRoutes() {
	if !s.notify.on {
		return
	}
	s.mux.HandleFunc("POST /Moonfin/Notifications/Register", s.user(s.handleRegisterDevice))
	s.mux.HandleFunc("DELETE /Moonfin/Notifications/Register", s.user(s.handleUnregisterDevice))
	s.mux.HandleFunc("POST /Moonfin/Notifications/Test", s.user(s.handleTestNotification))
}

// serveStream holds the settings stream open the way the Jellyfin plugin
// does: a comment when it connects and every 30 seconds after, and each event
// as a data line.
func (s *Server) serveStream(w http.ResponseWriter, r *http.Request) {
	userID := callerOf(r).UserID
	events := make(chan []byte, 16)
	s.notify.mu.Lock()
	if s.notify.streams == nil {
		s.notify.streams = map[int]map[chan []byte]struct{}{}
	}
	if s.notify.streams[userID] == nil {
		s.notify.streams[userID] = map[chan []byte]struct{}{}
	}
	s.notify.streams[userID][events] = struct{}{}
	s.notify.mu.Unlock()
	defer func() {
		s.notify.mu.Lock()
		if delete(s.notify.streams[userID], events); len(s.notify.streams[userID]) == 0 {
			delete(s.notify.streams, userID)
		}
		s.notify.mu.Unlock()
	}()

	rc := http.NewResponseController(w)
	w.Header().Set("Content-Type", "text/event-stream; charset=utf-8")
	w.Header().Set("Cache-Control", "no-cache")
	w.Header().Set("X-Accel-Buffering", "no")
	heartbeat := time.NewTicker(streamHeartbeat)
	defer heartbeat.Stop()
	line := []byte(":connected\n\n")
	for {
		if _, err := w.Write(line); err != nil {
			return
		}
		if err := rc.Flush(); err != nil {
			return
		}
		select {
		case <-r.Context().Done():
			return
		case <-heartbeat.C:
			line = []byte(":heartbeat\n\n")
		case payload := <-events:
			line = fmt.Appendf(nil, "data: %s\n\n", payload)
		}
	}
}

// notifyUser sends an event to the account's open settings streams. A stream
// that has fallen too far behind misses it.
func (s *Server) notifyUser(userID int, event any) {
	s.notifyWhere(event, func(id int) bool { return id == userID })
}

// notifyAll sends an event to every open settings stream.
func (s *Server) notifyAll(event any) {
	s.notifyWhere(event, func(int) bool { return true })
}

func (s *Server) notifyWhere(event any, wanted func(userID int) bool) {
	payload, err := json.Marshal(event)
	if err != nil {
		return
	}
	s.notify.mu.Lock()
	defer s.notify.mu.Unlock()
	for userID, streams := range s.notify.streams {
		if !wanted(userID) {
			continue
		}
		for events := range streams {
			select {
			case events <- payload:
			default:
			}
		}
	}
}

func (s *Server) handleRegisterDevice(w http.ResponseWriter, r *http.Request) {
	r.Body = http.MaxBytesReader(w, r.Body, 16<<10)
	in, _ := readBody(r)
	device := pushDevice{Token: strings.TrimSpace(str(in["token"])), Platform: str(in["platform"]), DeviceID: str(in["deviceid"])}
	switch {
	case device.Token == "":
		writeJSON(w, http.StatusBadRequest, M{"error": "Token is required"})
		return
	case len(device.Token) > maxPushToken || len(device.Platform) > 64 || len(device.DeviceID) > 256:
		writeJSON(w, http.StatusBadRequest, M{"error": "The registration is too long"})
		return
	}
	fits, err := s.changeDevices(r.Context(), callerOf(r).UserID, func(list []pushDevice) []pushDevice {
		list = slices.DeleteFunc(list, func(d pushDevice) bool { return sameDevice(d, device.Token, device.DeviceID) })
		list = append(list, device)
		return list[max(0, len(list)-maxDevicesPerUser):]
	})
	switch {
	case err != nil:
		storageFailed(w, r, err)
	case !fits:
		writeJSON(w, http.StatusBadRequest, M{"error": "Moonbase can't keep any more devices"})
	default:
		writeJSON(w, http.StatusOK, M{"success": true})
	}
}

func (s *Server) handleUnregisterDevice(w http.ResponseWriter, r *http.Request) {
	r.Body = http.MaxBytesReader(w, r.Body, 16<<10)
	in, _ := readBody(r)
	token, deviceID := strings.TrimSpace(str(in["token"])), str(in["deviceid"])
	if _, err := s.changeDevices(r.Context(), callerOf(r).UserID, func(list []pushDevice) []pushDevice {
		return slices.DeleteFunc(list, func(d pushDevice) bool { return sameDevice(d, token, deviceID) })
	}); err != nil {
		storageFailed(w, r, err)
		return
	}
	writeJSON(w, http.StatusOK, M{"success": true})
}

// handleTestNotification sends the caller a test in the app and to every
// phone, and waits for the phones so the app can say how each one went.
// Quiet hours and repeat checks don't apply.
func (s *Server) handleTestNotification(w http.ResponseWriter, r *http.Request) {
	caller := callerOf(r)
	ctx := r.Context()
	allDevices, err := s.loadDevices(ctx)
	if err != nil {
		storageFailed(w, r, err)
		return
	}
	test := userNotification{Category: catTest, Title: "Moonfin Push Test", Body: "Notifications are working properly!"}
	s.notifyUser(caller.UserID, inAppEvent(test, ""))
	outcomes := s.pushToUser(ctx, caller.UserID, pushFor(test))
	if outcomes == nil {
		outcomes = []deviceOutcome{}
	}
	writeJSON(w, http.StatusOK, M{
		"success":      true,
		"pushEnabled":  s.pushKey(s.config(ctx)) != "",
		"devicesCount": len(allDevices[strconv.Itoa(caller.UserID)]),
		"devices":      outcomes,
	})
}

func sameDevice(d pushDevice, token, deviceID string) bool {
	return (token != "" && d.Token == token) || (deviceID != "" && d.DeviceID == deviceID)
}

func (s *Server) loadDevices(ctx context.Context) (map[string][]pushDevice, error) {
	var all map[string][]pushDevice
	_, err := s.loadJSON(ctx, keyPushDevices, &all)
	return all, err
}

// changeDevices replaces the account's devices with what change makes of
// them. False means they no longer fit.
func (s *Server) changeDevices(ctx context.Context, userID int, change func([]pushDevice) []pushDevice) (bool, error) {
	s.notify.devicesMu.Lock()
	defer s.notify.devicesMu.Unlock()
	all, err := s.loadDevices(ctx)
	if err != nil {
		return false, err
	}
	if all == nil {
		all = map[string][]pushDevice{}
	}
	account := strconv.Itoa(userID)
	if all[account] = change(all[account]); len(all[account]) == 0 {
		delete(all, account)
	}
	return s.saveWithin(ctx, keyPushDevices, all)
}

// saveWithin saves v unless it's grown past what Silo's instance state can
// hold, which the other hosts keep to as well. False means it didn't fit.
func (s *Server) saveWithin(ctx context.Context, key string, v any) (bool, error) {
	raw, err := json.Marshal(v)
	if err != nil || len(raw) > store.MaxValueBytes {
		return false, err
	}
	if err := s.kv.Put(ctx, key, raw); err != nil {
		return false, fmt.Errorf("write %s: %w", key, err)
	}
	return true, nil
}

// pushKey is the key pushes are signed with, or "" when push is off: the host
// has no notifications, the admin turned the relay off, or there's no relay
// address or key.
func (s *Server) pushKey(cfg Config) string {
	if !s.notify.on || !cfg.PushRelayEnabled || cfg.PushRelayURL == "" {
		return ""
	}
	return cmp.Or(cfg.PushRelayAppKey, builtInRelayKey)
}

// pushMessage is what a push says and how the phone files it. Category picks
// the Android channel and iOS thread.
type pushMessage struct {
	Title, Body, Route, Category, Image, Tag string
	RequestID                                string
}

type deviceOutcome struct {
	Platform string `json:"platform,omitempty"`
	DeviceID string `json:"deviceId,omitempty"`
	OK       bool   `json:"ok"`
	Dead     bool   `json:"dead"`
	Error    string `json:"error,omitempty"`
}

type relayResult struct {
	Token  string `json:"token"`
	OK     bool   `json:"ok"`
	Dead   bool   `json:"dead"`
	Status string `json:"status"`
}

const relayRetryDelay = 2 * time.Second

var retryableRelayStatus = []string{"UNAVAILABLE", "INTERNAL", "network_error", "relay unavailable", "500", "502", "503", "504"}

// pushToUser sends a push to each of the account's phones through the relay,
// forgets the devices the relay says are gone, and reports how each went.
func (s *Server) pushToUser(ctx context.Context, userID int, msg pushMessage) []deviceOutcome {
	if !s.notify.on {
		return nil
	}
	cfg := s.config(ctx)
	key := s.pushKey(cfg)
	if key == "" {
		return nil
	}
	all, err := s.loadDevices(ctx)
	if err != nil {
		slog.WarnContext(ctx, "push: read the devices", "error", err)
		return nil
	}
	devices := all[strconv.Itoa(userID)]
	if len(devices) == 0 {
		return nil
	}
	// iOS draws Approve and Deny from the category on the push itself, so a
	// request goes to iPhones as its own send.
	var plain, iosRequest []string
	for _, d := range devices {
		if msg.RequestID != "" && strings.EqualFold(d.Platform, "ios") {
			iosRequest = append(iosRequest, d.Token)
		} else {
			plain = append(plain, d.Token)
		}
	}
	results := map[string]relayResult{}
	for _, group := range []struct {
		tokens []string
		ios    bool
	}{{plain, false}, {iosRequest, true}} {
		s.sendRelayWithRetry(ctx, cfg.PushRelayURL, key, userID, relayPayload(msg, group.ios), group.tokens, results)
	}
	var dead []string
	outcomes := []deviceOutcome{}
	for _, d := range devices {
		r := results[d.Token]
		o := deviceOutcome{Platform: d.Platform, DeviceID: d.DeviceID, OK: r.OK, Dead: r.Dead}
		if !r.OK {
			o.Error = cmp.Or(r.Status, "no answer")
		}
		if r.Dead {
			dead = append(dead, d.Token)
		}
		outcomes = append(outcomes, o)
	}
	if len(dead) > 0 {
		if _, err := s.changeDevices(ctx, userID, func(list []pushDevice) []pushDevice {
			return slices.DeleteFunc(list, func(d pushDevice) bool { return slices.Contains(dead, d.Token) })
		}); err != nil {
			slog.WarnContext(ctx, "push: forget gone devices", "user", userID, "error", err)
		}
	}
	return outcomes
}

// relayPayload is msg as the relay takes it. iosRequest adds the request id
// and the category iOS draws Approve and Deny from.
func relayPayload(msg pushMessage, iosRequest bool) M {
	data := M{"category": msg.Category}
	payload := M{"title": msg.Title, "body": msg.Body, "route": msg.Route, "data": data,
		"channelId": channelFor(msg.Category), "threadId": msg.Category}
	if iosRequest {
		data["requestId"] = msg.RequestID
		data["kind"] = "request"
		payload["apnsCategory"] = "seerr_request"
	}
	if msg.Tag != "" {
		payload["collapseKey"] = msg.Tag
	}
	if msg.Image != "" {
		payload["image"] = msg.Image
	}
	return payload
}

// sendRelayWithRetry sends payload to tokens and records each answer in
// results. A failed call, or a token FCM couldn't take for a passing reason,
// gets one more try. Only a token FCM no longer knows is reported dead.
func (s *Server) sendRelayWithRetry(ctx context.Context, relayURL, key string, userID int, payload M, pending []string, results map[string]relayResult) {
	for attempt := 0; attempt < 2 && len(pending) > 0; attempt++ {
		if attempt > 0 {
			select {
			case <-ctx.Done():
				return
			case <-time.After(relayRetryDelay):
			}
		}
		payload["tokens"] = pending
		got, err := sendRelay(ctx, relayURL, key, payload)
		if err != nil {
			slog.WarnContext(ctx, "push: the relay didn't take it", "user", userID, "error", err)
		}
		for _, t := range pending {
			results[t] = relayResult{Token: t, Status: relayErrorStatus(err)}
		}
		for _, r := range got {
			results[r.Token] = r
		}
		pending = slices.DeleteFunc(pending, func(t string) bool {
			r := results[t]
			return r.OK || r.Dead || !slices.Contains(retryableRelayStatus, r.Status)
		})
	}
}

type relayStatusError int

func (e relayStatusError) Error() string { return fmt.Sprintf("the relay answered %d", int(e)) }

// relayErrorStatus names a failed call the way the relay names a failed
// token, so both retry by the same rule.
func relayErrorStatus(err error) string {
	var status relayStatusError
	switch {
	case err == nil:
		return "no answer"
	case !errors.As(err, &status):
		return "network_error"
	case status >= 500 || status == http.StatusTooManyRequests:
		return "relay unavailable"
	}
	return "relay status " + strconv.Itoa(int(status))
}

// sendRelay posts one push to the relay and returns what it says about each
// token. An answer it can't read reports nothing, so nothing is pruned.
func sendRelay(ctx context.Context, relayURL, key string, payload M) ([]relayResult, error) {
	body, err := json.Marshal(payload)
	if err != nil {
		return nil, err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, relayURL, bytes.NewReader(body))
	if err != nil {
		return nil, err
	}
	req.Header.Set("Authorization", "Bearer "+key)
	req.Header.Set("Content-Type", "application/json")
	resp, err := relayClient.Do(req)
	if err != nil {
		return nil, err
	}
	defer resp.Body.Close()
	if resp.StatusCode/100 != 2 {
		return nil, relayStatusError(resp.StatusCode)
	}
	var v struct {
		Results []relayResult `json:"results"`
	}
	if json.NewDecoder(io.LimitReader(resp.Body, 1<<20)).Decode(&v) != nil {
		return nil, nil
	}
	return v.Results, nil
}
