using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;
using Moonfin.LiveTv;

namespace Emby.Plugins.Moonfin
{
    /// <summary>Initializes plugin-owned service singletons once at server start.</summary>
    public class ServerEntryPoint : IServerEntryPoint
    {
        private readonly ILogManager _logManager;
        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly IUserDataManager _userDataManager;
        private readonly ISessionManager _sessionManager;
        private readonly IServerApplicationHost _appHost;
        private readonly ILiveTvManager _liveTvManager;
        private readonly ITaskManager _taskManager;
        private Services.NewMediaNotifier? _newMediaNotifier;
        private Services.ReleaseInfoLibraryWatcher? _releaseInfoWatcher;
        private Services.CalendarReminderNotifier? _calendarReminders;
        private Services.DefaultHiddenLibraries? _hiddenLibraries;
        private Services.EmbyLiveTvRecordingHost? _recordingHost;
        private IncompleteRecordingWatcher? _recordingWatcher;
        private RecordingOwnershipWatcher? _ownershipWatcher;
        private Task? _ownershipRun;
        private CancellationTokenSource? _recordingStop;

        public ServerEntryPoint(ILogManager logManager, ILibraryManager libraryManager, IUserManager userManager, IUserDataManager userDataManager, ISessionManager sessionManager, IServerApplicationHost appHost, ILiveTvManager liveTvManager, ITaskManager taskManager)
        {
            _logManager = logManager;
            _libraryManager = libraryManager;
            _userManager = userManager;
            _userDataManager = userDataManager;
            _sessionManager = sessionManager;
            _appHost = appHost;
            _liveTvManager = liveTvManager;
            _taskManager = taskManager;
        }

        public void Run()
        {
            var plugin = Plugin.Instance;
            if (plugin == null) return;

            PluginServices.LibraryManager = _libraryManager;
            PluginServices.UserManager = _userManager;
            PluginServices.UserDataManager = _userDataManager;
            PluginServices.SessionManager = _sessionManager;

            plugin.InitializeServices(_logManager, _appHost);
            StartGameArtwork(plugin);

            var center = plugin.Notifications;
            if (center != null)
            {
                _newMediaNotifier = new Services.NewMediaNotifier(
                    _libraryManager,
                    _userManager,
                    center,
                    _logManager.GetLogger("MoonfinNewMedia"));
                _newMediaNotifier.Start();
            }

            // Release data for poster labels: queue titles as they come into the library.
            if (plugin.ReleaseInfo != null)
            {
                _releaseInfoWatcher = new Services.ReleaseInfoLibraryWatcher(_libraryManager, plugin.ReleaseInfo, _logManager.GetLogger("MoonfinReleaseInfo"));
                _releaseInfoWatcher.Start();
            }

            if (center != null && plugin.CalendarReminders != null)
            {
                _calendarReminders = new Services.CalendarReminderNotifier(
                    _libraryManager,
                    _userManager,
                    plugin.CalendarReminders,
                    center,
                    _logManager.GetLogger("MoonfinCalendar"));
                _calendarReminders.Start();
            }

            _hiddenLibraries = new Services.DefaultHiddenLibraries(_userManager, _logManager.GetLogger("Moonfin"));
            PluginServices.HiddenLibraries = _hiddenLibraries;

            StartIncompleteRecordings(plugin);

            // Heal user data files corrupted before atomic writes shipped. Fire and forget so
            // a slow disk can't hold up server startup, and never let it throw into boot.
            var settingsService = plugin.SettingsService;
            var notificationStore = plugin.NotificationStore;
            var seerrService = plugin.SeerrService;
            if (settingsService != null && notificationStore != null && seerrService != null)
            {
                var logger = _logManager.GetLogger("MoonfinDataHeal");
                Task.Run(async () =>
                {
                    try
                    {
                        await Services.MoonfinDataHeal.RunAsync(
                            settingsService,
                            notificationStore,
                            seerrService,
                            logger,
                            progress: null,
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logger.ErrorException("Moonfin data heal failed", ex);
                    }
                });
            }
        }

        private void StartGameArtwork(Plugin plugin)
        {
            var artwork = plugin.GameArtwork;
            if (artwork == null) return;
            artwork.TaskManager = _taskManager;
            var logger = _logManager.GetLogger("MoonfinGames");
            _ = Task.Run(async () =>
            {
                try { await artwork.StartAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { logger.ErrorException("Starting game artwork reconciliation failed", ex); }
            });
        }

        private void StartIncompleteRecordings(Plugin plugin)
        {
            var logger = _logManager.GetLogger("MoonfinLiveTvRecordings");
            _recordingHost = new Services.EmbyLiveTvRecordingHost(_liveTvManager, _libraryManager, _userManager, _taskManager, logger);
            var log = new Services.EmbyRecordingLog(logger);

            // Built first so complete-showing requests can hand their owners to the timers they schedule.
            var owners = new RecordingOwnershipService(
                _recordingHost,
                log,
                new Services.EmbyStateFile(),
                () => DateTime.UtcNow,
                System.IO.Path.Combine(plugin.DataFolderPath, RecordingOwnershipService.StoreFileName),
                () => Plugin.Instance?.Configuration?.LiveTvRecordingOwners ?? true);

            // Published before anything runs, so the owners endpoints never answer 503 while Ping
            // already reports the feature.
            PluginServices.RecordingOwners = owners;
            PluginServices.RecordingHost = _recordingHost;

            var service = new IncompleteRecordingService(
                _recordingHost,
                log,
                new Services.EmbyStateFile(),
                () => DateTime.UtcNow,
                System.IO.Path.Combine(plugin.DataFolderPath, IncompleteRecordingService.StoreFileName),
                Services.IncompleteRecordingConfig.Read,
                owners);
            PluginServices.IncompleteRecordings = service;
            service.RecordingJudged += OnRecordingJudged;

            _recordingWatcher = new IncompleteRecordingWatcher(service, _recordingHost, log);
            _recordingStop = new CancellationTokenSource();
            var watcher = _recordingWatcher;
            var token = _recordingStop.Token;
            _ = Task.Run(() => watcher.RunAsync(token));

            _ownershipWatcher = new RecordingOwnershipWatcher(_recordingHost, owners, log);
            var ownershipWatcher = _ownershipWatcher;
            _ownershipRun = Task.Run(() => ownershipWatcher.RunAsync(token));
        }

        // Tells each owner who wants it that their recording finished, or that it came out short.
        private static void OnRecordingJudged(object? sender, RecordingJudgement judgement)
        {
            var center = Plugin.Instance?.Notifications;
            if (center == null) return;

            var (category, title, body) = Services.NotificationCenter.Compose(
                judgement.Complete ? "recording" : "recordingFailed",
                new Dictionary<string, string?>
                {
                    ["title"] = string.IsNullOrWhiteSpace(judgement.Title) ? "A recording" : judgement.Title,
                    ["channel"] = judgement.ChannelName
                });
            var route = judgement.ItemIds.Count > 0 ? "/item/" + judgement.ItemIds[0].ToString("N") : string.Empty;
            foreach (var owner in judgement.Owners.Distinct())
            {
                if (center.PrefsOf(owner).NotifyOnRecordings)
                    center.Send(owner, new Services.UserNotification(category, title, body, route));
            }
        }

        public void Dispose()
        {
            try { Plugin.Instance?.GameArtwork?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) { _logManager.GetLogger("MoonfinGames").ErrorException("Stopping game artwork reconciliation failed", ex); }

            _newMediaNotifier?.Dispose();
            _newMediaNotifier = null;
            _releaseInfoWatcher?.Dispose();
            _releaseInfoWatcher = null;
            _calendarReminders?.Dispose();
            _calendarReminders = null;

            _hiddenLibraries?.Dispose();
            PluginServices.HiddenLibraries = null;

            _recordingStop?.Cancel();

            // The owners watcher and the events it already took finish before the service and its
            // lock are disposed under them.
            if (_ownershipWatcher != null)
            {
                try { Task.WhenAll(_ownershipRun ?? Task.CompletedTask, _ownershipWatcher.Idle).Wait(TimeSpan.FromSeconds(5)); }
                catch (AggregateException) { /* Already logged by the watcher, or cancelled by the stop. */ }
            }

            _recordingHost?.Dispose();
            _recordingWatcher?.Dispose();
            _ownershipWatcher?.Dispose();
            PluginServices.RecordingOwners?.Dispose();
            PluginServices.RecordingOwners = null;
            PluginServices.RecordingHost = null;
            _recordingStop?.Dispose();
            if (PluginServices.IncompleteRecordings != null)
                PluginServices.IncompleteRecordings.RecordingJudged -= OnRecordingJudged;
            PluginServices.IncompleteRecordings = null;
            Plugin.Instance?.Notifications?.Dispose();
        }
    }

    /// <summary>Holds server-level services that stateless API request handlers access statically.</summary>
    internal static class PluginServices
    {
        public static ILibraryManager? LibraryManager { get; set; }
        public static IUserManager? UserManager { get; set; }
        public static IUserDataManager? UserDataManager { get; set; }
        public static ISessionManager? SessionManager { get; set; }
        public static IncompleteRecordingService? IncompleteRecordings { get; set; }
        public static RecordingOwnershipService? RecordingOwners { get; set; }
        public static ILiveTvRecordingHost? RecordingHost { get; set; }
        public static Services.DefaultHiddenLibraries? HiddenLibraries { get; set; }
    }
}
