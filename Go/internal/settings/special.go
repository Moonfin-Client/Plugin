package settings

import (
	"encoding/json"
	"slices"
)

// SpecialKey holds, per profile, the settings an admin gave this user that
// differ from everyone's default. Applying the defaults leaves them alone,
// and the user can still change them.
const SpecialKey = "specialSettings"

// Special lists one profile's special settings.
func Special(env M, profile string) []string {
	all, _ := env[SpecialKey].(M)
	var out []string
	if list, ok := all[profile].([]any); ok {
		for _, v := range list {
			if s, ok := v.(string); ok {
				out = append(out, s)
			}
		}
	}
	return out
}

// MarkSpecial marks key special in one profile, or clears the mark.
func MarkSpecial(env M, profile, key string, on bool) {
	list := Special(env, profile)
	has := slices.Contains(list, key)
	if on == has {
		return
	}
	if on {
		list = append(list, key)
	} else {
		list = slices.DeleteFunc(list, func(k string) bool { return k == key })
	}
	all, _ := env[SpecialKey].(M)
	if all == nil {
		all = M{}
		env[SpecialKey] = all
	}
	if len(list) == 0 {
		delete(all, profile)
		if len(all) == 0 {
			delete(env, SpecialKey)
		}
		return
	}
	stored := make([]any, len(list))
	for i, k := range list {
		stored[i] = k
	}
	all[profile] = stored
}

// SameValue compares two setting values the way they're stored.
func SameValue(a, b any) bool {
	ja, _ := json.Marshal(a)
	jb, _ := json.Marshal(b)
	return string(ja) == string(jb)
}
