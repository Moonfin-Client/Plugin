using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Moonfin.Downloads;

/// <summary>
/// Each download's folder, removed from where it was made even after the transcode folder
/// moves. A removal that fails, as on Windows while a response still holds the file open, is
/// tried again on each sweep until it succeeds.
/// </summary>
public sealed class PreparedDownloadFolders
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _folders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly Action<string, Exception> _firstFailure;

    /// <param name="firstFailure">Told once about each folder that could not be removed.</param>
    public PreparedDownloadFolders(Action<string, Exception> firstFailure)
    {
        _firstFailure = firstFailure;
    }

    /// <summary>Makes a download's folder under the transcode folder as it is now.</summary>
    public string Create(string root, string jobId)
    {
        var folder = Path.Combine(root, jobId);
        Directory.CreateDirectory(folder);
        lock (_gate)
        {
            _folders[jobId] = folder;
        }

        return folder;
    }

    public void Delete(string jobId)
    {
        string? folder;
        lock (_gate)
        {
            if (!_folders.TryGetValue(jobId, out folder))
            {
                return;
            }

            _folders.Remove(jobId);
        }

        DeleteTree(folder);
    }

    /// <summary>Removes a folder and everything in it, or keeps it for the next sweep.</summary>
    public void DeleteTree(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            lock (_gate)
            {
                _failed.Remove(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool first;
            lock (_gate)
            {
                first = _failed.Add(folder);
            }

            if (first)
            {
                _firstFailure(folder, ex);
            }
        }
    }

    public void RetryFailed()
    {
        List<string> failed;
        lock (_gate)
        {
            failed = _failed.ToList();
        }

        failed.ForEach(DeleteTree);
    }
}
