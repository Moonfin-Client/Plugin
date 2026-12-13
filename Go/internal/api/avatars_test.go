package api

import (
	"bytes"
	"context"
	"encoding/base64"
	"net/http"
	"net/http/httptest"
	"os"
	"testing"
	"testing/fstest"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

const avatarDir = "../../../shared/Avatars"

func newAvatarServer() *Server {
	h := testHost(store.NewMemKV())
	h.Avatars = os.DirFS(avatarDir)
	return NewServer("1.2.3", h)
}

func TestPingSaysWhetherAvatarsAreServed(t *testing.T) {
	if _, ping := call(t, newAvatarServer(), userMain, "GET", "/Moonfin/Ping", "", nil); ping["avatarsSupported"] != true {
		t.Fatalf("with a pack: avatarsSupported = %v", ping["avatarsSupported"])
	}
	if _, ping := call(t, newTestServer(), userMain, "GET", "/Moonfin/Ping", "", nil); ping["avatarsSupported"] != false {
		t.Fatalf("without a pack: avatarsSupported = %v", ping["avatarsSupported"])
	}
	h := testHost(store.NewMemKV())
	h.Avatars = fstest.MapFS{".keep": {}}
	if _, ping := call(t, NewServer("1.2.3", h), userMain, "GET", "/Moonfin/Ping", "", nil); ping["avatarsSupported"] != false {
		t.Fatalf("placeholder only: avatarsSupported = %v", ping["avatarsSupported"])
	}
}

func TestAvatarListNeedsASignedInUser(t *testing.T) {
	s := newAvatarServer()
	if code, _ := call(t, s, anon, "GET", "/Moonfin/Avatars", "", nil); code != 401 {
		t.Fatalf("anonymous list = %d", code)
	}
	resp := serve(context.Background(), s, userKids, "GET", "/Moonfin/Avatars", "", nil)
	want, _ := os.ReadFile(avatarDir + "/avatars.json")
	if got := readAll(t, resp); resp.StatusCode != 200 || !bytes.Equal(got, want) {
		t.Fatalf("list = %d, same as avatars.json: %v", resp.StatusCode, bytes.Equal(got, want))
	}
	if ct := resp.Header.Get("Content-Type"); ct != "application/json; charset=utf-8" {
		t.Fatalf("list type = %q", ct)
	}
}

func TestAvatarPicturesAreAnonymous(t *testing.T) {
	s := newAvatarServer()
	full, _ := os.ReadFile(avatarDir + "/full/avatar-001.webp")
	thumb, _ := os.ReadFile(avatarDir + "/thumbs/avatar-001.png")
	cases := []struct {
		path, contentType string
		want              []byte
	}{
		{"/Moonfin/Avatars/avatar-001", "image/webp", full},
		{"/Moonfin/Avatars/avatar-001/Thumb", "image/png", thumb},
		{"/Moonfin/Avatars/avatar-001/Base64", "text/plain; charset=utf-8", []byte(base64.StdEncoding.EncodeToString(full))},
	}
	// A second pass reads the base64 text back from the cache.
	for range 2 {
		for _, tc := range cases {
			resp := serve(context.Background(), s, anon, "GET", tc.path, "", nil)
			got := readAll(t, resp)
			if resp.StatusCode != 200 || !bytes.Equal(got, tc.want) || len(got) == 0 {
				t.Fatalf("%s = %d, %d bytes", tc.path, resp.StatusCode, len(got))
			}
			if ct := resp.Header.Get("Content-Type"); ct != tc.contentType {
				t.Fatalf("%s type = %q", tc.path, ct)
			}
			if cc := resp.Header.Get("Cache-Control"); cc != "public, max-age=31536000, immutable" {
				t.Fatalf("%s cache = %q", tc.path, cc)
			}
		}
	}
}

func TestOnlyManifestIDsFindAPicture(t *testing.T) {
	s := newAvatarServer()
	for _, target := range []string{
		"/Moonfin/Avatars/avatar-000",
		"/Moonfin/Avatars/avatar-186/Thumb",
		"/Moonfin/Avatars/AVATAR-001",
		"/Moonfin/Avatars/avatar-001.webp",
		"/Moonfin/Avatars/avatars.json",
		"/Moonfin/Avatars/..%2Favatars.json",
		"/Moonfin/Avatars/..%2Ffull%2Favatar-001/Base64",
		"/Moonfin/Avatars/%2E%2E/Thumb",
	} {
		w := httptest.NewRecorder()
		s.ServeHTTP(w, httptest.NewRequest("GET", target, nil))
		if w.Code != http.StatusNotFound {
			t.Errorf("%s = %d, want 404", target, w.Code)
		}
	}
}

func TestHostsWithoutAPackServeNoAvatars(t *testing.T) {
	s := newTestServer()
	for _, path := range []string{"/Moonfin/Avatars", "/Moonfin/Avatars/avatar-001", "/Moonfin/Avatars/avatar-001/Thumb"} {
		if code, _ := call(t, s, userMain, "GET", path, "", nil); code != 404 {
			t.Errorf("%s = %d, want 404", path, code)
		}
	}
}
