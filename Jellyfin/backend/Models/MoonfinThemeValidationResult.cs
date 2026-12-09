namespace Moonfin.Server.Models;

/// <summary>
/// Result of validating an uploaded theme JSON payload.
/// </summary>
public sealed class MoonfinThemeValidationResult
{
    public MoonfinThemeValidationResult(bool isValid, IReadOnlyList<string> errors, string themeId, string displayName, IReadOnlyList<string>? warnings = null)
    {
        IsValid = isValid;
        Errors = errors;
        ThemeId = themeId;
        DisplayName = displayName;
        Warnings = warnings ?? [];
    }

    public bool IsValid { get; }
    public IReadOnlyList<string> Errors { get; }

    /// <summary>
    /// Problems that never refuse an upload, such as low contrast. Empty when there are errors.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; }
    public string ThemeId { get; }
    public string DisplayName { get; }
}
