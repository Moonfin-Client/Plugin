using System.Threading.Channels;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Moonfin.Server.Services;

public sealed class LiveTvChannelGroupsSnapshotWorker(LiveTvChannelGroupsService groups, ITaskManager tasks,
    IHostApplicationLifetime lifetime, ILogger<LiveTvChannelGroupsSnapshotWorker> logger) : BackgroundService
{
    internal TimeSpan ReconcileInterval { get; init; } = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var refreshes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true });

        void OnTaskCompleted(object? sender, TaskCompletionEventArgs args)
        {
            if (args.Task?.ScheduledTask?.Key == LiveTvChannelGroupsService.RefreshGuideTaskKey &&
                args.Result?.Status == TaskCompletionStatus.Completed)
                refreshes.Writer.TryWrite(true);
        }

        // Reconcile missed events and retry incomplete tuner reads.
        await using var reconcile = new Timer(_ => refreshes.Writer.TryWrite(true));
        tasks.TaskCompleted += OnTaskCompleted;
        using var startup = lifetime.ApplicationStarted.Register(() =>
        {
            refreshes.Writer.TryWrite(true);
            // Jellyfin can register the guide task after the application has started.
            reconcile.Change(TimeSpan.FromSeconds(2), ReconcileInterval);
        });
        const string FailureMessage = "Could not update the Jellyfin Live TV channel group snapshot";
        try
        {
            await foreach (var signal in refreshes.Reader.ReadAllAsync(stoppingToken))
            {
                // A tuner or filesystem call can block synchronously. Allow shutdown to stop waiting.
                var work = Task.Run(() => groups.RefreshSnapshotAsync(stoppingToken), stoppingToken);
                try
                {
                    await work.WaitAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    _ = work.ContinueWith(failed => logger.LogDebug(failed.Exception, "{Message}", FailureMessage),
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    break;
                }
                catch (Exception ex)
                {
                    if (!stoppingToken.IsCancellationRequested)
                        logger.LogWarning(ex, "{Message}", FailureMessage);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            tasks.TaskCompleted -= OnTaskCompleted;
        }
    }
}
