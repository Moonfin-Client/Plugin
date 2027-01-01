using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using Moonfin.LeavingSoon;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Services;

/// <summary>
/// Deletes the movies and shows an admin scheduled from the Leaving Soon deletion requests, once
/// their date has come. Nothing else is ever deleted. It does nothing until an admin turns the
/// delete on, and with dry run on (the default) it only writes what it would delete to the log.
/// </summary>
public class LeavingSoonDeleteTask : IScheduledTask
{
    private readonly LeavingSoonService _leaving;
    private readonly ILogger<LeavingSoonDeleteTask> _logger;

    public LeavingSoonDeleteTask(LeavingSoonService leaving, ILogger<LeavingSoonDeleteTask> logger)
    {
        _leaving = leaving;
        _logger = logger;
    }

    public string Name => "Moonfin Leaving Soon Delete";

    public string Key => "Moonfin.LeavingSoon.Delete";

    public string Description => "Deletes the movies and shows an admin scheduled from a Leaving Soon deletion request, once their date has come, at most 10 per run. Does nothing unless the admin turned the delete on, and only logs what it would delete while dry run is on.";

    public string Category => "Moonfin";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!LeavingSoonService.DeleteSettings(MoonfinPlugin.Instance?.Configuration).DeleteEnabled)
        {
            return Task.CompletedTask;
        }

        var run = _leaving.Deleter.Run(() => LeavingSoonService.DeleteSettings(MoonfinPlugin.Instance?.Configuration), cancellationToken);
        _logger.LogInformation(
            "Leaving Soon delete handled {Handled} requests: {Deleted} deleted, {WouldDelete} would be deleted (dry run), {Failed} failed{Stopped}",
            run.Handled,
            run.Deleted,
            run.WouldDelete,
            run.Failed,
            run.Stopped ? ", stopped at the first error" : string.Empty);
        progress.Report(100);
        return Task.CompletedTask;
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return TaskTriggers.Daily(TimeSpan.FromHours(5));
    }
}
