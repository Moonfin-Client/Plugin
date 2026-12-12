using System.Reflection;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Services;

/// <summary>
/// Reads the release data of the library's movies and series from Seerr each night, so labels
/// such as "new on digital" or "new season" are ready before anyone opens an app. Only titles
/// whose data is missing or stale are asked for.
/// </summary>
public class ReleaseInfoSyncTask : IScheduledTask
{
    public string Name => "Moonfin Release Info Sync";

    public string Key => "Moonfin.Seerr.ReleaseInfo";

    public string Description =>
        "Fetches cinema, digital and disc release dates of movies and the season and episode dates of series from Seerr, for poster labels that use them. Runs only while a label reads a release field.";

    public string Category => "Moonfin";

    /// <summary>How long a run may take before the rest is left for the next night.</summary>
    private static readonly TimeSpan RunBudget = TimeSpan.FromMinutes(60);

    private const int LibraryPageSize = 2000;

    private readonly ILibraryManager _libraryManager;
    private readonly ReleaseInfoService _releaseInfo;
    private readonly ILogger<ReleaseInfoSyncTask> _logger;

    // GetItemIds returns List on 10.10 and IReadOnlyList from 10.11, so it's bound by name.
    private static readonly MethodInfo? _getItemIds = typeof(ILibraryManager).GetMethod("GetItemIds", [typeof(InternalItemsQuery)]);

    public ReleaseInfoSyncTask(ILibraryManager libraryManager, ReleaseInfoService releaseInfo, ILogger<ReleaseInfoSyncTask> logger)
    {
        _libraryManager = libraryManager;
        _releaseInfo = releaseInfo;
        _logger = logger;
    }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!_releaseInfo.Enabled)
        {
            _logger.LogDebug("Release info sync skipped: Seerr is off or no poster label reads a release field");
            return;
        }

        // Walks the library by item id, so a scan running alongside can't shift the pages and
        // make titles drop out, as paging by offset would.
        InternalItemsQuery Query() => new()
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            IsVirtualItem = false,
            Recursive = true,
        };

        var ids = (_getItemIds?.Invoke(_libraryManager, [Query()]) as IEnumerable<Guid>
            ?? throw new MissingMethodException("ILibraryManager.GetItemIds isn't available on this server")).ToArray();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var start = 0; start < ids.Length; start += LibraryPageSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = Query();
            query.ItemIds = ids[start..Math.Min(start + LibraryPageSize, ids.Length)];
            foreach (var item in _libraryManager.GetItemsResult(query).Items)
            {
                var key = ReleaseInfoService.KeyFor(item);
                if (key != null)
                {
                    keys.Add(key);
                }
            }
        }

        var result = await _releaseInfo.Queue.RefreshAsync(keys, RunBudget, progress, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Release info sync: {Titles} titles, {Stale} needed a fetch, {Stored} stored, {Failed} failed",
            keys.Count,
            result.Stale,
            result.Stored,
            result.Failed);
        progress.Report(100);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return TaskTriggers.Daily(TimeSpan.FromHours(3));
    }
}

/// <summary>
/// Queues the release data of movies and series as they come into the library. Their TMDB id
/// often arrives with the metadata after the item was added, so updates count too; a title
/// whose data is fresh is skipped at once.
/// </summary>
public class ReleaseInfoLibraryWatcher : IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly ReleaseInfoService _releaseInfo;
    private readonly ILogger<ReleaseInfoLibraryWatcher> _logger;

    public ReleaseInfoLibraryWatcher(ILibraryManager libraryManager, ReleaseInfoService releaseInfo, ILogger<ReleaseInfoLibraryWatcher> logger)
    {
        _libraryManager = libraryManager;
        _releaseInfo = releaseInfo;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        return Task.CompletedTask;
    }

    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            var item = e.Item;
            if (item == null || item.IsVirtualItem || (item is not MediaBrowser.Controller.Entities.Movies.Movie && item is not MediaBrowser.Controller.Entities.TV.Series))
            {
                return;
            }

            var key = ReleaseInfoService.KeyFor(item);
            if (key != null)
            {
                // Queues it when missing or stale.
                _releaseInfo.Queue.Get(key);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Release info: could not queue {Item}", e.Item?.Id);
        }
    }
}
