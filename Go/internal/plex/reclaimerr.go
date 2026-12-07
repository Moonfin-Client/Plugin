package plex

import (
	"context"

	"github.com/Moonfin-Client/Plugin/Go/internal/api"
)

// ReclaimerrMatch maps Reclaimerr leaving-soon entries to ratingKeys in the
// caller's Plex libraries by direct Plex ratingKey first, then by tmdb/tvdb/imdb
// GUIDs.
func (c *Companion) ReclaimerrMatch(ctx context.Context, caller api.Identity, queries []api.ReclaimerrLookup) ([]string, error) {
	out := make([]string, len(queries))
	if len(queries) == 0 {
		return out, nil
	}

	needMovies, needShows := false, false
	wantedDirect := map[string]bool{}
	wantedMovieGUID := map[string]bool{}
	wantedShowGUID := map[string]bool{}

	for _, q := range queries {
		for _, id := range q.ServerItemIDs {
			wantedDirect[id] = true
		}
		if q.Series {
			needShows = true
			for _, g := range reclaimerrGUIDs(q) {
				wantedShowGUID[g] = true
			}
		} else {
			needMovies = true
			for _, g := range reclaimerrGUIDs(q) {
				wantedMovieGUID[g] = true
			}
		}
	}

	sections, err := c.sections(ctx, caller.Token)
	if err != nil {
		return nil, err
	}

	movieKeys := map[string]bool{}
	showKeys := map[string]bool{}
	movieByGUID := map[string]string{}
	showByGUID := map[string]string{}

	for _, s := range sections {
		var itemType string
		isShow := false
		if s.Type == "movie" && needMovies {
			itemType = "1"
		} else if s.Type == "show" && needShows {
			itemType = "2"
			isShow = true
		} else {
			continue
		}

		items, err := c.sectionItems(ctx, caller.Token, s.Key, itemType, true)
		if err != nil {
			return nil, err
		}
		for _, it := range items {
			if wantedDirect[it.RatingKey] {
				if isShow {
					showKeys[it.RatingKey] = true
				} else {
					movieKeys[it.RatingKey] = true
				}
			}
			for _, g := range it.GUID {
				if isShow {
					if wantedShowGUID[g.ID] && showByGUID[g.ID] == "" {
						showByGUID[g.ID] = it.RatingKey
					}
				} else {
					if wantedMovieGUID[g.ID] && movieByGUID[g.ID] == "" {
						movieByGUID[g.ID] = it.RatingKey
					}
				}
			}
		}
	}

	for i, q := range queries {
		for _, id := range q.ServerItemIDs {
			if q.Series && showKeys[id] {
				out[i] = id
				break
			}
			if !q.Series && movieKeys[id] {
				out[i] = id
				break
			}
		}
		if out[i] != "" {
			continue
		}
		byGUID := movieByGUID
		if q.Series {
			byGUID = showByGUID
		}
		for _, g := range reclaimerrGUIDs(q) {
			if key := byGUID[g]; key != "" {
				out[i] = key
				break
			}
		}
	}

	return out, nil
}

func reclaimerrGUIDs(q api.ReclaimerrLookup) []string {
	var out []string
	for _, g := range [][2]string{{"tmdb://", q.TmdbID}, {"tvdb://", q.TvdbID}, {"imdb://", q.ImdbID}} {
		if g[1] != "" {
			if g[0] == "tvdb://" && !q.Series {
				continue
			}
			out = append(out, g[0]+g[1])
		}
	}
	return out
}
