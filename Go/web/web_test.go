package web

import (
	"bytes"
	"fmt"
	"os"
	"regexp"
	"strings"
	"testing"
)

func TestConfigPageIsJellyfins(t *testing.T) {
	want, err := os.ReadFile("../../Jellyfin/backend/Pages/configPage.html")
	if err != nil {
		t.Skip("the Jellyfin page isn't in this checkout:", err)
	}
	got, _ := Files.ReadFile("configPage.html")
	if !bytes.Equal(got, want) {
		t.Error("configPage.html differs from Jellyfin/backend/Pages/configPage.html, copy it over again")
	}
}

// Browsers draw an option outside a select as plain text, so a half deleted
// field shows up as loose words on the page.
func TestConfigPagesHaveNoLooseOptions(t *testing.T) {
	inPlace := regexp.MustCompile(`(?s)<script.*?</script>|<select.*?</select>|<datalist.*?</datalist>`)
	loose := regexp.MustCompile(`<option[^\n]*|</select>`)
	for _, path := range []string{"configPage.html", "../../Emby/Emby.Plugins.Moonfin/Pages/configPage.html"} {
		page, err := os.ReadFile(path)
		if err != nil {
			t.Log("not in this checkout:", err)
			continue
		}
		for _, m := range loose.FindAll(inPlace.ReplaceAll(page, nil), -1) {
			t.Errorf("%s: %s is outside a select", path, m)
		}
	}
}

// host.js skips a name it can't find on the page without a word, so a renamed
// section or field would come back unnoticed.
func TestHostScriptNamesExist(t *testing.T) {
	page, _ := Files.ReadFile("configPage.html")
	script, _ := Files.ReadFile("host.js")

	const list, object = `: \[(.*?)\]`, `: \{(.*?)\n {12}\}`
	for _, c := range []struct{ key, block, name, onPage string }{
		{"hidden", list, `'([^']+)'`, `sectionTitle">%s<`},
		{"hiddenFields", list, `'([^']+)'`, `id="%s"`},
		{"hiddenRows", list, `'([^']+)'`, `type: '%s'`},
		{"hiddenRowTabs", list, `'([^']+)'`, `{ id: '%s', label:`},
		{"unsupported", object, `(?m)^ {16}'([^']+)':`, `sectionTitle">%s<`},
		{"fieldNotes", object, `(?m)^ {16}(\w+):`, `id="%s"`},
	} {
		blocks := regexp.MustCompile(`(?s)\b`+c.key+c.block).FindAllSubmatch(script, -1)
		if len(blocks) == 0 {
			t.Errorf("no %s in host.js", c.key)
		}
		for _, block := range blocks {
			for _, m := range regexp.MustCompile(c.name).FindAllSubmatch(block[1], -1) {
				want := fmt.Sprintf(c.onPage, strings.ReplaceAll(string(m[1]), "&", "&amp;"))
				if !bytes.Contains(page, []byte(want)) {
					t.Errorf("%s: the page has no %s", c.key, want)
				}
			}
		}
	}
}
