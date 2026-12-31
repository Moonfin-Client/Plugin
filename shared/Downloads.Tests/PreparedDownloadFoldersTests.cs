using System;
using System.Collections.Generic;
using System.IO;
using Moonfin.LiveTv;
using Xunit;

namespace Moonfin.Downloads.Tests;

// Review findings on the pull request: a download's file stayed on disk when the transcode
// folder moved before the download was removed, and when Windows refused the removal while a
// browser was still reading the file.
public sealed class PreparedDownloadFoldersTests : IDisposable
{
    private const string JobId = "385832b107c24171bf8160e641aa7993";

    private readonly string _transcodes = Path.Combine(Path.GetTempPath(), "moonbase-folders-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _failures = new();
    private readonly string _record;
    private readonly PreparedDownloadFolders _folders;

    public PreparedDownloadFoldersTests()
    {
        _record = Path.Combine(_transcodes, "plugin-data", "prepared-download-folders.json");
        _folders = Restart();
    }

    public void Dispose()
    {
        if (Directory.Exists(_transcodes))
        {
            Directory.Delete(_transcodes, recursive: true);
        }
    }

    [Fact]
    public void AFolderIsRemovedFromWhereItWasMadeAfterTheTranscodeFolderMoves()
    {
        var before = Path.Combine(_transcodes, "transcodes", "moonbase-downloads");
        var folder = _folders.Create(before, JobId);
        File.WriteAllBytes(Path.Combine(folder, "Test Film (2020).mkv"), new byte[4096]);
        _folders.Create(Path.Combine(_transcodes, "transcodes-moved", "moonbase-downloads"), "e11a763403f74ccdbc81a3f253c0d9f0");

        _folders.Delete(JobId);

        Assert.False(Directory.Exists(Path.Combine(before, JobId)));
    }

    [Fact]
    public void AFolderThatCouldNotBeRemovedIsRemovedOnALaterSweep()
    {
        var folder = _folders.Create(Path.Combine(_transcodes, "moonbase-downloads"), JobId);
        var reader = RefuseRemoval(folder);

        _folders.Delete(JobId);
        _folders.RetryFailed();

        Assert.True(Directory.Exists(folder));
        Assert.Equal(new[] { folder }, _failures);

        AllowRemoval(folder, reader);
        _folders.RetryFailed();

        Assert.False(Directory.Exists(folder));
    }

    // Review finding on the pull request: when the cleanup at start failed, a later sweep
    // deleted the whole downloads folder, with the downloads made since.
    [Fact]
    public void ALeftoverFolderIsRetriedWithoutTheDownloadsMadeSince()
    {
        var root = Path.Combine(_transcodes, "moonbase-downloads");
        var leftover = Path.Combine(root, "0c1e9a3b1f8d4b6e9d2a7c5f3e1b8a4d");
        Directory.CreateDirectory(leftover);
        var reader = RefuseRemoval(leftover);

        _folders.DeleteLeftovers(root);
        var ready = _folders.Create(root, JobId);
        File.WriteAllBytes(Path.Combine(ready, "Test Film (2020).mkv"), new byte[4096]);
        AllowRemoval(leftover, reader);
        _folders.RetryFailed();

        Assert.False(Directory.Exists(leftover));
        Assert.True(File.Exists(Path.Combine(ready, "Test Film (2020).mkv")));
    }

    // Review finding on the pull request: a folder whose parent could not be searched read as
    // already gone, so it was never tried again. The test takes the permission away with Unix
    // file modes, which Windows does not have.
    [Fact]
    public void AFolderThatCouldNotBeReachedIsTriedAgain()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(_transcodes, "moonbase-downloads");
        var folder = _folders.Create(root, JobId);
        File.WriteAllBytes(Path.Combine(folder, "Test Film (2020).mkv"), new byte[4096]);
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        _folders.Delete(JobId);
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _folders.RetryFailed();

        Assert.Equal(new[] { folder }, _failures);
        Assert.False(Directory.Exists(folder));
    }

    // Review finding on the pull request: when the downloads folder could not be listed at
    // start, its leftovers were never looked for again. Unix file modes, which Windows does not
    // have, take the listing away while still letting a download make its folder.
    [Fact]
    public void ALeftoverInAFolderThatCouldNotBeListedIsRemovedOnALaterSweep()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(_transcodes, "moonbase-downloads");
        var leftover = Path.Combine(root, "0c1e9a3b1f8d4b6e9d2a7c5f3e1b8a4d");
        Directory.CreateDirectory(leftover);
        File.SetUnixFileMode(root, UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        _folders.DeleteLeftovers(root);
        var ready = _folders.Create(root, JobId);
        File.WriteAllBytes(Path.Combine(ready, "Test Film (2020).mkv"), new byte[4096]);
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _folders.RetryFailed();

        Assert.Equal(new[] { root }, _failures);
        Assert.False(Directory.Exists(leftover));
        Assert.True(File.Exists(Path.Combine(ready, "Test Film (2020).mkv")));
    }

    [Fact]
    public void ADownloadLeftInAnEarlierTranscodeFolderByACrashIsRemovedAtTheNextStart()
    {
        var before = Path.Combine(_transcodes, "transcodes", "moonbase-downloads");
        var after = Path.Combine(_transcodes, "transcodes-moved", "moonbase-downloads");
        var kept = _folders.Create(before, JobId);
        File.WriteAllBytes(Path.Combine(kept, "Test Film (2020).mkv"), new byte[4096]);
        _folders.Create(after, "e11a763403f74ccdbc81a3f253c0d9f0");

        Restart().DeleteLeftovers(after);

        Assert.False(Directory.Exists(kept));
        Assert.Empty(_failures);
    }

    [Fact]
    public void AnEarlierTranscodeFolderIsCleanedAgainAtEachStartUntilItsCleanupSucceeds()
    {
        var before = Path.Combine(_transcodes, "transcodes", "moonbase-downloads");
        var after = Path.Combine(_transcodes, "transcodes-moved", "moonbase-downloads");
        var kept = _folders.Create(before, JobId);
        var reader = RefuseRemoval(kept);
        _folders.Create(after, "e11a763403f74ccdbc81a3f253c0d9f0");

        Restart().DeleteLeftovers(after);
        AllowRemoval(kept, reader);
        Restart().DeleteLeftovers(after);

        Assert.False(Directory.Exists(kept));
    }

    [Fact]
    public void AnEarlierTranscodeFolderIsNotTouchedAgainOnceItIsClean()
    {
        var before = Path.Combine(_transcodes, "transcodes", "moonbase-downloads");
        var after = Path.Combine(_transcodes, "transcodes-moved", "moonbase-downloads");
        _folders.Create(before, JobId);
        _folders.Create(after, "e11a763403f74ccdbc81a3f253c0d9f0");
        Restart().DeleteLeftovers(after);
        var later = Path.Combine(before, "0c1e9a3b1f8d4b6e9d2a7c5f3e1b8a4d");
        Directory.CreateDirectory(later);

        Restart().DeleteLeftovers(after);

        Assert.True(Directory.Exists(later));
    }

    [Fact]
    public void ADownloadStillStartsWhenItsFolderCannotBeRecorded()
    {
        Directory.CreateDirectory(_transcodes);
        File.WriteAllText(Path.Combine(_transcodes, "plugin-data"), string.Empty);
        var folders = Restart();

        var folder = folders.Create(Path.Combine(_transcodes, "moonbase-downloads"), JobId);

        Assert.True(Directory.Exists(folder));
        Assert.Equal(new[] { _record }, _failures);
    }

    private PreparedDownloadFolders Restart() => new(new PlainStateFile(), _record, (folder, _) => _failures.Add(folder));

    // Windows refuses while a reader holds a file; elsewhere a folder without write permission
    // refuses the same way.
    private static FileStream? RefuseRemoval(string folder)
    {
        var file = Path.Combine(folder, "Test Film (2020).mkv");
        File.WriteAllBytes(file, new byte[4096]);
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return null;
    }

    private static void AllowRemoval(string folder, FileStream? reader)
    {
        reader?.Dispose();
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private sealed class PlainStateFile : IStateFile
    {
        public T? Read<T>(string path, Func<string, T?> parse)
            where T : class => File.Exists(path) ? parse(File.ReadAllText(path)) : null;

        public void Write(string path, string contents) => File.WriteAllText(path, contents);
    }
}
