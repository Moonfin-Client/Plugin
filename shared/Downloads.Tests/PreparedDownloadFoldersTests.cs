using System;
using System.Collections.Generic;
using System.IO;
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
    private readonly PreparedDownloadFolders _folders;

    public PreparedDownloadFoldersTests()
    {
        _folders = new PreparedDownloadFolders((folder, _) => _failures.Add(folder));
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
        var file = Path.Combine(folder, "Test Film (2020).mkv");
        File.WriteAllBytes(file, new byte[4096]);

        // Windows refuses while a reader holds the file; elsewhere a folder without write
        // permission refuses the same way.
        var reader = OperatingSystem.IsWindows() ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        _folders.Delete(JobId);
        _folders.RetryFailed();

        Assert.True(Directory.Exists(folder));
        Assert.Equal(new[] { folder }, _failures);

        reader?.Dispose();
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _folders.RetryFailed();

        Assert.False(Directory.Exists(folder));
    }
}
