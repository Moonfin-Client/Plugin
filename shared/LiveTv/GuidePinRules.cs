using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace Moonfin.LiveTv;

/// <summary>Shared guide-shortcut rules for Jellyfin and Emby; storage stays backend-specific.</summary>
internal static class GuidePinRules
{
    internal const int MaxStoredKeys = 1000;

    private static bool ValidKey(string? key) =>
        key != null && key.Length <= 1024 &&
        ((key.StartsWith("group:", StringComparison.Ordinal) && key.Length > 6) ||
         (key.StartsWith("category:", StringComparison.Ordinal) && key.Length > 9));

    internal static bool ValidChange(string? action, string? filter, List<string>? filters) =>
        action switch
        {
            "add" or "remove" => ValidKey(filter),
            "initializeIfAbsent" => filters is { Count: <= MaxStoredKeys } && filters.All(ValidKey),
            _ => false,
        };

    internal static List<string> ValidDistinctPins(List<string>? pins) =>
        pins?.Where(ValidKey).Distinct().ToList() ?? new List<string>();

    internal static void ValidateAdminPins(List<string>? pins, params List<string>?[] devicePins)
    {
        VerifyXmlPins(pins);
        foreach (var profilePins in devicePins) VerifyXmlPins(profilePins);
        if (pins == null) return;
        if (pins.Any(pin => !ValidKey(pin)))
            throw new ArgumentException("Use a group or category guide shortcut key of up to 1,024 characters.");
        if (pins.Count > MaxStoredKeys && new HashSet<string>(pins, StringComparer.Ordinal).Count > MaxStoredKeys)
            throw new ArgumentException("Configure at most 1,000 shared guide pins.");
    }

    private static void VerifyXmlPins(List<string>? pins)
    {
        if (pins == null) return;
        foreach (var pin in pins)
        {
            if (pin == null) continue;
            try
            {
                XmlConvert.VerifyXmlChars(pin);
            }
            catch (XmlException ex)
            {
                throw new ArgumentException("Guide shortcut keys contain a character the server cannot save.", ex);
            }
        }
    }

    internal static List<string> EffectivePins(
        List<string> defaults, List<string>? exclusions, List<string>? personal)
    {
        var pins = new List<string>();
        foreach (var pin in defaults)
            if (exclusions?.Contains(pin) != true && !pins.Contains(pin)) pins.Add(pin);
        foreach (var pin in personal ?? new List<string>())
            if (ValidKey(pin) && !pins.Contains(pin)) pins.Add(pin);
        return pins;
    }

    // Null means an existing personal list won the one-time initialization race.
    internal static (List<string> Personal, List<string> Exclusions)? Apply(
        string action, string? filter, List<string>? filters, List<string>? defaults,
        List<string>? personal, List<string>? exclusions)
    {
        if (action == "initializeIfAbsent" && personal != null) return null;
        personal = ValidDistinctPins(personal);
        exclusions = ValidDistinctPins(exclusions);
        var previousTotal = personal.Count + exclusions.Count;
        if (action == "initializeIfAbsent")
        {
            foreach (var pin in filters!)
                if (!personal.Contains(pin)) personal.Add(pin);
            // A pre-plugin local list wins over today's defaults, not future ones.
            foreach (var pin in defaults ?? new List<string>())
                if (!personal.Contains(pin) && !exclusions.Contains(pin)) exclusions.Add(pin);
        }
        else if (action == "add")
        {
            if (!personal.Contains(filter!)) personal.Add(filter!);
            exclusions.RemoveAll(pin => pin == filter);
        }
        else
        {
            personal.RemoveAll(pin => pin == filter);
            if (defaults?.Contains(filter!) == true && !exclusions.Contains(filter!)) exclusions.Add(filter!);
        }
        var storedTotal = personal.Count + exclusions.Count;
        if (action == "initializeIfAbsent")
        {
            if (personal.Count > MaxStoredKeys || exclusions.Count > MaxStoredKeys)
                throw new GuidePinLimitException();
        }
        else if (storedTotal > MaxStoredKeys && storedTotal > previousTotal)
        {
            // Make room for the edit by removing only exclusions for former defaults.
            var active = new HashSet<string>(defaults ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var excess = storedTotal - Math.Max(MaxStoredKeys, previousTotal);
            exclusions.RemoveAll(pin =>
            {
                if (excess == 0 || active.Contains(pin)) return false;
                excess--;
                return true;
            });
            if (excess > 0) throw new GuidePinLimitException();
        }
        return (personal, exclusions);
    }
}

internal sealed class GuidePinLimitException : InvalidOperationException
{
    internal GuidePinLimitException() : base("A user can store at most 1,000 guide pins and exclusions in total.") { }
}
