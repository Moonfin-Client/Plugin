using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Moonfin.Server.Services;

/// <summary>
/// Runs the remuxes <see cref="AudioOffsetPlan"/> describes, one at a time per device, and serves
/// their files until the client stops or walks away. A device that starts another (a seek outside
/// what's been made, or a new offset) replaces its old one.
/// </summary>
public sealed class AudioOffsetStreamService : IDisposable
{
    // Paused players ask for nothing, so the files outlive a long pause, but not a forgotten
    // session.
    private static readonly TimeSpan IdleLimit = TimeSpan.FromHours(3);
    private static readonly TimeSpan FirstSegmentWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SegmentWait = TimeSpan.FromSeconds(20);

    private readonly ILogger<AudioOffsetStreamService> _logger;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IConfigurationManager _config;
    private readonly ConcurrentDictionary<string, AudioOffsetJob> _jobs = new();
    private readonly object _registering = new();
    private readonly Timer _sweep;
    private bool _disposed;

    public AudioOffsetStreamService(
        ILogger<AudioOffsetStreamService> logger,
        IMediaEncoder mediaEncoder,
        IConfigurationManager config)
    {
        _logger = logger;
        _mediaEncoder = mediaEncoder;
        _config = config;
        ClearLeftovers();
        _sweep = new Timer(_ => SweepIdle(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    // Jobs live beside the server's own transcodes, so they land on whatever disk the admin gave those.
    private string Root => Path.Combine(TranscodeRoot(), "moonfin-audio-offset");

    private string TranscodeRoot()
    {
        try
        {
            return ServerTranscodePath();
        }
        catch (Exception ex) when (ex is MissingMethodException or TypeLoadException)
        {
            return Path.Combine(_config.CommonApplicationPaths.CachePath, "transcodes");
        }
    }

    // Kept apart so a server without the helper fails here, where TranscodeRoot can catch it
    [MethodImpl(MethodImplOptions.NoInlining)]
    private string ServerTranscodePath() => _config.GetTranscodePath();

    public AudioOffsetJob? Get(string jobId, Guid userId)
    {
        if (!_jobs.TryGetValue(jobId, out var job) || job.UserId != userId)
        {
            return null;
        }

        job.Touch();
        return job;
    }

    /// <summary>
    /// Starts a remux and waits until its first segment exists, so the client's first request for
    /// the playlist finds something to play. Returns null with the reason when ffmpeg gave up.
    /// </summary>
    public async Task<(AudioOffsetJob? Job, string? Error)> StartAsync(
        Guid userId,
        string deviceKey,
        string inputPath,
        int videoStreamIndex,
        int audioStreamIndex,
        string? audioCodec,
        int? audioChannels,
        bool mayEncodeAudio,
        double startSeconds,
        double runtimeSeconds,
        int offsetMs,
        CancellationToken cancellationToken)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var dir = Path.Combine(Root, id);
        var job = new AudioOffsetJob(id, userId, deviceKey, dir);

        // Listed before anything runs, so whatever stops it from here on (a newer start from the same
        // device, a stop, the server closing) finds it, and the newest start is the one that's kept
        if (!Register(job))
        {
            return (null, "The server is shutting down");
        }

        var ready = false;
        try
        {
            var first = await FindFirstFrameAsync(job, inputPath, videoStreamIndex, startSeconds, cancellationToken).ConfigureAwait(false);
            if (first is not { } cut)
            {
                return (null, job.IsKilled ? "Replaced by a newer stream" : "Couldn't tell where the picture would start");
            }

            if (!mayEncodeAudio && AudioOffsetPlan.EncodesAudio(audioCodec, cut.Start, offsetMs))
            {
                return (null, "This user may not have audio converted");
            }

            job.StartSeconds = cut.Start;
            job.TotalSeconds = runtimeSeconds - cut.Start;
            if (job.TotalSeconds <= 0)
            {
                return (null, "The start is past the end of the title");
            }

            Directory.CreateDirectory(dir);

            // The picture and the shifted sound are made apart, since one ffmpeg reading the file twice
            // started the second input's audio seconds late
            var started =
                StartFfmpeg(job, AudioOffsetPlan.VideoArguments(inputPath, videoStreamIndex, audioStreamIndex, audioCodec, audioChannels, cut.Seek, cut.Start, offsetMs, dir))
                && StartFfmpeg(job, AudioOffsetPlan.AudioArguments(inputPath, audioStreamIndex, audioCodec, audioChannels, cut.Start, offsetMs, dir));
            if (!started)
            {
                return (null, job.IsKilled ? "Replaced by a newer stream" : "ffmpeg did not start");
            }

            _logger.LogInformation(
                "Audio offset {Offset} ms for {Device}: remuxing {Path} from {Start:0.###}s",
                offsetMs,
                deviceKey,
                inputPath,
                cut.Start);

            var waited = Stopwatch.StartNew();
            while (waited.Elapsed < FirstSegmentWait && !job.IsKilled)
            {
                // A remux that failed can still leave a playlist behind, with next to nothing in it
                if (job.AnyFailed)
                {
                    break;
                }

                // Read before the files are, so a remux that finishes in between still counts as ready
                var over = job.AllExited;
                if (await ReadyAsync(dir, cancellationToken).ConfigureAwait(false))
                {
                    ready = !job.IsKilled;
                    break;
                }

                if (over)
                {
                    break;
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }

            if (ready)
            {
                return (job, null);
            }

            if (job.IsKilled)
            {
                return (null, "Replaced by a newer stream");
            }

            _logger.LogWarning("Audio offset remux of {Path} made nothing to play: {Error}", inputPath, job.ErrorText());
            return (null, "The remux made nothing to play");
        }
        finally
        {
            // Nobody has the id of a stream that didn't start, a canceled request's included
            if (!ready)
            {
                Stop(id);
                job.Kill();
                TryDelete(dir);
            }
        }
    }

    // One stream per device: the device's older ones stop as the new one is listed
    private bool Register(AudioOffsetJob job)
    {
        List<AudioOffsetJob> replaced;
        lock (_registering)
        {
            if (_disposed)
            {
                return false;
            }

            replaced = _jobs.Values.Where(j => j.DeviceKey == job.DeviceKey).ToList();
            _jobs[job.Id] = job;
        }

        foreach (var old in replaced)
        {
            Stop(old.Id);
        }

        return true;
    }

    private bool StartFfmpeg(AudioOffsetJob job, List<string> arguments)
    {
        var psi = new ProcessStartInfo(_mediaEncoder.EncoderPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = job.Directory,
        };
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        var process = new Process { StartInfo = psi };
        process.ErrorDataReceived += (_, e) => job.AddError(e.Data);
        return Launch(job, process, process.BeginErrorReadLine);
    }

    // Starts a process as one of the job's. A job stopped in the meantime takes no more, and the process
    // goes with it
    private static bool Launch(AudioOffsetJob job, Process process, Action started)
    {
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                return false;
            }
        }
        catch
        {
            process.Dispose();
            throw;
        }

        started();
        return job.Add(process);
    }

    public bool Stop(string jobId)
    {
        if (!_jobs.TryRemove(jobId, out var job))
        {
            return false;
        }

        job.Kill();
        TryDelete(job.Directory);
        return true;
    }

    public void Dispose()
    {
        lock (_registering)
        {
            _disposed = true;
        }

        _sweep.Dispose();
        foreach (var id in _jobs.Keys.ToList())
        {
            Stop(id);
        }
    }

    /// <summary>
    /// Where to seek so the copied picture starts at or before <paramref name="target"/>, and where in the
    /// title that puts its first frame. Null when neither could be told, since a guess would put the sound,
    /// the subtitles and the client's clock out by as much as it's wrong.
    /// </summary>
    private async Task<(double Seek, double Start)?> FindFirstFrameAsync(AudioOffsetJob job, string inputPath, int videoStreamIndex, double target, CancellationToken cancellationToken)
    {
        if (target <= 0)
        {
            return (0, 0);
        }

        foreach (var seek in AudioOffsetPlan.SeekTries(target))
        {
            if (seek <= 0)
            {
                return (0, 0);
            }

            var start = await ReadFirstFrameAsync(job, AudioOffsetPlan.FirstFrameArguments(inputPath, videoStreamIndex, seek), cancellationToken).ConfigureAwait(false);
            if (job.IsKilled)
            {
                return null;
            }

            if (start <= target + 0.05)
            {
                return (seek, start.Value);
            }
        }

        return null;
    }

    private async Task<double?> ReadFirstFrameAsync(AudioOffsetJob job, List<string> arguments, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(_mediaEncoder.EncoderPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        // One of the job's processes, so it ends with the job when the request is canceled or replaced
        var process = new Process { StartInfo = psi };
        process.ErrorDataReceived += (_, _) => { };
        Task<string>? output = null;
        if (!Launch(job, process, () =>
        {
            process.BeginErrorReadLine();
            output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        }))
        {
            return null;
        }

        try
        {
            return AudioOffsetPlan.ParseFirstFrame(await output!.ConfigureAwait(false));
        }
        catch (Exception ex) when (job.IsKilled && ex is not OperationCanceledException)
        {
            // Stopped while it was being read
            return null;
        }
        finally
        {
            job.Finish(process);
        }
    }

    private void SweepIdle()
    {
        foreach (var job in _jobs.Values.Where(j => j.IdleFor > IdleLimit).ToList())
        {
            Stop(job.Id);
        }
    }

    private void ClearLeftovers()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear old audio offset streams in {Root}", Root);
        }
    }

    private void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete audio offset stream {Dir}", dir);
        }
    }

    /// <summary>
    /// Waits until a listed segment is whole and answers what to do with it. The playlist lists the whole
    /// stream from the start, so a player can ask for one that's still being made.
    /// </summary>
    public async Task<AudioOffsetSegment> WaitForSegmentAsync(AudioOffsetJob job, string name, CancellationToken cancellationToken)
    {
        if (AudioOffsetPlan.SegmentOf(name) is not { } segment || segment.Index >= AudioOffsetPlan.SegmentCount(job.TotalSeconds))
        {
            return AudioOffsetSegment.None;
        }

        var waited = Stopwatch.StartNew();
        while (!job.IsKilled)
        {
            // ffmpeg lists a segment once it's written, and closes its list when it's done
            var made = await ReadShared(Path.Combine(job.Directory, segment.Playlist), cancellationToken).ConfigureAwait(false);
            if (made.Contains(name, StringComparison.Ordinal))
            {
                return AudioOffsetSegment.Made;
            }

            if (job.AnyFailed || waited.Elapsed > SegmentWait)
            {
                return AudioOffsetSegment.None;
            }

            if (made.Contains("#EXT-X-ENDLIST", StringComparison.Ordinal))
            {
                return AudioOffsetPlan.MayBeMissing(segment.Index, job.TotalSeconds) ? AudioOffsetSegment.PastTheEnd : AudioOffsetSegment.None;
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }

        return AudioOffsetSegment.None;
    }

    // The master playlist exists, and the video and the audio each have a segment to play
    private static async Task<bool> ReadyAsync(string dir, CancellationToken cancellationToken)
    {
        var master = Path.Combine(dir, AudioOffsetPlan.PlaylistName);
        if (!File.Exists(master) || !AudioOffsetPlan.ListsVideo(await ReadShared(master, cancellationToken).ConfigureAwait(false)))
        {
            return false;
        }

        foreach (var name in AudioOffsetPlan.MediaPlaylists)
        {
            var path = Path.Combine(dir, name);
            if (!File.Exists(path) || !(await ReadShared(path, cancellationToken).ConfigureAwait(false)).Contains("#EXTINF", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<string> ReadShared(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }
}

public enum AudioOffsetSegment
{
    None,
    Made,
    PastTheEnd,
}

public sealed class AudioOffsetJob
{
    private readonly List<Process> _processes = new();
    private readonly Queue<string> _errors = new();
    private bool _killed;
    private long _lastTouch = Environment.TickCount64;

    public AudioOffsetJob(string id, Guid userId, string deviceKey, string directory)
    {
        Id = id;
        UserId = userId;
        DeviceKey = deviceKey;
        Directory = directory;
    }

    public string Id { get; }

    public Guid UserId { get; }

    public string DeviceKey { get; }

    public string Directory { get; }

    /// <summary>Where in the title the stream's first frame is, in seconds from the start of the file.</summary>
    public double StartSeconds { get; set; }

    /// <summary>How long the stream is, from its first frame to the end of the title.</summary>
    public double TotalSeconds { get; set; }

    /// <summary>True when one of the job's ffmpeg runs gave up, so the stream can't be played.</summary>
    public bool AnyFailed
    {
        get
        {
            lock (_processes)
            {
                return _processes.Any(p => p.HasExited && p.ExitCode != 0);
            }
        }
    }

    /// <summary>True when every ffmpeg run is over, so nothing more will be made.</summary>
    public bool AllExited
    {
        get
        {
            lock (_processes)
            {
                return _processes.Count > 0 && _processes.All(p => p.HasExited);
            }
        }
    }

    /// <summary>True once the job was stopped, by its client, a newer stream or the server.</summary>
    public bool IsKilled
    {
        get
        {
            lock (_processes)
            {
                return _killed;
            }
        }
    }

    /// <summary>Takes on a running process, or ends it and answers false when the job was already stopped.</summary>
    public bool Add(Process process)
    {
        lock (_processes)
        {
            if (!_killed)
            {
                _processes.Add(process);
                return true;
            }
        }

        End(process);
        return false;
    }

    /// <summary>Lets go of a process the job is done with, ending it if it still runs.</summary>
    public void Finish(Process process)
    {
        lock (_processes)
        {
            if (!_processes.Remove(process))
            {
                return;
            }
        }

        End(process);
    }

    public TimeSpan IdleFor => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastTouch));

    public void Touch() => Interlocked.Exchange(ref _lastTouch, Environment.TickCount64);

    public void AddError(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_errors)
        {
            _errors.Enqueue(line);
            while (_errors.Count > 20)
            {
                _errors.Dequeue();
            }
        }
    }

    public string ErrorText()
    {
        lock (_errors)
        {
            return string.Join('\n', _errors);
        }
    }

    public void Kill()
    {
        List<Process> processes;
        lock (_processes)
        {
            _killed = true;
            processes = _processes.ToList();
            _processes.Clear();
        }

        foreach (var process in processes)
        {
            End(process);
        }
    }

    private static void End(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone
        }
        finally
        {
            process.Dispose();
        }
    }
}
