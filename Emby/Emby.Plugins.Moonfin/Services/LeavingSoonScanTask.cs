using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Reads every movie's and series' newest add and play for the Leaving Soon row, at startup
    /// and once a night, so Home loads never have to. Off until an admin turns Leaving Soon on.
    /// </summary>
    public class LeavingSoonScanTask : IScheduledTask
    {
        private readonly ILogger _logger;

        public LeavingSoonScanTask(ILogManager logManager)
        {
            _logger = logManager.GetLogger("MoonfinLeavingSoon");
        }

        public string Name => "Moonfin Leaving Soon Scan";

        public string Key => "Moonfin.LeavingSoon.Scan";

        public string Description => "Reads when each movie and series was last added to or played, for the Leaving Soon row. It never deletes anything.";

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
            if (LeavingSoonRowService.Settings(config) == null || leaving == null) return Task.CompletedTask;

            var found = leaving.Tracker.Refresh(cancellationToken);
            _logger.Info("Leaving Soon scan read " + found + " titles");
            progress.Report(100);
            return Task.CompletedTask;
        }

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            yield return new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerStartup };
            yield return new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks };
        }
    }
}
