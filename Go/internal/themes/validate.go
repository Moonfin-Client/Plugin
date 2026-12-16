// Package themes checks uploaded custom themes against the schema the
// Moonfin apps load, ported from the Jellyfin plugin's MoonfinThemeValidator
// so a theme either plugin accepts loads the same everywhere.
package themes

import (
	"bytes"
	"encoding/json"
	"fmt"
	"math"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"unicode/utf16"
	"unicode/utf8"
)

type M = map[string]any

var (
	idPattern    = regexp.MustCompile(`^[a-z0-9_-]{2,40}$`)
	colorPattern = regexp.MustCompile(`^#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$`)
	blurText     = regexp.MustCompile(`^[0-9]{1,2}$`)
)

var (
	requiredColors = []string{
		"background", "onBackground", "surface", "onSurface", "surfaceVariant", "scrim",
		"accent", "onAccent", "buttonNormal", "buttonFocused", "buttonDisabled", "buttonActive",
		"onButtonNormal", "onButtonFocused", "onButtonDisabled", "inputBackground", "inputFocused",
		"inputBorder", "inputBorderFocused", "rangeTrack", "rangeProgress", "rangeThumb", "seekbarBuffered",
		"badgeBackground", "onBadge", "badgeUnplayed", "badgeWatched", "recordingActive", "recordingScheduled",
	}
	requiredSemantic = []string{
		"statusAvailable", "statusRequested", "statusPending", "statusDownloading",
		"mediaTypeBadgeMovie", "mediaTypeBadgeShow",
	}
	requiredBookColors = []string{
		"background", "accent", "mutedText", "primaryText", "sectionTitle", "divider",
		"placeholder", "shadow", "gradientTop", "gradientBottom", "inactiveChip",
	}
	radiusCorners = []string{"topLeft", "topRight", "bottomLeft", "bottomRight"}
	// Optional fields the lists above don't cover. A wrong type still breaks
	// theme loading in the apps, so they're checked too.
	optionalColors = []string{"error", "card", "accentSecondary"}
	optionalFlags  = []string{"transparentNavbarSurface", "isGlass", "isPixel", "accentTitles", "edgeGlow", "outlinePanels"}

	reservedIDs  = []string{"moonfin", "neon_pulse", "glass", "8bit_hero"}
	fonts        = []string{"Roboto", "ArchivoNarrow", "NeonPulseDisplay", "NeonPulseBody", "EightBitHero"}
	navSurfaces  = []string{"solid", "translucent", "transparent", "glass"}
	focusEffects = []string{"ring", "glow"}
	layoutScopes = []string{"global", "tv", "mobile", "desktop"}
	layoutValues = []struct {
		key    string
		values []string
	}{
		{"navbarPosition", []string{"top", "left", "bottom"}},
		{"topNavbarStyle", []string{"classic", "tabline", "atlas"}},
		{"sidebarStyle", []string{"classic", "reel", "mosaic"}},
		{"bottomNavbarStyle", []string{"dock", "split", "strip"}},
		{"detailScreenStyle", []string{"classic", "modern", "spotlight", "nouveau", "minimalist", "stage", "premiere", "quickLook", "frost", "marquee"}},
		{"homeRowsStyle", []string{"v1", "v2", "carousel"}},
		{"libraryStyle", []string{"classic", "modern", "docked"}},
		{"musicLibraryStyle", []string{"classic", "quickAccess", "immersive"}},
		{"bookLibraryStyle", []string{"classic", "readingRoom", "bookstore"}},
		{"calendarStyle", []string{"agenda", "countdown"}},
		{"mediaBarMode", []string{"moonfin", "makd", "bookshelf", "gallery", "banner", "aya", "off"}},
		{"homeBackdropStyle", []string{"off", "fullScreen", "corner", "top"}},
		{"posterSize", []string{"small", "medium", "large", "extraLarge"}},
	}
	layoutFlags = []string{"detailsBackdropEnabled", "detailExpandedTabs", "mediaBarRowPeek"}
	layoutBlurs = []string{"detailsScreenBlur", "browsingBlur"}

	scrims = []string{"flat", "bottom", "start", "none"}
	// The blocks a theme can place on each screen, from the apps' catalogs. An
	// app drops a tree with a block it doesn't know, so a new block needs a
	// newer app.
	screenCatalogs = []screenCatalog{
		{
			name: "details", root: "column",
			ids:       []string{"backdrop", "poster", "title", "info", "overview", "actions", "tracks", "facts", "episodes", "collection", "cast", "extras", "chapters", "collections", "similar", "reviews", "seerrFacts", "seerrTags", "streaming", "seerrCollection", "seerrRows"},
			focusable: []string{"overview", "actions", "tracks", "facts", "episodes", "collection", "cast", "extras", "chapters", "collections", "similar", "reviews", "seerrFacts", "seerrTags", "streaming", "seerrCollection", "seerrRows"},
			required:  []string{"actions"},
			options:   []blockOption{{"backdrop", "scrim", scrims}, {"backdrop", "position", treeAligns}},
		},
		{
			name: "person", root: "column",
			ids:       []string{"backdrop", "poster", "title", "info", "overview", "actions", "filmography", "appearances", "crew"},
			focusable: []string{"overview", "actions", "filmography", "appearances", "crew"},
			options:   []blockOption{{"backdrop", "scrim", scrims}, {"backdrop", "position", treeAligns}},
		},
		{
			name: "mediaBar", root: "overlay",
			ids:      []string{"backdrop", "logo", "release", "info", "ratings", "overview", "buttons", "dots", "arrows"},
			required: []string{"logo"},
			looks:    []string{"moonfin", "makd", "aya", "banner"},
			options: []blockOption{
				{"backdrop", "scrim", scrims},
				{"backdrop", "image", []string{"backdrop", "thumb", "banner"}},
				{"backdrop", "position", treeAligns},
				{"dots", "style", []string{"dots", "bars"}},
				{"arrows", "style", []string{"edges", "pair"}},
			},
		},
	}
	containerTypes = []string{"column", "row", "grid", "rail", "overlay"}
	treeGaps       = []string{"none", "small", "medium", "large"}
	treeAligns     = []string{"topStart", "top", "topEnd", "start", "center", "end", "bottomStart", "bottom", "bottomEnd"}
	treeSurfaces   = []string{"none", "card"}
)

const (
	treeMaxDepth    = 6
	treeMaxChildren = 24
	treeMaxNodes    = 64
)

type screenCatalog struct {
	name, root               string
	ids, focusable, required []string
	options                  []blockOption
	looks                    []string
}

type blockOption struct {
	block, key string
	values     []string
}

// IsReserved reports whether id belongs to one of the apps' built-in themes,
// which no uploaded theme may use.
func IsReserved(id string) bool { return slices.Contains(reservedIDs, id) }

// MaxBytes is the largest theme file the servers take.
const MaxBytes = 256 << 10

// JSONBody is the theme without its UTF-8 BOM, for parsing it and for sending it
// to the apps. The stored file keeps the BOM.
func JSONBody(raw []byte) []byte {
	return bytes.TrimPrefix(raw, []byte("\ufeff"))
}

// ValidateBytes checks a theme file the way the upload route takes it: the
// size limit first, then the JSON, then Validate.
func ValidateBytes(raw []byte) (id, displayName string, errs, warns []string) {
	if len(raw) > MaxBytes {
		return "", "", []string{fmt.Sprintf("Theme JSON exceeds max size (%d bytes).", MaxBytes)}, nil
	}
	raw = JSONBody(raw)
	if !utf8.Valid(raw) || !json.Valid(raw) {
		return "", "", []string{"Invalid JSON body."}, nil
	}
	var theme M
	if json.Unmarshal(raw, &theme) != nil || theme == nil {
		return "", "", []string{"Theme payload must be a JSON object."}, nil
	}
	return Validate(theme)
}

type checker struct{ errs []string }

func (c *checker) add(format string, args ...any) {
	c.errs = append(c.errs, fmt.Sprintf(format, args...))
}

// Validate checks a theme and returns its id and display name, or the
// problems found. Warnings never refuse a theme, and come only for one with no
// errors.
func Validate(theme M) (id, displayName string, errs, warns []string) {
	c := &checker{}
	if v, ok := theme["schemaVersion"]; ok {
		n, isNum := v.(float64)
		switch {
		case !isNum || n != math.Trunc(n) || n < math.MinInt32 || n > math.MaxInt32:
			c.add("schemaVersion must be an integer.")
		case n != 1 && n != 2:
			c.add("schemaVersion must be 1 or 2.")
		}
	}

	id = c.requiredString(theme, "id")
	switch {
	case id != "" && !idPattern.MatchString(id):
		c.add("id must match ^[a-z0-9_-]{2,40}$.")
	case IsReserved(id):
		c.add("id conflicts with a protected built-in theme.")
	}
	displayName = strings.TrimSpace(c.requiredString(theme, "displayName"))
	if hasScriptTag(displayName) {
		c.add("displayName cannot contain script tags.")
	}
	c.optionalString(theme, "description")
	if d, ok := theme["description"].(string); ok && hasScriptTag(d) {
		c.add("description cannot contain script tags.")
	}
	c.optionalString(theme, "author")
	if a, ok := theme["author"].(string); ok {
		// Counted in UTF-16 units, as the editor and the other validators count it.
		if len(utf16.Encode([]rune(a))) > 80 {
			c.add("author must be at most 80 characters.")
		}
		if hasScriptTag(a) {
			c.add("author cannot contain script tags.")
		}
	}
	c.optionalString(theme, "fontFamily")
	c.optionalString(theme, "bodyFontFamily")
	for _, k := range optionalFlags {
		c.optionalBool(theme, k, k)
	}
	c.optionalEnum(theme, "navSurface", "navSurface", navSurfaces)
	if card := c.optionalObject(theme, "card", "card"); card != nil {
		if v, ok := card["focusScale"]; ok {
			c.number(v, "card.focusScale", 1, 1.15)
		}
		c.optionalEnum(card, "focusEffect", "card.focusEffect", focusEffects)
	}
	if layout := c.optionalObject(theme, "layout", "layout"); layout != nil {
		c.layout(layout)
	}
	if screens := c.optionalObject(theme, "screens", "screens"); screens != nil {
		c.screens(screens)
	}

	if colors := c.requiredObject(theme, "colors"); colors != nil {
		for _, k := range requiredColors {
			c.requiredColor(colors, k, "colors."+k)
		}
		for _, k := range optionalColors {
			c.optionalColor(colors, k, "colors."+k)
		}
	}
	if semantic := c.requiredObject(theme, "semantic"); semantic != nil {
		for _, k := range requiredSemantic {
			c.requiredColor(semantic, k, "semantic."+k)
		}
		c.optionalColor(semantic, "statusError", "semantic.statusError")
	}
	if book := c.requiredObject(theme, "book"); book != nil {
		for _, k := range requiredBookColors {
			c.requiredColor(book, k, "book."+k)
		}
		switch palette, ok := book["placeholderPalette"]; {
		case !ok:
			c.add("book.placeholderPalette is required.")
		default:
			list, isList := palette.([]any)
			if !isList {
				c.add("book.placeholderPalette must be an array.")
				break
			}
			if len(list) < 1 || len(list) > 16 {
				c.add("book.placeholderPalette must contain 1 to 16 colors.")
			}
			for i, v := range list {
				c.color(v, fmt.Sprintf("book.placeholderPalette[%d]", i))
			}
		}
	}
	if borders := c.requiredObject(theme, "borders"); borders != nil {
		for _, k := range []string{"cardBorder", "chipBorder", "focusBorder"} {
			c.requiredBorder(borders, k, "borders."+k)
		}
		c.radius(borders, "cardRadius", "borders.cardRadius")
		c.radius(borders, "chipRadius", "borders.chipRadius")
		c.requiredColor(borders, "chipBackground", "borders.chipBackground")
		if nav, ok := borders["navBorder"]; ok && nav != nil {
			if obj, isObj := nav.(M); isObj {
				c.border(obj, "borders.navBorder")
			} else {
				c.add("borders.navBorder must be an object when provided.")
			}
		}
		if glow, ok := borders["focusGlow"]; ok {
			c.shadows(glow, "borders.focusGlow", true)
		} else {
			c.add("borders.focusGlow is required.")
		}
	}
	if glow, ok := theme["textGlow"]; ok {
		c.shadows(glow, "textGlow", false)
	}
	if cycle, ok := theme["navColorCycle"]; ok {
		list, isList := cycle.([]any)
		if !isList {
			c.add("navColorCycle must be an array when provided.")
		} else {
			if len(list) > 16 {
				c.add("navColorCycle must contain at most 16 colors.")
			}
			for i, v := range list {
				c.color(v, fmt.Sprintf("navColorCycle[%d]", i))
			}
		}
	}
	if len(c.errs) > 0 {
		return id, displayName, c.errs, nil
	}
	return id, displayName, nil, warnings(theme)
}

// layout skips unknown scopes and keys, so a newer app can add them without
// breaking older servers.
func (c *checker) layout(layout M) {
	for _, scope := range layoutScopes {
		s := c.optionalObject(layout, scope, "layout."+scope)
		if s == nil {
			continue
		}
		prefix := "layout." + scope + "."
		for _, kv := range layoutValues {
			c.optionalEnum(s, kv.key, prefix+kv.key, kv.values)
		}
		for _, k := range layoutFlags {
			c.optionalBool(s, k, prefix+k)
		}
		for _, k := range layoutBlurs {
			if v, ok := s[k]; ok && !blurValue(v) {
				c.add("%s must be a whole number from 0 to 25.", prefix+k)
			}
		}
	}
}

// screens checks each known screen's trees. Unknown screens and scopes pass,
// like layout's.
func (c *checker) screens(screens M) {
	for _, s := range screenCatalogs {
		trees := c.optionalObject(screens, s.name, "screens."+s.name)
		if trees == nil {
			continue
		}
		for _, scope := range layoutScopes {
			if tree, ok := trees[scope]; ok {
				c.tree(tree, s, "screens."+s.name+"."+scope)
			}
		}
	}
}

// tree checks one layout tree the way parseScreenLayout in Moonfin's
// lib/ui/layout_tree/screen_layout.dart reads it, with the same errors.
func (c *checker) tree(raw any, s screenCatalog, where string) {
	seen := map[string]bool{}
	nodes := 0
	number := func(n M, key string, lo, hi float64, whole bool, at string) {
		v, ok := n[key]
		if !ok {
			return
		}
		if f, isNum := v.(float64); !isNum || f < lo || f > hi || whole && f != math.Trunc(f) {
			kind := "number"
			if whole {
				kind = "whole number"
			}
			c.add("%s.%s must be a %s from %v to %v.", at, key, kind, lo, hi)
		}
	}
	// read reports whether a node takes focus or holds a block that does, and
	// its container type, empty for a block. ok is false for a node it refused.
	var read func(raw any, at string, depth int, inRail bool) (typ string, focus, ok bool)
	read = func(raw any, at string, depth int, inRail bool) (string, bool, bool) {
		if nodes++; nodes > treeMaxNodes {
			if nodes == treeMaxNodes+1 {
				c.add("%s has more than %d nodes.", where, treeMaxNodes)
			}
			return "", false, false
		}
		if depth > treeMaxDepth {
			c.add("%s is nested deeper than %d levels.", at, treeMaxDepth)
			return "", false, false
		}
		n, isObj := raw.(M)
		if id, isStr := raw.(string); isStr {
			n, isObj = M{"block": id}, true
		}
		if !isObj {
			c.add("%s must be a block id or an object.", at)
			return "", false, false
		}
		number(n, "flex", 1, 12, true, at)
		c.optionalEnum(n, "align", at+".align", treeAligns)
		if _, set := n["look"]; set {
			if depth != 1 || s.looks == nil {
				c.add("%s.look only applies to the top box of a media bar tree.", at)
			} else {
				c.optionalEnum(n, "look", at+".look", s.looks)
			}
		}

		if block, isBlock := n["block"]; isBlock {
			if _, hasType := n["type"]; hasType {
				c.add("%s has both a block and a type.", at)
				return "", false, false
			}
			id, _ := block.(string)
			if !slices.Contains(s.ids, id) {
				if block == nil {
					block = "null"
				}
				c.add("%s.block \"%v\" is not a block this screen has.", at, block)
				return "", false, false
			}
			if seen[id] {
				c.add("%s.block \"%s\" is placed more than once.", at, id)
				return "", false, false
			}
			seen[id] = true
			checked := map[string]bool{}
			for _, o := range s.options {
				if _, set := n[o.key]; !set || checked[o.key] {
					continue
				}
				checked[o.key] = true
				var owners, own []string
				for _, p := range s.options {
					if p.key == o.key {
						owners = append(owners, p.block)
						if p.block == id {
							own = p.values
						}
					}
				}
				if own == nil {
					c.add("%s.%s only applies to %s.", at, o.key, strings.Join(owners, ", "))
				} else {
					c.optionalEnum(n, o.key, at+"."+o.key, own)
				}
			}
			return "", slices.Contains(s.focusable, id), true
		}

		typ, _ := n["type"].(string)
		if !slices.Contains(containerTypes, typ) {
			c.add("%s.type must be one of %s.", at, strings.Join(containerTypes, ", "))
			return "", false, false
		}
		if typ == "rail" && inRail {
			c.add("%s is a rail inside a rail.", at)
			return "", false, false
		}
		for _, only := range [][2]string{{"columns", "grid"}, {"itemWidth", "rail"}, {"height", "overlay"}} {
			if _, set := n[only[0]]; set && typ != only[1] {
				c.add("%s.%s only applies to a %s.", at, only[0], only[1])
			}
		}
		c.optionalEnum(n, "gap", at+".gap", treeGaps)
		switch typ {
		case "grid":
			number(n, "columns", 2, 6, true, at)
		case "rail":
			number(n, "itemWidth", 0.15, 1, false, at)
		case "overlay":
			number(n, "height", 0.2, 1, false, at)
		}
		c.optionalEnum(n, "surface", at+".surface", treeSurfaces)
		children, _ := n["children"].([]any)
		if len(children) == 0 {
			c.add("%s.children must be a list with at least one node.", at)
			return "", false, false
		}
		if len(children) > treeMaxChildren {
			c.add("%s.children has more than %d nodes.", at, treeMaxChildren)
			return "", false, false
		}
		holders := 0
		for i, child := range children {
			if _, f, ok := read(child, fmt.Sprintf("%s.children[%d]", at, i), depth+1, inRail || typ == "rail"); ok && f {
				holders++
			}
		}
		if typ == "overlay" && holders > 1 {
			c.add("%s holds more than one part that takes focus.", at)
		}
		return typ, holders > 0, true
	}

	switch typ, _, ok := read(raw, where, 1, false); {
	case ok && typ == "":
		c.add("%s must be a %s.", where, s.root)
	case ok && typ != s.root:
		c.add("%s.type must be %s at the top of a tree.", where, s.root)
	}
	for _, id := range s.required {
		if !seen[id] {
			c.add("%s has no \"%s\" block.", where, id)
		}
	}
}

// blurValue takes a whole number from 0 to 25, as a number or a string.
func blurValue(v any) bool {
	switch t := v.(type) {
	case float64:
		return t >= 0 && t <= 25 && t == math.Trunc(t)
	case string:
		n, _ := strconv.Atoi(t)
		return blurText.MatchString(t) && n <= 25
	}
	return false
}

type rgba [4]float64

// parseColor reads #RRGGBB or #AARRGGBB into channels from 0 to 1.
func parseColor(hex string) rgba {
	h := hex[1:]
	ch := func(i int) float64 {
		n, _ := strconv.ParseUint(h[i:i+2], 16, 8)
		return float64(n) / 255
	}
	if len(h) == 6 {
		return rgba{ch(0), ch(2), ch(4), 1}
	}
	return rgba{ch(2), ch(4), ch(6), ch(0)}
}

func composite(fg, bg rgba) rgba {
	a := fg[3]
	return rgba{fg[0]*a + bg[0]*(1-a), fg[1]*a + bg[1]*(1-a), fg[2]*a + bg[2]*(1-a), 1}
}

func luminance(c rgba) float64 {
	lin := func(v float64) float64 {
		if v <= 0.04045 {
			return v / 12.92
		}
		return math.Pow((v+0.055)/1.055, 2.4)
	}
	return 0.2126*lin(c[0]) + 0.7152*lin(c[1]) + 0.0722*lin(c[2])
}

func contrast(a, b rgba) float64 {
	la, lb := luminance(a), luminance(b)
	return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)
}

// warnings are the ones SCHEMA.md lists, for a theme Validate accepted.
func warnings(theme M) []string {
	out := []string{}
	colors := theme["colors"].(M)
	col := func(k string) string { return colors[k].(string) }
	bg := composite(parseColor(col("background")), rgba{0, 0, 0, 1})
	focus := theme["borders"].(M)["focusBorder"].(M)["color"].(string)
	for _, p := range []struct {
		text, textColor, fill, fillColor string
		min                              float64
	}{
		{"colors.onBackground", col("onBackground"), "colors.background", col("background"), 4.5},
		{"colors.onSurface", col("onSurface"), "colors.surface", col("surface"), 4.5},
		{"colors.onAccent", col("onAccent"), "colors.accent", col("accent"), 3},
		{"colors.onButtonNormal", col("onButtonNormal"), "colors.buttonNormal", col("buttonNormal"), 3},
		{"colors.onButtonFocused", col("onButtonFocused"), "colors.buttonFocused", col("buttonFocused"), 3},
		{"borders.focusBorder.color", focus, "colors.background", col("background"), 3},
	} {
		under := composite(parseColor(p.fillColor), bg)
		if ratio := contrast(composite(parseColor(p.textColor), under), under); ratio < p.min {
			out = append(out, fmt.Sprintf("%s on %s has a contrast of %.2f:1, below %s:1.",
				p.text, p.fill, ratio, strconv.FormatFloat(p.min, 'f', -1, 64)))
		}
	}
	if luminance(bg) > 0.5 {
		out = append(out, "Light backgrounds aren't supported yet. Parts of the apps would draw white text on them.")
	}
	for _, k := range []string{"fontFamily", "bodyFontFamily"} {
		if v, ok := theme[k]; ok {
			if s, _ := v.(string); !slices.Contains(fonts, s) {
				out = append(out, k+" should be one of "+strings.Join(fonts, ", ")+". Apps use their default font for any other name.")
			}
		}
	}
	return out
}

// ToVersion1 makes the copy of a theme that 3.1 apps get, as SCHEMA.md
// describes. Every key stays, so those apps keep the colors and skip what they
// don't know.
func ToVersion1(raw []byte) []byte {
	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.UseNumber()
	var theme M
	if dec.Decode(&theme) != nil || theme == nil {
		return raw
	}
	theme["schemaVersion"] = 1
	if s, _ := theme["navSurface"].(string); s == "transparent" || s == "glass" {
		if _, set := theme["transparentNavbarSurface"]; !set {
			theme["transparentNavbarSurface"] = true
		}
	}
	out, err := json.Marshal(theme)
	if err != nil {
		return raw
	}
	return out
}

func (c *checker) optionalBool(owner M, key, path string) {
	if v, ok := owner[key]; ok {
		if _, isBool := v.(bool); !isBool {
			c.add("%s must be true or false.", path)
		}
	}
}

func (c *checker) optionalEnum(owner M, key, path string, values []string) {
	if v, ok := owner[key]; ok {
		if s, isStr := v.(string); !isStr || !slices.Contains(values, s) {
			c.add("%s must be one of %s.", path, strings.Join(values, ", "))
		}
	}
}

func (c *checker) optionalObject(owner M, key, path string) M {
	v, ok := owner[key]
	if !ok {
		return nil
	}
	obj, isObj := v.(M)
	if !isObj {
		c.add("%s must be an object.", path)
		return nil
	}
	return obj
}

func (c *checker) shadows(v any, path string, allowSpread bool) {
	list, ok := v.([]any)
	if !ok {
		c.add("%s must be an array.", path)
		return
	}
	if len(list) > 8 {
		c.add("%s must contain at most 8 entries.", path)
	}
	for i, e := range list {
		p := fmt.Sprintf("%s[%d]", path, i)
		entry, ok := e.(M)
		if !ok {
			c.add("%s must be an object.", p)
			continue
		}
		if col, ok := entry["color"]; ok {
			c.color(col, p+".color")
		} else {
			c.add("%s.color is required.", p)
		}
		c.requiredNumber(entry, "blurRadius", p+".blurRadius", 0, 64)
		c.requiredNumber(entry, "offsetX", p+".offsetX", -500, 500)
		c.requiredNumber(entry, "offsetY", p+".offsetY", -500, 500)
		spread, has := entry["spreadRadius"]
		switch {
		case has && !allowSpread:
			if n, isNum := spread.(float64); !isNum || n != 0 {
				c.add("%s.spreadRadius must be 0 for textGlow.", p)
			}
		case has:
			c.number(spread, p+".spreadRadius", -32, 32)
		case allowSpread:
			c.add("%s.spreadRadius is required.", p)
		}
	}
}

func (c *checker) requiredBorder(owner M, key, path string) {
	v, ok := owner[key]
	if !ok {
		c.add("%s is required.", path)
		return
	}
	obj, ok := v.(M)
	if !ok {
		c.add("%s must be an object.", path)
		return
	}
	c.border(obj, path)
}

func (c *checker) border(obj M, path string) {
	if col, ok := obj["color"]; ok {
		c.color(col, path+".color")
	} else {
		c.add("%s.color is required.", path)
	}
	c.requiredNumber(obj, "width", path+".width", 0, 16)
}

func (c *checker) radius(owner M, key, path string) {
	v, ok := owner[key]
	if !ok {
		c.add("%s is required.", path)
		return
	}
	if _, isNum := v.(float64); isNum {
		c.number(v, path, 0, 9999)
		return
	}
	corners, ok := v.(M)
	if !ok {
		c.add("%s must be a number or corner object.", path)
		return
	}
	for _, k := range radiusCorners {
		c.requiredNumber(corners, k, path+"."+k, 0, 9999)
	}
}

func (c *checker) requiredNumber(owner M, key, path string, lo, hi float64) {
	v, ok := owner[key]
	if !ok {
		c.add("%s is required.", path)
		return
	}
	c.number(v, path, lo, hi)
}

func (c *checker) number(v any, path string, lo, hi float64) {
	n, ok := v.(float64)
	if !ok {
		c.add("%s must be a number.", path)
		return
	}
	if n < lo || n > hi {
		c.add("%s must be between %s and %s.", path, strconv.FormatFloat(lo, 'f', -1, 64), strconv.FormatFloat(hi, 'f', -1, 64))
	}
}

func (c *checker) requiredColor(owner M, key, path string) {
	v, ok := owner[key]
	if !ok {
		c.add("%s is required.", path)
		return
	}
	c.color(v, path)
}

func (c *checker) optionalColor(owner M, key, path string) {
	if v, ok := owner[key]; ok {
		c.color(v, path)
	}
}

func (c *checker) color(v any, path string) {
	s, ok := v.(string)
	if !ok {
		c.add("%s must be a string color (#RRGGBB or #AARRGGBB).", path)
		return
	}
	if !colorPattern.MatchString(s) {
		c.add("%s must be a valid color (#RRGGBB or #AARRGGBB).", path)
	}
}

func (c *checker) optionalString(owner M, key string) {
	if v, ok := owner[key]; ok {
		if _, isStr := v.(string); !isStr {
			c.add("%s must be a string.", key)
		}
	}
}

func (c *checker) requiredString(owner M, key string) string {
	v, ok := owner[key]
	if !ok {
		c.add("%s is required.", key)
		return ""
	}
	s, ok := v.(string)
	if !ok {
		c.add("%s must be a string.", key)
		return ""
	}
	if strings.TrimSpace(s) == "" {
		c.add("%s cannot be empty.", key)
		return ""
	}
	return s
}

func (c *checker) requiredObject(owner M, key string) M {
	v, ok := owner[key]
	if !ok {
		c.add("%s is required.", key)
		return nil
	}
	obj, ok := v.(M)
	if !ok {
		c.add("%s must be an object.", key)
		return nil
	}
	return obj
}

func hasScriptTag(s string) bool {
	l := strings.ToLower(s)
	return strings.Contains(l, "<script") || strings.Contains(l, "</script")
}
