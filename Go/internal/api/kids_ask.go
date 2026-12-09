package api

import (
	"encoding/json"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/Moonfin-Client/Plugin/Go/internal/settings"
)

// A child in Kids Mode asking their grown-ups to leave it. The grown-ups come
// from the child's settings, which only an admin sets, and the asks live in
// memory since one only matters for the few minutes a child waits on it.

const (
	kidsAskLifetime = 15 * time.Minute
	// Asking again this soon hands back the same ask, so a child can't flood
	// the grown-ups' phones.
	kidsAskCooldown = time.Minute
	// Pushes put this in front of the id, so the Approve and Deny buttons know
	// they're answering a kids ask.
	kidsAskPushPrefix = "kids:"
)

type kidsGrownUp struct {
	UserID int
	Title  string
}

type kidsAsk struct {
	ID, KidName, Status, AnsweredBy string
	KidUserID                       int
	GrownUps                        []kidsGrownUp
	Created                         time.Time
}

type kidsAskStore struct {
	mu   sync.Mutex
	asks map[string]*kidsAsk
}

func (k *kidsAskStore) pruneLocked(now time.Time) {
	for id, a := range k.asks {
		if now.Sub(a.Created) > kidsAskLifetime {
			delete(k.asks, id)
		}
	}
}

// open starts an ask, or returns the child's pending one from under a minute
// ago with fresh false, since its grown-ups were already told.
func (k *kidsAskStore) open(kid int, kidName string, grownUps []kidsGrownUp, now time.Time) (a kidsAsk, fresh bool) {
	k.mu.Lock()
	defer k.mu.Unlock()
	k.pruneLocked(now)
	for id, old := range k.asks {
		if old.KidUserID != kid {
			continue
		}
		if old.Status == "pending" && now.Sub(old.Created) < kidsAskCooldown {
			return *old, false
		}
		delete(k.asks, id)
	}
	if k.asks == nil {
		k.asks = map[string]*kidsAsk{}
	}
	ask := &kidsAsk{ID: newMessageID(), KidUserID: kid, KidName: kidName, Status: "pending", GrownUps: grownUps, Created: now}
	k.asks[ask.ID] = ask
	return *ask, true
}

func (a *kidsAsk) grownUp(user int) *kidsGrownUp {
	for i := range a.GrownUps {
		if a.GrownUps[i].UserID == user {
			return &a.GrownUps[i]
		}
	}
	return nil
}

// get finds an ask the user is part of. With answer set, a grown-up's answer
// is recorded first, and the first answer stands.
func (k *kidsAskStore) get(id string, user int, now time.Time, answer *bool) (kidsAsk, bool) {
	k.mu.Lock()
	defer k.mu.Unlock()
	k.pruneLocked(now)
	a := k.asks[strings.TrimPrefix(id, kidsAskPushPrefix)]
	if a == nil {
		return kidsAsk{}, false
	}
	g := a.grownUp(user)
	if answer != nil {
		if g == nil {
			return kidsAsk{}, false
		}
		if a.Status == "pending" {
			a.Status = "denied"
			if *answer {
				a.Status = "approved"
			}
			a.AnsweredBy = g.Title
		}
	}
	if a.KidUserID != user && g == nil {
		return kidsAsk{}, false
	}
	return *a, true
}

func kidsAskView(a kidsAsk) M {
	view := M{"id": a.ID, "kidName": a.KidName, "status": a.Status, "answeredBy": nil}
	if a.AnsweredBy != "" {
		view["answeredBy"] = a.AnsweredBy
	}
	return view
}

func (s *Server) handleOpenKidsAsk(w http.ResponseWriter, r *http.Request) {
	var body struct{ Profile string }
	_ = json.NewDecoder(r.Body).Decode(&body)
	if body.Profile == "" {
		body.Profile = "global"
	}
	name, ok := settings.ProfileName(body.Profile)
	if !ok {
		writeError(w, http.StatusBadRequest, "Invalid profile: "+body.Profile)
		return
	}
	resolved, err := s.resolve(r, name, false)
	if err != nil {
		storageFailed(w, r, err)
		return
	}
	me := callerOf(r)
	var grownUps []kidsGrownUp
	list, _ := resolved["kidsModeGrownUps"].([]any)
	for _, entry := range list {
		g, _ := entry.(map[string]any)
		id, err := strconv.Atoi(str(g["userId"]))
		if err != nil || id == me.UserID {
			continue
		}
		grownUps = append(grownUps, kidsGrownUp{UserID: id, Title: str(g["title"])})
	}
	if len(grownUps) == 0 {
		writeError(w, http.StatusNotFound, "No grown-ups are set for this account")
		return
	}
	kidName := me.UserName
	if me.ProfileName != "" {
		kidName = me.ProfileName
	}
	if kidName == "" {
		kidName = "Your child"
	}
	ask, fresh := s.kidsAsks.open(me.UserID, kidName, grownUps, time.Now())
	if fresh {
		for _, g := range ask.GrownUps {
			s.sendNotification(r.Context(), g.UserID, userNotification{
				Category:  catKidsAsk,
				Title:     kidName + " wants to leave Kids Mode",
				Body:      "Approve turns Kids Mode off on " + kidName + "'s device.",
				Route:     "/kids-ask/" + ask.ID,
				DedupeKey: ask.ID,
				RequestID: kidsAskPushPrefix + ask.ID,
				NoHistory: true,
			})
		}
	}
	writeJSON(w, http.StatusOK, kidsAskView(ask))
}

func (s *Server) handleGetKidsAsk(w http.ResponseWriter, r *http.Request) {
	s.writeKidsAsk(w, r, nil)
}

func (s *Server) handleAnswerKidsAsk(w http.ResponseWriter, r *http.Request) {
	var body struct{ Approve bool }
	if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
		writeError(w, http.StatusBadRequest, "Invalid body")
		return
	}
	s.writeKidsAsk(w, r, &body.Approve)
}

func (s *Server) writeKidsAsk(w http.ResponseWriter, r *http.Request, answer *bool) {
	ask, ok := s.kidsAsks.get(r.PathValue("id"), callerOf(r).UserID, time.Now(), answer)
	if !ok {
		writeError(w, http.StatusNotFound, "This ask has ended")
		return
	}
	writeJSON(w, http.StatusOK, kidsAskView(ask))
}
