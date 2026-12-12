using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Moonfin.Server.Models;

namespace Moonfin.Server.Services;

/// <summary>
/// Validates uploaded theme payloads against the cross-client schema contract.
/// </summary>
public sealed class MoonfinThemeValidator
{
    // \z rather than $, which would also match before a trailing newline.
    private static readonly Regex ThemeIdRegex = new("^[a-z0-9_-]{2,40}\\z", RegexOptions.Compiled);
    private static readonly Regex HexColorRegex = new("^#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})\\z", RegexOptions.Compiled);

    private static readonly string[] RequiredColorKeys =
    [
        "background", "onBackground", "surface", "onSurface", "surfaceVariant", "scrim",
        "accent", "onAccent", "buttonNormal", "buttonFocused", "buttonDisabled", "buttonActive",
        "onButtonNormal", "onButtonFocused", "onButtonDisabled", "inputBackground", "inputFocused",
        "inputBorder", "inputBorderFocused", "rangeTrack", "rangeProgress", "rangeThumb", "seekbarBuffered",
        "badgeBackground", "onBadge", "badgeUnplayed", "badgeWatched", "recordingActive", "recordingScheduled"
    ];

    private static readonly string[] RequiredSemanticKeys =
    [
        "statusAvailable", "statusRequested", "statusPending", "statusDownloading",
        "mediaTypeBadgeMovie", "mediaTypeBadgeShow"
    ];

    private static readonly string[] RequiredBookColorKeys =
    [
        "background", "accent", "mutedText", "primaryText", "sectionTitle", "divider",
        "placeholder", "shadow", "gradientTop", "gradientBottom", "inactiveChip"
    ];

    private static readonly string[] RadiusCornerKeys = ["topLeft", "topRight", "bottomLeft", "bottomRight"];

    // Optional fields the lists above don't cover. A wrong type still breaks theme
    // loading, and the flags go through a hard cast, so they throw rather than fall back.
    private static readonly string[] OptionalColorKeys = ["error", "card", "accentSecondary"];

    private static readonly string[] OptionalFlagKeys =
    [
        "transparentNavbarSurface", "isGlass", "isPixel", "accentTitles", "edgeGlow", "outlinePanels"
    ];

    private static readonly HashSet<string> ReservedThemeIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "moonfin",
        "neon_pulse",
        "glass",
        "8bit_hero"
    };

    private static readonly string[] Fonts = ["Roboto", "ArchivoNarrow", "NeonPulseDisplay", "NeonPulseBody", "EightBitHero"];

    private static readonly string[] NavSurfaces = ["solid", "translucent", "transparent", "glass"];

    private static readonly string[] FocusEffects = ["ring", "glow"];

    private static readonly string[] LayoutScopes = ["global", "tv", "mobile", "desktop"];

    private static readonly Dictionary<string, string[]> LayoutValues = new()
    {
        ["navbarPosition"] = ["top", "left", "bottom"],
        ["topNavbarStyle"] = ["classic", "tabline", "atlas"],
        ["sidebarStyle"] = ["classic", "reel", "mosaic"],
        ["bottomNavbarStyle"] = ["dock", "split", "strip"],
        ["detailScreenStyle"] = ["classic", "modern", "spotlight", "nouveau", "minimalist", "stage", "premiere", "quickLook", "frost", "marquee"],
        ["homeRowsStyle"] = ["v1", "v2", "carousel"],
        ["libraryStyle"] = ["classic", "modern", "docked"],
        ["musicLibraryStyle"] = ["classic", "quickAccess", "immersive"],
        ["bookLibraryStyle"] = ["classic", "readingRoom", "bookstore"],
        ["calendarStyle"] = ["agenda", "countdown"],
        ["mediaBarMode"] = ["moonfin", "makd", "bookshelf", "gallery", "banner", "aya", "off"],
        ["homeBackdropStyle"] = ["off", "fullScreen", "corner", "top"],
        ["posterSize"] = ["small", "medium", "large", "extraLarge"],
    };

    private static readonly string[] LayoutFlagKeys = ["detailsBackdropEnabled", "detailExpandedTabs", "mediaBarRowPeek"];

    private static readonly string[] LayoutBlurKeys = ["detailsScreenBlur", "browsingBlur"];

    private static readonly Regex BlurTextRegex = new("^[0-9]{1,2}\\z", RegexOptions.Compiled);

    private static readonly string[] Scrims = ["flat", "bottom", "start", "none"];

    private static readonly string[] TreeAligns = ["topStart", "top", "topEnd", "start", "center", "end", "bottomStart", "bottom", "bottomEnd"];

    private static readonly string[] BackdropImages = ["backdrop", "thumb", "banner"];

    // The blocks a theme can place on each screen, from the apps' catalogs. An app drops a tree with
    // a block it doesn't know, so a new block needs a newer app.
    private static readonly ScreenCatalog[] ScreenCatalogs =
    [
        new(
            "details",
            "column",
            ["backdrop", "poster", "title", "info", "overview", "actions", "tracks", "facts", "episodes", "collection", "cast", "extras", "chapters", "collections", "similar", "reviews", "seerrFacts", "seerrTags", "streaming", "seerrCollection", "seerrRows"],
            ["overview", "actions", "tracks", "facts", "episodes", "collection", "cast", "extras", "chapters", "collections", "similar", "reviews", "seerrFacts", "seerrTags", "streaming", "seerrCollection", "seerrRows"],
            ["actions"],
            [("backdrop", "scrim", Scrims), ("backdrop", "position", TreeAligns)]),
        new(
            "person",
            "column",
            ["backdrop", "poster", "title", "info", "overview", "actions", "filmography", "appearances", "crew"],
            ["overview", "actions", "filmography", "appearances", "crew"],
            [],
            [("backdrop", "scrim", Scrims), ("backdrop", "position", TreeAligns)]),
        new(
            "mediaBar",
            "overlay",
            ["backdrop", "logo", "release", "info", "ratings", "overview", "buttons", "dots", "arrows"],
            [],
            ["logo"],
            [("backdrop", "scrim", Scrims), ("backdrop", "image", BackdropImages), ("backdrop", "position", TreeAligns), ("dots", "style", ["dots", "bars"]), ("arrows", "style", ["edges", "pair"])],
            ["moonfin", "makd", "aya", "banner"]),
    ];

    private static readonly string[] ContainerTypes = ["column", "row", "grid", "rail", "overlay"];

    private static readonly (string Key, string Owner)[] ContainerOnlyKeys = [("columns", "grid"), ("itemWidth", "rail"), ("height", "overlay")];

    private static readonly string[] TreeGaps = ["none", "small", "medium", "large"];

    private static readonly string[] TreeSurfaces = ["none", "card"];

    private const int TreeMaxDepth = 6;

    private const int TreeMaxChildren = 24;

    private const int TreeMaxNodes = 64;

    /// <summary>
    /// True when an id matches the theme id pattern, which also makes it safe to use as a file name.
    /// </summary>
    public static bool IsValidThemeId(string id) => ThemeIdRegex.IsMatch(id);

    /// <summary>
    /// True for the ids of the apps' built-in themes, which no uploaded theme may use.
    /// </summary>
    public static bool IsReservedThemeId(string id) => ReservedThemeIds.Contains(id);

    /// <summary>
    /// Validate a candidate theme JSON object.
    /// </summary>
    public MoonfinThemeValidationResult Validate(JsonElement payload)
    {
        var errors = new List<string>();

        if (payload.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Theme payload must be a JSON object.");
            return new MoonfinThemeValidationResult(false, errors, string.Empty, string.Empty);
        }

        if (TryGetProperty(payload, "schemaVersion", out var schemaVersionElement))
        {
            if (schemaVersionElement.ValueKind != JsonValueKind.Number
                || !schemaVersionElement.TryGetDouble(out var schemaVersion)
                || schemaVersion != Math.Floor(schemaVersion))
            {
                errors.Add("schemaVersion must be an integer.");
            }
            else if (schemaVersion != 1 && schemaVersion != 2)
            {
                errors.Add("schemaVersion must be 1 or 2.");
            }
        }

        var themeId = GetRequiredString(payload, "id", "id", errors);
        if (themeId.Length > 0 && !ThemeIdRegex.IsMatch(themeId))
        {
            errors.Add("id must match ^[a-z0-9_-]{2,40}$.");
        }
        else if (ReservedThemeIds.Contains(themeId))
        {
            errors.Add("id conflicts with a protected built-in theme.");
        }

        var displayName = GetRequiredString(payload, "displayName", "displayName", errors).Trim();
        if (ContainsScriptTag(displayName))
        {
            errors.Add("displayName cannot contain script tags.");
        }

        ValidateOptionalString(payload, "description", "description", errors);
        if (TryGetProperty(payload, "description", out var descriptionElement) && descriptionElement.ValueKind == JsonValueKind.String)
        {
            var description = descriptionElement.GetString() ?? string.Empty;
            if (ContainsScriptTag(description))
            {
                errors.Add("description cannot contain script tags.");
            }
        }

        ValidateOptionalString(payload, "author", "author", errors);
        if (TryGetProperty(payload, "author", out var authorElement) && authorElement.ValueKind == JsonValueKind.String)
        {
            var author = authorElement.GetString() ?? string.Empty;
            if (author.Length > 80)
            {
                errors.Add("author must be at most 80 characters.");
            }

            if (ContainsScriptTag(author))
            {
                errors.Add("author cannot contain script tags.");
            }
        }

        ValidateOptionalString(payload, "fontFamily", "fontFamily", errors);
        ValidateOptionalString(payload, "bodyFontFamily", "bodyFontFamily", errors);

        foreach (var key in OptionalFlagKeys)
        {
            ValidateOptionalBool(payload, key, key, errors);
        }

        ValidateOptionalEnum(payload, "navSurface", "navSurface", NavSurfaces, errors);

        if (GetOptionalObject(payload, "card", "card", errors) is { } card)
        {
            if (TryGetProperty(card, "focusScale", out var focusScale))
            {
                ValidateNumberElement(focusScale, "card.focusScale", 1, 1.15, errors);
            }

            ValidateOptionalEnum(card, "focusEffect", "card.focusEffect", FocusEffects, errors);
        }

        if (GetOptionalObject(payload, "layout", "layout", errors) is { } layout)
        {
            ValidateLayout(layout, errors);
        }

        if (GetOptionalObject(payload, "screens", "screens", errors) is { } screens)
        {
            ValidateScreens(screens, errors);
        }

        var colors = GetRequiredObject(payload, "colors", "colors", errors);
        if (colors is { } colorsObject)
        {
            foreach (var key in RequiredColorKeys)
            {
                ValidateRequiredColor(colorsObject, key, "colors." + key, errors);
            }

            foreach (var key in OptionalColorKeys)
            {
                ValidateOptionalColor(colorsObject, key, "colors." + key, errors);
            }
        }

        var semantic = GetRequiredObject(payload, "semantic", "semantic", errors);
        if (semantic is { } semanticObject)
        {
            foreach (var key in RequiredSemanticKeys)
            {
                ValidateRequiredColor(semanticObject, key, "semantic." + key, errors);
            }

            ValidateOptionalColor(semanticObject, "statusError", "semantic.statusError", errors);
        }

        var book = GetRequiredObject(payload, "book", "book", errors);
        if (book is { } bookObject)
        {
            foreach (var key in RequiredBookColorKeys)
            {
                ValidateRequiredColor(bookObject, key, "book." + key, errors);
            }

            if (!TryGetProperty(bookObject, "placeholderPalette", out var placeholderPalette))
            {
                errors.Add("book.placeholderPalette is required.");
            }
            else if (placeholderPalette.ValueKind != JsonValueKind.Array)
            {
                errors.Add("book.placeholderPalette must be an array.");
            }
            else
            {
                var count = placeholderPalette.GetArrayLength();
                if (count < 1 || count > 16)
                {
                    errors.Add("book.placeholderPalette must contain 1 to 16 colors.");
                }

                var paletteIndex = 0;
                foreach (var color in placeholderPalette.EnumerateArray())
                {
                    ValidateColorElement(color, $"book.placeholderPalette[{paletteIndex}]", errors);
                    paletteIndex++;
                }
            }
        }

        var borders = GetRequiredObject(payload, "borders", "borders", errors);
        if (borders is { } bordersObject)
        {
            ValidateRequiredBorder(bordersObject, "cardBorder", "borders.cardBorder", errors);
            ValidateRequiredBorder(bordersObject, "chipBorder", "borders.chipBorder", errors);
            ValidateRequiredBorder(bordersObject, "focusBorder", "borders.focusBorder", errors);
            ValidateRadius(bordersObject, "cardRadius", "borders.cardRadius", errors);
            ValidateRadius(bordersObject, "chipRadius", "borders.chipRadius", errors);
            ValidateRequiredColor(bordersObject, "chipBackground", "borders.chipBackground", errors);

            if (TryGetProperty(bordersObject, "navBorder", out var navBorder) && navBorder.ValueKind != JsonValueKind.Null)
            {
                if (navBorder.ValueKind != JsonValueKind.Object)
                {
                    errors.Add("borders.navBorder must be an object when provided.");
                }
                else
                {
                    ValidateBorderObject(navBorder, "borders.navBorder", errors);
                }
            }

            if (!TryGetProperty(bordersObject, "focusGlow", out var focusGlow))
            {
                errors.Add("borders.focusGlow is required.");
            }
            else
            {
                ValidateShadowArray(focusGlow, "borders.focusGlow", allowSpread: true, errors);
            }
        }

        if (TryGetProperty(payload, "textGlow", out var textGlow))
        {
            ValidateShadowArray(textGlow, "textGlow", allowSpread: false, errors);
        }

        if (TryGetProperty(payload, "navColorCycle", out var navColorCycle))
        {
            if (navColorCycle.ValueKind != JsonValueKind.Array)
            {
                errors.Add("navColorCycle must be an array when provided.");
            }
            else
            {
                var count = navColorCycle.GetArrayLength();
                if (count > 16)
                {
                    errors.Add("navColorCycle must contain at most 16 colors.");
                }

                var index = 0;
                foreach (var color in navColorCycle.EnumerateArray())
                {
                    ValidateColorElement(color, $"navColorCycle[{index}]", errors);
                    index++;
                }
            }
        }

        return new MoonfinThemeValidationResult(
            errors.Count == 0,
            errors,
            themeId,
            displayName,
            errors.Count == 0 ? CollectWarnings(payload) : []);
    }

    // Unknown scopes and keys pass, so a newer app can add them without breaking older servers.
    private static void ValidateLayout(JsonElement layout, List<string> errors)
    {
        foreach (var scope in LayoutScopes)
        {
            if (GetOptionalObject(layout, scope, "layout." + scope, errors) is not { } scopeObject)
            {
                continue;
            }

            var scopePath = "layout." + scope + ".";
            foreach (var (key, values) in LayoutValues)
            {
                ValidateOptionalEnum(scopeObject, key, scopePath + key, values, errors);
            }

            foreach (var key in LayoutFlagKeys)
            {
                ValidateOptionalBool(scopeObject, key, scopePath + key, errors);
            }

            foreach (var key in LayoutBlurKeys)
            {
                if (TryGetProperty(scopeObject, key, out var blur) && !IsBlurValue(blur))
                {
                    errors.Add(scopePath + key + " must be a whole number from 0 to 25.");
                }
            }
        }
    }

    // Unknown screens and scopes pass, like layout's.
    private static void ValidateScreens(JsonElement screens, List<string> errors)
    {
        foreach (var screen in ScreenCatalogs)
        {
            if (GetOptionalObject(screens, screen.Name, "screens." + screen.Name, errors) is not { } trees)
            {
                continue;
            }

            foreach (var scope in LayoutScopes)
            {
                if (TryGetProperty(trees, scope, out var tree))
                {
                    ValidateTree(tree, screen, "screens." + screen.Name + "." + scope, errors);
                }
            }
        }
    }

    // Reads one tree the way parseScreenLayout in Moonfin's lib/ui/layout_tree/screen_layout.dart
    // does, with the same errors.
    private static void ValidateTree(JsonElement tree, ScreenCatalog screen, string where, List<string> errors)
    {
        var seen = new HashSet<string>();
        var nodes = 0;

        // Null for a node the apps refuse. Otherwise its container type, null for a block, and
        // whether it takes focus or holds a block that does.
        (string? Type, bool Focus)? Read(JsonElement raw, string at, int depth, bool inRail)
        {
            if (++nodes > TreeMaxNodes)
            {
                if (nodes == TreeMaxNodes + 1)
                {
                    errors.Add(where + " has more than " + TreeMaxNodes + " nodes.");
                }

                return null;
            }

            if (depth > TreeMaxDepth)
            {
                errors.Add(at + " is nested deeper than " + TreeMaxDepth + " levels.");
                return null;
            }

            if (raw.ValueKind != JsonValueKind.String && raw.ValueKind != JsonValueKind.Object)
            {
                errors.Add(at + " must be a block id or an object.");
                return null;
            }

            ValidateTreeNumber(raw, "flex", 1, 12, whole: true, at, errors);
            ValidateOptionalEnum(raw, "align", at + ".align", TreeAligns, errors);
            if (TryGetProperty(raw, "look", out _))
            {
                if (depth != 1 || screen.Looks == null)
                {
                    errors.Add(at + ".look only applies to the top box of a media bar tree.");
                }
                else
                {
                    ValidateOptionalEnum(raw, "look", at + ".look", screen.Looks, errors);
                }
            }

            var block = raw;
            if (raw.ValueKind == JsonValueKind.String || TryGetProperty(raw, "block", out block))
            {
                if (TryGetProperty(raw, "type", out _))
                {
                    errors.Add(at + " has both a block and a type.");
                    return null;
                }

                var id = block.ValueKind == JsonValueKind.String ? block.GetString()! : null;
                if (id == null || !screen.Ids.Contains(id))
                {
                    errors.Add(at + ".block \"" + (id ?? block.GetRawText()) + "\" is not a block this screen has.");
                    return null;
                }

                if (!seen.Add(id))
                {
                    errors.Add(at + ".block \"" + id + "\" is placed more than once.");
                    return null;
                }

                foreach (var key in screen.Options.Select(o => o.Key).Distinct())
                {
                    if (!TryGetProperty(raw, key, out _))
                    {
                        continue;
                    }

                    var own = screen.Options.FirstOrDefault(o => o.Block == id && o.Key == key).Values;
                    if (own == null)
                    {
                        errors.Add(at + "." + key + " only applies to " + string.Join(", ", screen.Options.Where(o => o.Key == key).Select(o => o.Block)) + ".");
                    }
                    else
                    {
                        ValidateOptionalEnum(raw, key, at + "." + key, own, errors);
                    }
                }

                return (null, screen.Focusable.Contains(id));
            }

            var type = TryGetProperty(raw, "type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                ? typeElement.GetString()
                : null;
            if (type == null || !ContainerTypes.Contains(type))
            {
                errors.Add(at + ".type must be one of " + string.Join(", ", ContainerTypes) + ".");
                return null;
            }

            if (type == "rail" && inRail)
            {
                errors.Add(at + " is a rail inside a rail.");
                return null;
            }

            foreach (var (key, owner) in ContainerOnlyKeys)
            {
                if (type != owner && TryGetProperty(raw, key, out _))
                {
                    errors.Add(at + "." + key + " only applies to a " + owner + ".");
                }
            }

            ValidateOptionalEnum(raw, "gap", at + ".gap", TreeGaps, errors);
            switch (type)
            {
                case "grid":
                    ValidateTreeNumber(raw, "columns", 2, 6, whole: true, at, errors);
                    break;
                case "rail":
                    ValidateTreeNumber(raw, "itemWidth", 0.15, 1, whole: false, at, errors);
                    break;
                case "overlay":
                    ValidateTreeNumber(raw, "height", 0.2, 1, whole: false, at, errors);
                    break;
            }

            ValidateOptionalEnum(raw, "surface", at + ".surface", TreeSurfaces, errors);

            if (!TryGetProperty(raw, "children", out var children)
                || children.ValueKind != JsonValueKind.Array
                || children.GetArrayLength() == 0)
            {
                errors.Add(at + ".children must be a list with at least one node.");
                return null;
            }

            if (children.GetArrayLength() > TreeMaxChildren)
            {
                errors.Add(at + ".children has more than " + TreeMaxChildren + " nodes.");
                return null;
            }

            var holders = 0;
            var index = 0;
            foreach (var child in children.EnumerateArray())
            {
                var childAt = string.Format(CultureInfo.InvariantCulture, "{0}.children[{1}]", at, index++);
                if (Read(child, childAt, depth + 1, inRail || type == "rail") is { Focus: true })
                {
                    holders++;
                }
            }

            if (type == "overlay" && holders > 1)
            {
                errors.Add(at + " holds more than one part that takes focus.");
            }

            return (type, holders > 0);
        }

        var root = Read(tree, where, 1, false);
        if (root is { Type: null })
        {
            errors.Add(where + " must be a " + screen.Root + ".");
        }
        else if (root is { } container && container.Type != screen.Root)
        {
            errors.Add(where + ".type must be " + screen.Root + " at the top of a tree.");
        }

        foreach (var id in screen.Required)
        {
            if (!seen.Contains(id))
            {
                errors.Add(where + " has no \"" + id + "\" block.");
            }
        }
    }

    private static void ValidateTreeNumber(JsonElement node, string key, double min, double max, bool whole, string at, List<string> errors)
    {
        if (TryGetProperty(node, key, out var element)
            && !(element.ValueKind == JsonValueKind.Number
                && element.TryGetDouble(out var value)
                && value >= min
                && value <= max
                && (!whole || value == Math.Floor(value))))
        {
            errors.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0}.{1} must be a {2} from {3} to {4}.",
                at,
                key,
                whole ? "whole number" : "number",
                min,
                max));
        }
    }

    private static bool IsBlurValue(JsonElement element)
    {
        double value;
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (!element.TryGetDouble(out value))
            {
                return false;
            }
        }
        else if (element.ValueKind == JsonValueKind.String && BlurTextRegex.IsMatch(element.GetString() ?? string.Empty))
        {
            value = int.Parse(element.GetString()!, CultureInfo.InvariantCulture);
        }
        else
        {
            return false;
        }

        return value >= 0 && value <= 25 && value == Math.Floor(value);
    }

    /// <summary>
    /// The warnings SCHEMA.md lists for a theme that is otherwise valid. They never refuse an upload.
    /// </summary>
    private static List<string> CollectWarnings(JsonElement theme)
    {
        var warnings = new List<string>();
        var colors = theme.GetProperty("colors");
        string Color(string key) => colors.GetProperty(key).GetString()!;

        var background = Composite(ParseColor(Color("background")), [0, 0, 0, 1]);
        var pairs = new (string Text, string TextColor, string Fill, string FillColor, double Min)[]
        {
            ("colors.onBackground", Color("onBackground"), "colors.background", Color("background"), 4.5),
            ("colors.onSurface", Color("onSurface"), "colors.surface", Color("surface"), 4.5),
            ("colors.onAccent", Color("onAccent"), "colors.accent", Color("accent"), 3),
            ("colors.onButtonNormal", Color("onButtonNormal"), "colors.buttonNormal", Color("buttonNormal"), 3),
            ("colors.onButtonFocused", Color("onButtonFocused"), "colors.buttonFocused", Color("buttonFocused"), 3),
            ("borders.focusBorder.color", theme.GetProperty("borders").GetProperty("focusBorder").GetProperty("color").GetString()!,
                "colors.background", Color("background"), 3),
        };

        foreach (var pair in pairs)
        {
            var under = Composite(ParseColor(pair.FillColor), background);
            var ratio = ContrastRatio(Composite(ParseColor(pair.TextColor), under), under);
            if (ratio < pair.Min)
            {
                warnings.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} on {1} has a contrast of {2:0.00}:1, below {3}:1.",
                    pair.Text,
                    pair.Fill,
                    ratio,
                    pair.Min));
            }
        }

        if (RelativeLuminance(background) > 0.5)
        {
            warnings.Add("Light backgrounds aren't supported yet. Parts of the apps would draw white text on them.");
        }

        foreach (var key in new[] { "fontFamily", "bodyFontFamily" })
        {
            if (TryGetProperty(theme, key, out var font) && !Fonts.Contains(font.GetString()))
            {
                warnings.Add(key + " should be one of " + string.Join(", ", Fonts) + ". Apps use their default font for any other name.");
            }
        }

        return warnings;
    }

    // Colors as r, g, b and a, each 0 to 1. Hex is #RRGGBB or #AARRGGBB.
    private static double[] ParseColor(string hex)
    {
        var digits = hex[1..];
        double Channel(int index) => Convert.ToInt32(digits.Substring(index, 2), 16) / 255.0;
        return digits.Length == 6
            ? [Channel(0), Channel(2), Channel(4), 1]
            : [Channel(2), Channel(4), Channel(6), Channel(0)];
    }

    private static double[] Composite(double[] foreground, double[] background)
    {
        var alpha = foreground[3];
        return
        [
            (foreground[0] * alpha) + (background[0] * (1 - alpha)),
            (foreground[1] * alpha) + (background[1] * (1 - alpha)),
            (foreground[2] * alpha) + (background[2] * (1 - alpha)),
            1
        ];
    }

    private static double RelativeLuminance(double[] color)
    {
        static double Linear(double channel) => channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        return (0.2126 * Linear(color[0])) + (0.7152 * Linear(color[1])) + (0.0722 * Linear(color[2]));
    }

    internal static double ContrastRatio(double[] first, double[] second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static void ValidateShadowArray(JsonElement arrayElement, string fieldPath, bool allowSpread, List<string> errors)
    {
        if (arrayElement.ValueKind != JsonValueKind.Array)
        {
            errors.Add(fieldPath + " must be an array.");
            return;
        }

        var count = arrayElement.GetArrayLength();
        if (count > 8)
        {
            errors.Add(fieldPath + " must contain at most 8 entries.");
        }

        var index = 0;
        foreach (var entry in arrayElement.EnumerateArray())
        {
            var entryPath = string.Format(CultureInfo.InvariantCulture, "{0}[{1}]", fieldPath, index);
            if (entry.ValueKind != JsonValueKind.Object)
            {
                errors.Add(entryPath + " must be an object.");
                index++;
                continue;
            }

            if (!TryGetProperty(entry, "color", out var colorElement))
            {
                errors.Add(entryPath + ".color is required.");
            }
            else
            {
                ValidateColorElement(colorElement, entryPath + ".color", errors);
            }

            ValidateRequiredNumber(entry, "blurRadius", entryPath + ".blurRadius", 0, 64, errors);
            ValidateRequiredNumber(entry, "offsetX", entryPath + ".offsetX", -500, 500, errors);
            ValidateRequiredNumber(entry, "offsetY", entryPath + ".offsetY", -500, 500, errors);

            if (TryGetProperty(entry, "spreadRadius", out var spreadElement))
            {
                if (!allowSpread)
                {
                    if (spreadElement.ValueKind != JsonValueKind.Number || !spreadElement.TryGetDouble(out var spreadValue) || Math.Abs(spreadValue) > double.Epsilon)
                    {
                        errors.Add(entryPath + ".spreadRadius must be 0 for textGlow.");
                    }
                }
                else
                {
                    ValidateNumberElement(spreadElement, entryPath + ".spreadRadius", -32, 32, errors);
                }
            }
            else if (allowSpread)
            {
                errors.Add(entryPath + ".spreadRadius is required.");
            }

            index++;
        }
    }

    private static void ValidateRequiredBorder(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (!TryGetProperty(owner, propertyName, out var borderElement))
        {
            errors.Add(fieldPath + " is required.");
            return;
        }

        if (borderElement.ValueKind != JsonValueKind.Object)
        {
            errors.Add(fieldPath + " must be an object.");
            return;
        }

        ValidateBorderObject(borderElement, fieldPath, errors);
    }

    private static void ValidateBorderObject(JsonElement borderElement, string fieldPath, List<string> errors)
    {
        if (!TryGetProperty(borderElement, "color", out var colorElement))
        {
            errors.Add(fieldPath + ".color is required.");
        }
        else
        {
            ValidateColorElement(colorElement, fieldPath + ".color", errors);
        }

        ValidateRequiredNumber(borderElement, "width", fieldPath + ".width", 0, 16, errors);
    }

    private static void ValidateRadius(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (!TryGetProperty(owner, propertyName, out var radiusElement))
        {
            errors.Add(fieldPath + " is required.");
            return;
        }

        if (radiusElement.ValueKind == JsonValueKind.Number)
        {
            ValidateNumberElement(radiusElement, fieldPath, 0, 9999, errors);
            return;
        }

        if (radiusElement.ValueKind != JsonValueKind.Object)
        {
            errors.Add(fieldPath + " must be a number or corner object.");
            return;
        }

        foreach (var corner in RadiusCornerKeys)
        {
            ValidateRequiredNumber(radiusElement, corner, fieldPath + "." + corner, 0, 9999, errors);
        }
    }

    private static void ValidateRequiredNumber(JsonElement owner, string propertyName, string fieldPath, double min, double max, List<string> errors)
    {
        if (!TryGetProperty(owner, propertyName, out var numberElement))
        {
            errors.Add(fieldPath + " is required.");
            return;
        }

        ValidateNumberElement(numberElement, fieldPath, min, max, errors);
    }

    private static void ValidateNumberElement(JsonElement numberElement, string fieldPath, double min, double max, List<string> errors)
    {
        if (numberElement.ValueKind != JsonValueKind.Number || !numberElement.TryGetDouble(out var numericValue))
        {
            errors.Add(fieldPath + " must be a number.");
            return;
        }

        if (numericValue < min || numericValue > max)
        {
            errors.Add(fieldPath + " must be between " + min.ToString(CultureInfo.InvariantCulture) + " and " + max.ToString(CultureInfo.InvariantCulture) + ".");
        }
    }

    private static void ValidateRequiredColor(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (!TryGetProperty(owner, propertyName, out var valueElement))
        {
            errors.Add(fieldPath + " is required.");
            return;
        }

        ValidateColorElement(valueElement, fieldPath, errors);
    }

    private static void ValidateOptionalColor(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (TryGetProperty(owner, propertyName, out var valueElement))
        {
            ValidateColorElement(valueElement, fieldPath, errors);
        }
    }

    private static void ValidateOptionalBool(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (TryGetProperty(owner, propertyName, out var valueElement)
            && valueElement.ValueKind != JsonValueKind.True
            && valueElement.ValueKind != JsonValueKind.False)
        {
            errors.Add(fieldPath + " must be true or false.");
        }
    }

    private static void ValidateOptionalEnum(JsonElement owner, string propertyName, string fieldPath, string[] values, List<string> errors)
    {
        if (TryGetProperty(owner, propertyName, out var valueElement)
            && (valueElement.ValueKind != JsonValueKind.String || !values.Contains(valueElement.GetString())))
        {
            errors.Add(fieldPath + " must be one of " + string.Join(", ", values) + ".");
        }
    }

    private static JsonElement? GetOptionalObject(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (!TryGetProperty(owner, propertyName, out var valueElement))
        {
            return null;
        }

        if (valueElement.ValueKind != JsonValueKind.Object)
        {
            errors.Add(fieldPath + " must be an object.");
            return null;
        }

        return valueElement;
    }

    private static void ValidateOptionalString(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (TryGetProperty(owner, propertyName, out var valueElement) && valueElement.ValueKind != JsonValueKind.String)
        {
            errors.Add(fieldPath + " must be a string.");
        }
    }

    private static void ValidateColorElement(JsonElement colorElement, string fieldPath, List<string> errors)
    {
        if (colorElement.ValueKind != JsonValueKind.String)
        {
            errors.Add(fieldPath + " must be a string color (#RRGGBB or #AARRGGBB).");
            return;
        }

        var value = colorElement.GetString() ?? string.Empty;
        if (!HexColorRegex.IsMatch(value))
        {
            errors.Add(fieldPath + " must be a valid color (#RRGGBB or #AARRGGBB).");
        }
    }

    private static string GetRequiredString(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (!TryGetProperty(owner, propertyName, out var valueElement))
        {
            errors.Add(fieldPath + " is required.");
            return string.Empty;
        }

        if (valueElement.ValueKind != JsonValueKind.String)
        {
            errors.Add(fieldPath + " must be a string.");
            return string.Empty;
        }

        var value = valueElement.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(fieldPath + " cannot be empty.");
            return string.Empty;
        }

        return value;
    }

    private static JsonElement? GetRequiredObject(JsonElement owner, string propertyName, string fieldPath, List<string> errors)
    {
        if (!TryGetProperty(owner, propertyName, out var valueElement))
        {
            errors.Add(fieldPath + " is required.");
            return null;
        }

        if (valueElement.ValueKind != JsonValueKind.Object)
        {
            errors.Add(fieldPath + " must be an object.");
            return null;
        }

        return valueElement;
    }

    private static bool TryGetProperty(JsonElement owner, string propertyName, out JsonElement value)
    {
        if (owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static bool ContainsScriptTag(string value)
    {
        return value.Contains("<script", StringComparison.OrdinalIgnoreCase)
            || value.Contains("</script", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ScreenCatalog(
        string Name,
        string Root,
        string[] Ids,
        string[] Focusable,
        string[] Required,
        (string Block, string Key, string[] Values)[] Options,
        string[]? Looks = null);
}
