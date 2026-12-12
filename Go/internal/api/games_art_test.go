package api

import (
	"bytes"
	"context"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"strings"
	"sync/atomic"
	"testing"
)

var testPNG = append([]byte("\x89PNG\r\n\x1a\n"), make([]byte, 32)...)

// fakeSets stands in for raw.githubusercontent.com, which answers a git
// symlink with the name it points to.
func fakeSets(t *testing.T, files map[string]string, statuses map[string]int) (*atomic.Int32, func(name string) string) {
	t.Helper()
	var hits atomic.Int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		hits.Add(1)
		name := strings.TrimPrefix(r.URL.Path, "/Sony_-_PlayStation/master/Named_Boxarts/")
		if code, ok := statuses[name]; ok {
			w.WriteHeader(code)
			return
		}
		body, ok := files[name]
		if !ok {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Content-Type", "text/plain; charset=utf-8")
		w.Write([]byte(body))
	}))
	t.Cleanup(srv.Close)
	old := libretroThumbs
	libretroThumbs = srv.URL + "/"
	t.Cleanup(func() { libretroThumbs = old })
	return &hits, func(name string) string {
		return libretroThumbs + "Sony_-_PlayStation/master/Named_Boxarts/" + url.PathEscape(name) + ".png"
	}
}

func TestArtFollowsLibretroSymlinks(t *testing.T) {
	png := string(testPNG)
	cases := []struct {
		name      string
		files     map[string]string
		statuses  map[string]int
		want      bool
		transient bool
		hits      int32
	}{
		{"one link", map[string]string{"Game (Disc 2).png": "Game (Disc 1).png", "Game (Disc 1).png": png}, nil, true, false, 2},
		{"a chain with odd names", map[string]string{
			"Game (Disc 2).png":                     "Asuka 120% #1 (Japan, Asia).png",
			"Asuka 120% #1 (Japan, Asia).png":       "Ghouls'n Ghosts (En,Ja) & more....png",
			"Ghouls'n Ghosts (En,Ja) & more....png": png,
		}, nil, true, false, 3},
		{"a loop", map[string]string{"Game (Disc 2).png": "Loop.png", "Loop.png": "Game (Disc 2).png"}, nil, false, false, 5},
		{"a dangling link", map[string]string{"Game (Disc 2).png": "Gone.png"}, nil, false, false, 2},
		{"a target that is busy", map[string]string{"Game (Disc 2).png": "Busy.png"}, map[string]int{"Busy.png": 503}, false, true, 2},
		{"a link out of its folder", map[string]string{"Game (Disc 2).png": "../Named_Snaps/Game.png"}, nil, false, false, 1},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			hits, at := fakeSets(t, c.files, c.statuses)
			a := newArtFetcher()
			dir := t.TempDir()
			file, err := a.find(context.Background(), dir, []string{at("Game (Disc 2)")})
			if c.transient != (err != nil) {
				t.Fatalf("err = %v", err)
			}
			if c.want != (file != "") || hits.Load() != c.hits {
				t.Fatalf("file %q after %d requests", file, hits.Load())
			}
			if c.want {
				if b, _ := os.ReadFile(file); !bytes.Equal(b, testPNG) {
					t.Fatalf("kept %q", b)
				}
			}
			// A kept file or a confirmed miss isn't fetched again, but a busy target is.
			want := c.hits
			if c.transient {
				want *= 2
			}
			a.find(context.Background(), dir, []string{at("Game (Disc 2)")})
			if got := hits.Load(); got != want {
				t.Fatalf("asked %d times after a second find, want %d", got, want)
			}
		})
	}
}

func TestArtDoesNotFollowLinksOutsideLibretro(t *testing.T) {
	var hits atomic.Int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		hits.Add(1)
		w.Write([]byte("Other Cover.png"))
	}))
	defer srv.Close()
	a := newArtFetcher()
	if file, err := a.find(context.Background(), t.TempDir(), []string{srv.URL + "/romm/cover.png"}); file != "" || err != nil || hits.Load() != 1 {
		t.Fatalf("file %q err %v after %d requests", file, err, hits.Load())
	}
}

func TestLibretroArtPointsAtTheSetsRepo(t *testing.T) {
	urls := libretroArt("snes", "SNES", "Super Mario World (USA).sfc", "Super Mario World", "snap")
	want := "https://raw.githubusercontent.com/libretro-thumbnails/Nintendo_-_Super_Nintendo_Entertainment_System/master/Named_Snaps/Super%20Mario%20World%20%28USA%29.png"
	if len(urls) != 2 || urls[0] != want {
		t.Fatalf("urls = %v", urls)
	}
	gb := libretroArt("gb", "GB", "Tetris (World).gb", "", "boxart")
	if len(gb) != 2 || !strings.Contains(gb[1], "/Nintendo_-_Game_Boy_Color/master/Named_Boxarts/") {
		t.Fatalf("gb urls = %v", gb)
	}
}

func TestLinkTarget(t *testing.T) {
	for body, want := range map[string]bool{
		"Super Mario World (USA).png":          true,
		"Pokémon - Blue Version (USA).png":     true,
		"Shin Megami Tensei if... (Japan).png": true,
		"Upper.PNG":                            true,
		"x.png":                                true,
		".png":                                 false,
		"":                                     false,
		"Trailing newline.png\n":               false,
		"../up.png":                            false,
		`a\b.png`:                              false,
		"Not an image.jpg":                     false,
		"\xff\xfe.png":                         false,
		strings.Repeat("a", 1020) + ".png":     true,
		strings.Repeat("a", 1021) + ".png":     false,
	} {
		if got := linkTarget([]byte(body)) != ""; got != want {
			t.Errorf("linkTarget(%.40q) = %v", body, got)
		}
	}
	if linkTarget(testPNG) != "" {
		t.Error("a PNG read as a link")
	}
}
