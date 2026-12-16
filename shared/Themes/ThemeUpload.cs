using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Themes;

// The theme file exactly as it was uploaded, next to its parsed JSON. GetRawText drops the whitespace
// around the root and File.ReadAllText drops the BOM, so neither can give the file back unchanged.
internal sealed class ThemeUpload
{
    internal const int MaxBytes = 256 * 1024;
    internal static readonly string TooLargeError = $"Theme JSON exceeds max size ({MaxBytes} bytes).";
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal string Text { get; }
    internal JsonElement Root { get; }

    internal ThemeUpload(string text)
    {
        Text = text;
        using var doc = JsonDocument.Parse(text.StartsWith('\uFEFF') ? text.Substring(1) : text);
        Root = doc.RootElement.Clone();
    }

    internal bool HasId(string id) =>
        Root.ValueKind == JsonValueKind.Object
        && Root.TryGetProperty("id", out var value)
        && value.ValueKind == JsonValueKind.String
        && string.Equals(value.GetString(), id, StringComparison.OrdinalIgnoreCase);

    // Null when the body is over MaxBytes. An empty body throws EndOfStreamException, and one
    // that isn't UTF-8 JSON throws JsonException.
    internal static async Task<ThemeUpload?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        using var file = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (file.Length + count > MaxBytes) return null;
            file.Write(buffer, 0, count);
        }

        if (file.Length == 0) throw new EndOfStreamException();
        try
        {
            return new ThemeUpload(Utf8.GetString(file.GetBuffer(), 0, (int)file.Length));
        }
        catch (DecoderFallbackException ex)
        {
            throw new JsonException("Invalid UTF-8.", ex);
        }
    }
}
