using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Services;

/// <summary>
/// Reads every movie's and series' newest add and play for the Leaving Soon row, at startup and
/// once a night, so Home loads never have to. Off until an admin turns Leaving Soon on.
/// </summary>
public class LeavingSoonScanTask : IScheduledTask
{
    private readonly LeavingSoonService _leaving;
    private readonly ILogger<LeavingSoonScanTask> _logger;

    public LeavingSoonScanTask(LeavingSoonService leaving, ILogger<LeavingSoonScanTask> logger)
    {
        _leaving = leaving;
        _logger = logger;
    }

    public string Name => "Moonfin Leaving Soon Scan";

    public string Key => "Moonfin.LeavingSoon.Scan";

    public string Description => "Reads when each movie and series was last added to or played, for the Leaving Soon row. It never deletes anything.";

    public string Category => "Moonfin";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (LeavingSoonService.Settings(MoonfinPlugin.Instance?.Configuration) == null)
        {
            return Task.CompletedTask;
        }

        var found = _leaving.Tracker.Refresh(cancellationToken);
        _logger.LogInformation("Leaving Soon scan read {Count} titles", found);
        progress.Report(100);
        return Task.CompletedTask;
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return TaskTriggers.Startup();
        yield return TaskTriggers.Daily(TimeSpan.FromHours(4));
    }
}
