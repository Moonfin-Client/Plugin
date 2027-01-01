using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Deletes the movies and shows an admin scheduled from the Leaving Soon deletion requests, once
    /// their date has come. Nothing else is ever deleted. It does nothing until an admin turns the
    /// delete on, and with dry run on (the default) it only writes what it would delete to the log.
    /// </summary>
    public class LeavingSoonDeleteTask : IScheduledTask
    {
        private readonly ILogger _logger;

        public LeavingSoonDeleteTask(ILogManager logManager)
        {
            _logger = logManager.GetLogger("MoonfinLeavingSoon");
        }

        public string Name => "Moonfin Leaving Soon Delete";

        public string Key => "Moonfin.LeavingSoon.Delete";

        public string Description => "Deletes the movies and shows an admin scheduled from a Leaving Soon deletion request, once their date has come, at most 10 per run. Does nothing unless the admin turned the delete on, and only logs what it would delete while dry run is on.";

        public string Category => "Moonfin";

        public Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            // Emby builds scheduled tasks before ServerEntryPoint.Run() sets up the services, so
            // everything is read here and a run that comes too early is skipped.
            var plugin = Plugin.Instance;
            PluginConfiguration? config = null;
            try { config = plugin?.Configuration; }
            catch { /* configuration not ready yet */ }

            var leaving = plugin?.LeavingSoon;
            if (leaving == null || !LeavingSoonRowService.DeleteSettings(config).DeleteEnabled) return Task.CompletedTask;

            var run = leaving.Deleter.Run(() => LeavingSoonRowService.DeleteSettings(plugin?.Configuration), cancellationToken);
            _logger.Info("{0}", "Leaving Soon delete handled " + run.Handled + " requests: " + run.Deleted + " deleted, "
                + run.WouldDelete + " would be deleted (dry run), " + run.Failed + " failed" + (run.Stopped ? ", stopped at the first error" : string.Empty));
            progress.Report(100);
            return Task.CompletedTask;
        }

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            yield return new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(5).Ticks };
        }
    }
}
