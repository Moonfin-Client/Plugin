// Package web holds the Moonbase admin page and the files it loads.
//
// configPage.html is an unedited copy of Jellyfin/backend/Pages/configPage.html,
// refreshed by hand. host.js stands in for the Jellyfin dashboard pieces the page
// calls, so the copy never needs editing.
package web

import "embed"

//go:embed configPage.html host.js host.css icon.png fonts/*.woff2
var Files embed.FS

// Moonfin is Moonfin Web, copied in from the Jellyfin plugin's bundle by
// make web-bundle. Without it the folder holds only a placeholder and
// Moonbase serves no web app.
//
//go:embed all:moonfin
var Moonfin embed.FS

// Avatars is the avatar pack from shared/Avatars, copied in by make avatars
// since Go can't embed files from outside its module. Without it the folder
// holds only a placeholder and Moonbase serves no avatars.
//
//go:embed all:avatars
var Avatars embed.FS
