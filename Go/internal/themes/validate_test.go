package themes

import (
	"encoding/json"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"testing"
)

const colour = "#FF112233"

func colours(keys []string) M {
	m := M{}
	for _, k := range keys {
		m[k] = colour
	}
	return m
}

// Valid is a theme the validator accepts, as the Emby plugin's ThemeFixture
// builds it, run through JSON so numbers are float64 as on the wire.
func Valid() M {
	border := func() M { return M{"color": colour, "width": 2} }
	book := colours(requiredBookColors)
	book["placeholderPalette"] = []any{colour}
	theme := M{
		"schemaVersion": 1, "id": "midnight-blue", "displayName": "Midnight Blue",
		"colors": colours(requiredColors), "semantic": colours(requiredSemantic), "book": book,
		"borders": M{
			"cardBorder": border(), "chipBorder": border(), "focusBorder": border(),
			"cardRadius": 8, "chipRadius": 4, "chipBackground": colour,
			"focusGlow": []any{M{"color": colour, "blurRadius": 4, "offsetX": 0, "offsetY": 1, "spreadRadius": 2}},
		},
	}
	raw, _ := json.Marshal(theme)
	var out M
	_ = json.Unmarshal(raw, &out)
	return out
}

func TestValidAccepted(t *testing.T) {
	id, name, errs, _ := Validate(Valid())
	if len(errs) != 0 || id != "midnight-blue" || name != "Midnight Blue" {
		t.Fatalf("%q %q %v", id, name, errs)
	}
}

func TestRejections(t *testing.T) {
	for want, mutate := range map[string]func(M){
		"id must match ^[a-z0-9_-]{2,40}$.":                                    func(m M) { m["id"] = "Bad Id" },
		"displayName cannot contain script tags.":                              func(m M) { m["displayName"] = "<SCRIPT>x" },
		"schemaVersion must be 1 or 2.":                                        func(m M) { m["schemaVersion"] = 3.0 },
		"schemaVersion must be an integer.":                                    func(m M) { m["schemaVersion"] = 1.5 },
		"colors.accent is required.":                                           func(m M) { delete(m["colors"].(M), "accent") },
		"semantic.statusPending must be a valid color (#RRGGBB or #AARRGGBB).": func(m M) { m["semantic"].(M)["statusPending"] = "red" },
		"book.placeholderPalette must contain 1 to 16 colors.":                 func(m M) { m["book"].(M)["placeholderPalette"] = []any{} },
		"borders.cardBorder.width must be between 0 and 16.":                   func(m M) { m["borders"].(M)["cardBorder"].(M)["width"] = 17.0 },
		"borders.focusGlow[0].spreadRadius is required.":                       func(m M) { delete(m["borders"].(M)["focusGlow"].([]any)[0].(M), "spreadRadius") },
		"textGlow[0].spreadRadius must be 0 for textGlow.": func(m M) {
			m["textGlow"] = []any{M{"color": colour, "blurRadius": 1.0, "offsetX": 0.0, "offsetY": 0.0, "spreadRadius": 1.0}}
		},
		"isGlass must be true or false.":                        func(m M) { m["isGlass"] = "yes" },
		"borders.chipRadius must be a number or corner object.": func(m M) { m["borders"].(M)["chipRadius"] = "4" },
	} {
		theme := Valid()
		mutate(theme)
		if _, _, errs, _ := Validate(theme); !slices.Contains(errs, want) {
			t.Errorf("want %q, got %v", want, errs)
		}
	}
}

func TestBrokenJSONSaysSo(t *testing.T) {
	for raw, want := range map[string]string{
		`{"id": "a",}`: "Invalid JSON body.",
		`[1, 2]`:       "Theme payload must be a JSON object.",
		`null`:         "Theme payload must be a JSON object.",
	} {
		if _, _, errs, _ := ValidateBytes([]byte(raw)); !slices.Equal(errs, []string{want}) {
			t.Errorf("%s: want %q, got %v", raw, want, errs)
		}
	}
}

func TestPaddedIDRefused(t *testing.T) {
	theme := Valid()
	theme["id"] = " padded_id "
	if _, _, errs, _ := Validate(theme); !slices.Contains(errs, "id must match ^[a-z0-9_-]{2,40}$.") {
		t.Errorf("a padded id was accepted: %v", errs)
	}
}

func TestVersion2Fields(t *testing.T) {
	theme := Valid()
	theme["schemaVersion"] = 2.0
	theme["author"] = strings.Repeat("é", 80)
	theme["bodyFontFamily"] = "NeonPulseBody"
	theme["accentTitles"], theme["edgeGlow"], theme["outlinePanels"] = true, false, true
	theme["navSurface"] = "translucent"
	theme["colors"].(M)["accentSecondary"] = "#00E5FF"
	theme["card"] = M{"focusScale": 1.15, "focusEffect": "glow"}
	theme["layout"] = M{
		"global":  M{"detailScreenStyle": "quickLook", "detailsScreenBlur": "25", "browsingBlur": 0.0, "detailsBackdropEnabled": false, "someFutureKey": "x"},
		"tv":      M{"navbarPosition": "left", "sidebarStyle": "mosaic"},
		"watchOS": "an unknown scope is left alone",
	}
	if _, _, errs, _ := Validate(theme); len(errs) != 0 {
		t.Fatalf("a full version 2 theme must pass: %v", errs)
	}

	for want, mutate := range map[string]func(M){
		"author must be at most 80 characters.":                                func(m M) { m["author"] = strings.Repeat("😀", 41) },
		"author cannot contain script tags.":                                   func(m M) { m["author"] = "<script>" },
		"bodyFontFamily must be a string.":                                     func(m M) { m["bodyFontFamily"] = 1.0 },
		"edgeGlow must be true or false.":                                      func(m M) { m["edgeGlow"] = "true" },
		"colors.accentSecondary must be a valid color (#RRGGBB or #AARRGGBB).": func(m M) { m["colors"].(M)["accentSecondary"] = "#0EF" },
		"navSurface must be one of solid, translucent, transparent, glass.":    func(m M) { m["navSurface"] = "frosted" },
		"card must be an object.":                                              func(m M) { m["card"] = nil },
		"card.focusScale must be between 1 and 1.15.":                          func(m M) { m["card"] = M{"focusScale": 1.2} },
		"card.focusEffect must be one of ring, glow.":                          func(m M) { m["card"] = M{"focusEffect": "pulse"} },
		"layout must be an object.":                                            func(m M) { m["layout"] = []any{} },
		"layout.tv must be an object.":                                         func(m M) { m["layout"] = M{"tv": "left"} },
		"layout.mobile.navbarPosition must be one of top, left, bottom.":       func(m M) { m["layout"] = M{"mobile": M{"navbarPosition": "right"}} },
		"layout.global.detailExpandedTabs must be true or false.":              func(m M) { m["layout"] = M{"global": M{"detailExpandedTabs": "true"}} },
		"layout.tv.detailsScreenBlur must be a whole number from 0 to 25.":     func(m M) { m["layout"] = M{"tv": M{"detailsScreenBlur": "26"}} },
		"layout.desktop.browsingBlur must be a whole number from 0 to 25.":     func(m M) { m["layout"] = M{"desktop": M{"browsingBlur": 2.5}} },
		"id conflicts with a protected built-in theme.":                        func(m M) { m["id"] = "8bit_hero" },
	} {
		theme := Valid()
		mutate(theme)
		if _, _, errs, _ := Validate(theme); !slices.Contains(errs, want) {
			t.Errorf("want %q, got %v", want, errs)
		}
	}
}

func TestWarnings(t *testing.T) {
	// The fixture paints every color the same, so every contrast pair is 1:1.
	_, _, errs, warns := Validate(Valid())
	if len(errs) != 0 || len(warns) != 6 || !strings.HasPrefix(warns[0], "colors.onBackground on colors.background has a contrast of 1.00:1") {
		t.Fatalf("errors %v, warnings %v", errs, warns)
	}
	if got := contrast(parseColor("#FFFFFFFF"), parseColor("#FF00A4DC")); strconv.FormatFloat(got, 'f', 2, 64) != "2.86" {
		t.Fatalf("Moonfin's onAccent contrast = %v, want 2.86", got)
	}

	theme := Valid()
	theme["colors"].(M)["background"] = "#FFFFFF"
	theme["fontFamily"] = ""
	_, _, _, warns = Validate(theme)
	if !slices.Contains(warns, "Light backgrounds aren't supported yet. Parts of the apps would draw white text on them.") ||
		!slices.ContainsFunc(warns, func(w string) bool { return strings.HasPrefix(w, "fontFamily should be one of Roboto") }) {
		t.Fatalf("warnings %v", warns)
	}

	theme = Valid()
	theme["id"] = "Bad"
	if _, _, errs, warns := Validate(theme); len(errs) == 0 || warns != nil {
		t.Fatalf("a refused theme gets no warnings: %v %v", errs, warns)
	}
}

func TestToVersion1(t *testing.T) {
	for in, want := range map[string]string{
		`{"schemaVersion":2,"id":"a","navSurface":"glass","card":{"focusScale":1.08}}`:    `{"card":{"focusScale":1.08},"id":"a","navSurface":"glass","schemaVersion":1,"transparentNavbarSurface":true}`,
		`{"id":"a","navSurface":"translucent"}`:                                           `{"id":"a","navSurface":"translucent","schemaVersion":1}`,
		`{"schemaVersion":2,"navSurface":"transparent","transparentNavbarSurface":false}`: `{"navSurface":"transparent","schemaVersion":1,"transparentNavbarSurface":false}`,
		`{"schemaVersion":1,"id":"b"}`:                                                    `{"id":"b","schemaVersion":1}`,
	} {
		if got := string(ToVersion1([]byte(in))); got != want {
			t.Errorf("ToVersion1(%s) = %s, want %s", in, got, want)
		}
	}
}

// fixturesDir is the Plugin repo's pinned copy of the shared theme fixtures.
const fixturesDir = "../../../theme-fixtures"

// aboutField says whether an error is about a field: its message starts with
// the field's path. The servers refuse an oversized body before reading it,
// and the fixtures call that field size.
func aboutField(msg, field string) bool {
	if field == "size" {
		return strings.Contains(msg, "exceeds max size")
	}
	return msg == field || slices.ContainsFunc([]string{" ", ":", ".", "["}, func(c string) bool { return strings.HasPrefix(msg, field+c) })
}

func checkFixture(t *testing.T, path string) (errs, warns []string) {
	t.Helper()
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	_, _, errs, warns = ValidateBytes(raw)
	return errs, warns
}

func TestSharedFixtures(t *testing.T) {
	if _, err := os.Stat(fixturesDir); err != nil {
		t.Skip("Plugin/theme-fixtures/ is missing. Run Themes/scripts/sync-fixtures.sh to pin a copy of the shared fixtures.")
	}
	files := func(dir string) []string {
		found, _ := filepath.Glob(filepath.Join(fixturesDir, dir, "*.theme.json"))
		if len(found) == 0 {
			t.Fatalf("no fixtures in %s", dir)
		}
		return found
	}
	for _, path := range files("good") {
		if errs, _ := checkFixture(t, path); len(errs) != 0 {
			t.Errorf("%s: expected no errors, got %v", path, errs)
		}
	}
	for _, path := range files("bad") {
		var expect struct{ Field string }
		raw, err := os.ReadFile(strings.TrimSuffix(path, ".theme.json") + ".expect.json")
		if err != nil || json.Unmarshal(raw, &expect) != nil || expect.Field == "" {
			t.Errorf("%s: no readable expect.json", path)
			continue
		}
		errs, _ := checkFixture(t, path)
		if !slices.ContainsFunc(errs, func(e string) bool { return aboutField(e, expect.Field) }) {
			t.Errorf("%s: expected an error about %s, got %v", path, expect.Field, errs)
		}
	}
	for _, path := range files("warn") {
		if errs, warns := checkFixture(t, path); len(errs) != 0 || len(warns) == 0 {
			t.Errorf("%s: expected warnings and no errors, got %v and %v", path, errs, warns)
		}
	}
}
