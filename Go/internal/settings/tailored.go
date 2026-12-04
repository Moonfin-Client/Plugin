package settings

import (
	"encoding/json"
	"slices"
)

// TailoredKey holds, per profile, the settings an admin gave this user that
// differ from everyone's default. Applying the defaults leaves them alone,
// and the user can still change them.
const TailoredKey = "tailoredSettings"

// Tailored lists one profile's tailored settings.
func Tailored(env M, profile string) []string {
	all, _ := env[TailoredKey].(M)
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

// MarkTailored marks key tailored in one profile, or clears the mark.
func MarkTailored(env M, profile, key string, on bool) {
	list := Tailored(env, profile)
	has := slices.Contains(list, key)
	if on == has {
		return
	}
	if on {
		list = append(list, key)
	} else {
		list = slices.DeleteFunc(list, func(k string) bool { return k == key })
	}
	all, _ := env[TailoredKey].(M)
	if all == nil {
		all = M{}
		env[TailoredKey] = all
	}
	if len(list) == 0 {
		delete(all, profile)
		if len(all) == 0 {
			delete(env, TailoredKey)
		}
		return
	}
	stored := make([]any, len(list))
	for i, k := range list {
		stored[i] = k
	}
	all[profile] = stored
}

// PruneTailored drops the marks whose profile no longer holds that setting, as
// after an app saved its whole file without it.
func PruneTailored(env M) {
	all, _ := env[TailoredKey].(M)
	for profile := range all {
		layer, _ := env[profile].(M)
		for _, key := range Tailored(env, profile) {
			if layer[key] == nil {
				MarkTailored(env, profile, key, false)
			}
		}
	}
}

// SameValue compares two setting values the way they're stored.
func SameValue(a, b any) bool {
	ja, _ := json.Marshal(a)
	jb, _ := json.Marshal(b)
	return string(ja) == string(jb)
}
