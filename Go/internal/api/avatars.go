package api

import (
	"encoding/base64"
	"encoding/json"
	"io/fs"
	"log/slog"
	"net/http"
	"sync"
)

// avatarCacheControl lets clients keep a picture for good, since they add the
// pack version to its address.
const avatarCacheControl = "public, max-age=31536000, immutable"

// avatarPack is the built-in avatar pack from shared/Avatars. Apps list it,
// show the thumbs and upload a picked one as the caller's own picture through
// the server's own API, so Moonbase never sets pictures itself.
type avatarPack struct {
	files       fs.FS
	manifest    []byte
	ids         map[string]bool
	base64Texts sync.Map // id to its full picture as base64 text
}

func newAvatarPack(files fs.FS) *avatarPack {
	if files == nil {
		return nil
	}
	manifest, err := fs.ReadFile(files, "avatars.json")
	if err != nil {
		slog.Warn("avatars: the pack isn't built in, so avatars are off", "error", err)
		return nil
	}
	var parsed struct {
		Avatars []struct {
			ID string `json:"id"`
		} `json:"avatars"`
	}
	if err := json.Unmarshal(manifest, &parsed); err != nil {
		slog.Error("avatars: read avatars.json, so avatars are off", "error", err)
		return nil
	}
	ids := make(map[string]bool, len(parsed.Avatars))
	for _, a := range parsed.Avatars {
		ids[a.ID] = true
	}
	return &avatarPack{files: files, manifest: manifest, ids: ids}
}

// read only opens files for ids in the manifest, so an id is never a path.
func (p *avatarPack) read(id, dir, ext string) ([]byte, bool) {
	if !p.ids[id] {
		return nil, false
	}
	data, err := fs.ReadFile(p.files, dir+"/"+id+ext)
	return data, err == nil
}

func (p *avatarPack) full(id string) ([]byte, bool)  { return p.read(id, "full", ".webp") }
func (p *avatarPack) thumb(id string) ([]byte, bool) { return p.read(id, "thumbs", ".png") }

func (p *avatarPack) base64Text(id string) ([]byte, bool) {
	if text, ok := p.base64Texts.Load(id); ok {
		return text.([]byte), true
	}
	data, ok := p.full(id)
	if !ok {
		return nil, false
	}
	text, _ := p.base64Texts.LoadOrStore(id, base64.StdEncoding.AppendEncode(nil, data))
	return text.([]byte), true
}

// avatarRoutes serves the pack where the host has one. The pictures are
// anonymous because TV image nodes can't send auth headers.
func (s *Server) avatarRoutes() {
	p := s.avatars
	if p == nil {
		return
	}
	s.mux.HandleFunc("GET /Moonfin/Avatars", s.user(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json; charset=utf-8")
		_, _ = w.Write(p.manifest)
	}))
	s.mux.HandleFunc("GET /Moonfin/Avatars/{id}", avatarFile(p.full, "image/webp"))
	s.mux.HandleFunc("GET /Moonfin/Avatars/{id}/Thumb", avatarFile(p.thumb, "image/png"))
	s.mux.HandleFunc("GET /Moonfin/Avatars/{id}/Base64", avatarFile(p.base64Text, "text/plain; charset=utf-8"))
}

func avatarFile(get func(id string) ([]byte, bool), contentType string) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		data, ok := get(r.PathValue("id"))
		if !ok {
			writeError(w, http.StatusNotFound, "No such avatar.")
			return
		}
		w.Header().Set("Content-Type", contentType)
		w.Header().Set("Cache-Control", avatarCacheControl)
		w.Header().Set("X-Content-Type-Options", "nosniff")
		_, _ = w.Write(data)
	}
}
