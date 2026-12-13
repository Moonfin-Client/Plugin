using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Moonfin.Avatars;

/// <summary>
/// The built-in avatar pack, embedded from shared/Avatars. Apps list it, show the thumbs, and
/// upload a full picture as the user's own profile picture through the server's own API.
/// </summary>
public static class AvatarPack
{
    /// <summary>Apps add the pack version to these URLs, so a picture never changes under one.</summary>
    public const string CacheControl = "public, max-age=31536000, immutable";

    private const string Prefix = "Moonfin.Avatars.";

    private static readonly Lazy<(byte[] Manifest, HashSet<string> Ids)> Pack = new(Load);

    // Filled as pictures are asked for, so each one is read once and the whole pack tops out near 5 MB.
    private static readonly ConcurrentDictionary<string, byte[]?> Files = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte[]> Base64Texts = new(StringComparer.Ordinal);

    /// <summary>avatars.json exactly as shipped.</summary>
    public static byte[] Manifest => Pack.Value.Manifest;

    /// <summary>The 512 px WebP, or null when the id isn't exactly one in the manifest.</summary>
    public static byte[]? Full(string? id) => Read(id, "full.", ".webp");

    /// <summary>The 192 px PNG, or null when the id isn't exactly one in the manifest.</summary>
    public static byte[]? Thumb(string? id) => Read(id, "thumbs.", ".png");

    /// <summary>
    /// The 512 px WebP as one line of standard base64 in ASCII, for apps that can only move text.
    /// </summary>
    public static byte[]? Base64(string? id)
    {
        var full = Full(id);
        return full == null
            ? null
            : Base64Texts.GetOrAdd(id!, static (_, bytes) => Encoding.ASCII.GetBytes(Convert.ToBase64String(bytes)), full);
    }

    private static byte[]? Read(string? id, string folder, string extension) =>
        id != null && Pack.Value.Ids.Contains(id) ? Files.GetOrAdd(Prefix + folder + id + extension, Resource) : null;

    private static (byte[] Manifest, HashSet<string> Ids) Load()
    {
        var manifest = Resource(Prefix + "avatars.json")
            ?? throw new InvalidOperationException("Embedded resource " + Prefix + "avatars.json is missing.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(manifest);
        foreach (var avatar in doc.RootElement.GetProperty("avatars").EnumerateArray())
        {
            ids.Add(avatar.GetProperty("id").GetString() ?? string.Empty);
        }

        return (manifest, ids);
    }

    private static byte[]? Resource(string name)
    {
        using var stream = typeof(AvatarPack).Assembly.GetManifestResourceStream(name);
        if (stream == null)
        {
            return null;
        }

        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
