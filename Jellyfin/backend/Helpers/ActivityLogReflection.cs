using System.Globalization;
using System.Reflection;
using MediaBrowser.Model.Activity;
using Microsoft.Extensions.Logging;

namespace Moonfin.Server.Helpers;

/// <summary>
/// Writes to the server's activity log. The ActivityLog entry moved from Jellyfin.Data to
/// Jellyfin.Database.Implementations in 10.11, so CreateAsync is bound by name and its entry
/// built from whichever type the server's method takes.
/// </summary>
internal static class ActivityLogReflection
{
    private static readonly MethodInfo? CreateAsync = typeof(IActivityManager)
        .GetMethods()
        .FirstOrDefault(m => m.Name == "CreateAsync" && m.GetParameters().Length == 1);

    private static readonly ConstructorInfo? EntryConstructor = CreateAsync?
        .GetParameters()[0]
        .ParameterType
        .GetConstructor([typeof(string), typeof(string), typeof(Guid)]);

    /// <summary>Adds one entry. A failure is logged and the caller carries on, as Jellyfin's own download route does.</summary>
    public static async Task TryWriteAsync(
        IServiceProvider services,
        ILogger logger,
        string name,
        string type,
        Guid userId,
        string? shortOverview,
        Guid itemId)
    {
        if (CreateAsync == null || EntryConstructor == null || services.GetService(typeof(IActivityManager)) is not { } manager)
        {
            logger.LogDebug("Moonfin cannot write to this server's activity log");
            return;
        }

        try
        {
            var entry = EntryConstructor.Invoke([name, type, userId]);
            var entryType = entry.GetType();
            entryType.GetProperty("ShortOverview")?.SetValue(entry, shortOverview);
            entryType.GetProperty("ItemId")?.SetValue(entry, itemId.ToString("N", CultureInfo.InvariantCulture));

            if (CreateAsync.Invoke(manager, [entry]) is Task task)
            {
                await task.ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Moonfin could not write to the activity log");
        }
    }
}
