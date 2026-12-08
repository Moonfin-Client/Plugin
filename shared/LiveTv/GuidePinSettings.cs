using System;
using System.Collections.Generic;
using System.Linq;
#if MOONFIN_EMBY
using Emby.Plugins.Moonfin;
using Emby.Plugins.Moonfin.Models;
#else
using Moonfin.Server;
using Moonfin.Server.Models;
#endif

namespace Moonfin.LiveTv;

/// <summary>Guide pin operations for the C# ports' settings models.</summary>
internal static class GuidePinSettings
{
    // Administrator guide shortcuts are global; device defaults never add pins.
    internal static List<string> AdminPins(PluginConfiguration? config) =>
        GuidePinRules.ValidDistinctPins(config?.DefaultUserSettings?.LiveTvSavedFilters);

    internal static List<string>? Resolve(MoonfinUserSettings settings, PluginConfiguration? config)
    {
        var personal = settings.Global?.LiveTvSavedFilters;
        var exclusions = settings.LiveTvSavedFilterExclusions;
        return config?.DefaultUserSettings?.LiveTvSavedFilters == null && personal == null && exclusions == null
            ? null
            : GuidePinRules.EffectivePins(AdminPins(config), exclusions, personal);
    }

    internal static bool PrepareProfileSave(MoonfinUserSettings settings, MoonfinSettingsProfile profile, bool mergeAdminPins)
    {
        // Explicit Merge restores managed pins without making them personal.
        var managedPins = mergeAdminPins ? profile.LiveTvSavedFilters : null;
        if (managedPins != null) settings.LiveTvSavedFilterExclusions?.RemoveAll(managedPins.Contains);
        profile.LiveTvSavedFilters = null;
        return managedPins != null;
    }

    /// <summary>Preserve shared pins during ordinary saves. An explicit copy replaces them.</summary>
    internal static void Restore(MoonfinUserSettings settings, List<string>? stored, MoonfinUserSettings? source = null)
    {
        if (stored != null || source != null) settings.Global ??= new MoonfinSettingsProfile();
        if (settings.Global != null)
            settings.Global.LiveTvSavedFilters = source == null
                ? stored?.ToList()
                : source.Global?.LiveTvSavedFilters?.ToList() ?? [];
        if (source != null) settings.LiveTvSavedFilterExclusions = source.LiveTvSavedFilterExclusions?.ToList();
        if (settings.Tv != null) settings.Tv.LiveTvSavedFilters = null;
        if (settings.Mobile != null) settings.Mobile.LiveTvSavedFilters = null;
        if (settings.Desktop != null) settings.Desktop.LiveTvSavedFilters = null;
    }

    /// <summary>Apply a pin operation while holding the settings-file lock.</summary>
    internal static List<string>? ApplyChange(MoonfinUserSettings settings, LiveTvSavedFilterChange? change, List<string> defaults)
    {
        if (change == null) return null;
        if (!change.IsValid()) throw new ArgumentException("Invalid saved guide filter change", nameof(change));
        var updated = GuidePinRules.Apply(change.Action!, change.Filter, change.Filters, defaults,
            settings.Global?.LiveTvSavedFilters, settings.LiveTvSavedFilterExclusions);
        if (updated is { } pins)
        {
            (settings.Global ??= new MoonfinSettingsProfile()).LiveTvSavedFilters = pins.Personal;
            settings.LiveTvSavedFilterExclusions = pins.Exclusions;
        }
        return GuidePinRules.EffectivePins(defaults, settings.LiveTvSavedFilterExclusions, settings.Global?.LiveTvSavedFilters);
    }
}
