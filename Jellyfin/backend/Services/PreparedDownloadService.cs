using System.Diagnostics;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moonfin.Downloads;

namespace Moonfin.Server.Services;

/// <summary>
/// Writes prepared downloads with the server's ffmpeg into its transcode folder, and removes
/// them on the timers <see cref="PreparedDownloadJobs"/> sets.
/// </summary>
public sealed class PreparedDownloadService : IHostedService, IPreparedDownloadRunner, IDisposable
{
    private const string FolderName = "moonbase-downloads";

    private readonly IMediaEncoder _mediaEncoder;
    private readonly IServerConfigurationManager _configManager;
    private readonly ILogger<PreparedDownloadService> _logger;
    private readonly PreparedDownloadFolders _folders;
    private readonly CancellationTokenSource _cts = new();

    public PreparedDownloadService(
        IMediaEncoder mediaEncoder,
        IServerConfigurationManager configManager,
        // Asked for only so it exists first: Jellyfin's transcode manager empties the transcode
        // folder when it is created, which can be at the first playback after a start, and a
        // download written there before that would be deleted with it.
        ITranscodeManager transcodeManager,
        ILogger<PreparedDownloadService> logger)
    {
        _mediaEncoder = mediaEncoder;
        _configManager = configManager;
        _logger = logger;
        _folders = new PreparedDownloadFolders(
            new JellyfinStateFile(),
            Path.Combine(MoonfinPlugin.ResolveDataFolderPath(), "prepared-download-folders.json"),
            (path, ex) => _logger.LogWarning(ex, "Moonfin could not read, write or delete {Path}", path));
        Jobs = new PreparedDownloadJobs(
            this,
            () => MoonfinPlugin.Instance?.Configuration?.PreparedDownloadsConversionsAtOnce ?? 1,
            () => DateTime.UtcNow);
    }

    public PreparedDownloadJobs Jobs { get; }

    public static bool Enabled => MoonfinPlugin.Instance?.Configuration?.PreparedDownloadsEnabled ?? true;

    private string Root => Path.Combine(_configManager.GetTranscodePath(), FolderName);

    /// <summary>Free space where files are written, or null when the disk cannot be measured.</summary>
    public long? FreeBytes()
    {
        // Jellyfin's transcode path can throw when it is read, so it is read once, here.
        string root;
        try
        {
            root = Root;
            Directory.CreateDirectory(root);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Moonfin could not read the free space for prepared downloads");
            return null;
        }

        return FreeBytesAt(root);
    }

    private long? FreeBytesAt(string folder)
    {
        try
        {
            return new DriveInfo(folder).AvailableFreeSpace;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Moonfin could not read the free space for prepared downloads");
            return null;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Files from before a restart belong to downloads the new process never heard of.
        _ = Task.Run(() =>
        {
            try
            {
                _folders.DeleteLeftovers(Root);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Moonfin could not remove the prepared downloads left from before the start");
            }
        });

        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            try
            {
                while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
                {
                    try
                    {
                        if (Enabled)
                        {
                            Jobs.Sweep(FreeBytes(), jobId => _folders.FolderOf(jobId) is { } folder ? FreeBytesAt(folder) : null);
                        }
                        else
                        {
                            Jobs.StopAll();
                        }

                        _folders.RetryFailed();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Moonfin prepared download sweep failed");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _cts.Cancel();
        Jobs.StopAll();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _cts.Dispose();
    }

    public IPreparedDownloadRun Start(
        string jobId,
        PreparedDownloadRequest request,
        Action<FfmpegProgress> progress,
        Action<PreparedDownloadResult> finished)
    {
        var folder = _folders.Create(Root, jobId);
        var finalPath = Path.Combine(folder, request.FileName);
        var partPath = finalPath + ".part";

        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _mediaEncoder.EncoderPath,
                Arguments = request.Arguments(partPath),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = folder,
            },
            EnableRaisingEvents = true,
        };

        _logger.LogInformation("Moonfin prepared download {JobId}: {Encoder} {Arguments}", jobId, process.StartInfo.FileName, process.StartInfo.Arguments);

        var run = new Run(process);
        process.Start();
        var errors = Task.Run(() => ReadErrors(run));
        _ = Task.Run(() => Watch(jobId, run, errors, request.RunTimeTicks, finalPath, partPath, progress, finished));
        return run;
    }

    public void DeleteFiles(string jobId) => _folders.Delete(jobId);

    private static void ReadErrors(Run run)
    {
        try
        {
            string? line;
            while ((line = run.Process.StandardError.ReadLine()) != null)
            {
                run.AddError(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Stopping the process closes its pipe under the reader.
        }
    }

    private void Watch(
        string jobId,
        Run run,
        Task errors,
        long? runTimeTicks,
        string finalPath,
        string partPath,
        Action<FfmpegProgress> progress,
        Action<PreparedDownloadResult> finished)
    {
        PreparedDownloadResult result;
        try
        {
            var reader = new FfmpegProgressReader(runTimeTicks);
            string? line;
            while ((line = run.Process.StandardOutput.ReadLine()) != null)
            {
                if (reader.Read(line) is { } block)
                {
                    progress(block);
                }
            }

            run.Process.WaitForExit();
            errors.Wait();
            if (run.Stopped)
            {
                return;
            }

            if (run.Process.ExitCode == 0 && File.Exists(partPath))
            {
                File.Move(partPath, finalPath, overwrite: true);
                result = PreparedDownloadResult.Ready(finalPath, new FileInfo(finalPath).Length);
            }
            else
            {
                var reason = run.LastError() ?? $"ffmpeg exited with code {run.Process.ExitCode}";
                _logger.LogWarning("Moonfin prepared download {JobId} failed: {Reason}", jobId, reason);
                result = PreparedDownloadResult.Failed(reason);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Moonfin prepared download {JobId} failed", jobId);
            result = PreparedDownloadResult.Failed(ex.Message);
        }
        finally
        {
            run.Process.Dispose();
        }

        finished(result);
    }

    private sealed class Run : IPreparedDownloadRun
    {
        private readonly Queue<string> _errors = new();

        public Run(Process process)
        {
            Process = process;
        }

        public Process Process { get; }

        public bool Stopped { get; private set; }

        public void AddError(string line)
        {
            lock (_errors)
            {
                _errors.Enqueue(line);
                if (_errors.Count > 20)
                {
                    _errors.Dequeue();
                }
            }
        }

        public string? LastError()
        {
            lock (_errors)
            {
                return _errors.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
            }
        }

        public void Stop()
        {
            Stopped = true;
            try
            {
                if (!Process.HasExited)
                {
                    Process.Kill(entireProcessTree: true);
                }

                Process.WaitForExit();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // ffmpeg exited on its own, and its watcher let the process go, before the kill.
            }
        }
    }
}
