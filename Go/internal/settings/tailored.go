package settings

import (
	"encoding/json"
	"maps"
	"slices"
	"time"
)

// TailoredKey holds, per profile, the settings an admin gave this user that
// differ from everyone's default. Applying the defaults leaves them alone,
// and the user can still change them.
const TailoredKey = "tailoredSettings"

// SaveUserProfile merges an app's save and ends tailoring for the settings
// the user changed.
func SaveUserProfile(env M, name string, incoming M, clientID string, keys ServerKeys, now time.Time) M {
	changed := UserChanged(env, name, incoming)
	var globalBefore M
	if name == "global" && len(changed) > 0 {
		global, _ := env["global"].(M)
		globalBefore = maps.Clone(global)
	}
	env = SaveProfile(env, name, incoming, clientID, keys, now)
	TakeOver(env, name, changed, globalBefore)
	return env
}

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

// EffectiveTailored is what applying the defaults leaves alone in one
// profile: its own tailored settings, those tailored for all devices where
// the device has no value of its own that differs, and the whole home layout
// when any part of it is tailored, since it only moves as a whole.
func EffectiveTailored(env M, profile string) []string {
	keys := Tailored(env, profile)
	if profile != "global" {
		layer, _ := env[profile].(M)
		global, _ := env["global"].(M)
		own := func(k string) bool { return layer[k] != nil && !SameValue(layer[k], global[k]) }
		ownLayout := own("homeSections") || own("homeRowOrder")
		for _, k := range Tailored(env, "global") {
			if !slices.Contains(keys, k) && !own(k) && !(ownLayout && slices.Contains(layoutKeys, k)) {
				keys = append(keys, k)
			}
		}
	}
	return withLayout(keys)
}

// withLayout adds the rest of the home layout to keys that hold part of it.
func withLayout(keys []string) []string {
	if !slices.ContainsFunc(keys, func(k string) bool { return slices.Contains(layoutKeys, k) }) {
		return keys
	}
	for _, k := range layoutKeys {
		if !slices.Contains(keys, k) {
			keys = append(keys, k)
		}
	}
	return keys
}

// UserChanged lists the tailored settings an app is changing on one profile:
// those it sends with a value other than the one that profile had, its own or
// else Global's.
func UserChanged(env M, profile string, incoming M) []string {
	layer, _ := env[profile].(M)
	global, _ := env["global"].(M)
	var out []string
	for _, k := range EffectiveTailored(env, profile) {
		had := layer[k]
		if had == nil {
			had = global[k]
		}
		if v, ok := incoming[k]; ok && v != nil && !SameValue(v, had) {
			out = append(out, k)
		}
	}
	return out
}

// TakeOver ends the tailoring of settings the user changed in an app: the
// user's newer choice wins. A device's new value differs from Global's, so a
// setting tailored for all devices stops covering it there and stays on the
// rest. A change to Global also drops the copies an All devices edit left in
// the device profiles (those still equal Global's old value), which would
// otherwise keep beating it there. A value tailored for one device alone stays.
func TakeOver(env M, profile string, keys []string, globalBefore M) {
	for _, k := range withLayout(keys) {
		MarkTailored(env, profile, k, false)
		if profile != "global" {
			continue
		}
		for _, p := range Profiles[1:] {
			layer, _ := env[p].(M)
			if !slices.Contains(Tailored(env, p), k) || layer == nil || !SameValue(layer[k], globalBefore[k]) {
				continue
			}
			delete(layer, k)
			MarkTailored(env, p, k, false)
		}
	}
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
