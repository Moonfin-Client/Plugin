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
    private readonly HashSet<string> _unlisted = new(StringComparer.Ordinal);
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

        // Made and recorded under one lock: a search for leftovers that lists the folder then
        // finds it recorded, and a removal finds either the folder or no record. A removal with
        // no record leaves the folder to the one after ffmpeg starts.
        lock (_gate)
        {
            Directory.CreateDirectory(folder);
            _folders[jobId] = folder;
        }

        return folder;
    }

    /// <summary>Where a download's folder was made, or null when it has none.</summary>
    public string? FolderOf(string jobId)
    {
        lock (_gate)
        {
            return _folders.TryGetValue(jobId, out var folder) ? folder : null;
        }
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

    /// <summary>Removes the folders a run before this one left under the transcode folder.</summary>
    public void DeleteLeftovers(string root)
    {
        string[] leftovers;
        try
        {
            if (!Directory.Exists(root))
            {
                return;
            }

            leftovers = Directory.GetDirectories(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool first;
            lock (_gate)
            {
                first = _unlisted.Add(root);
            }

            if (first)
            {
                _firstFailure(root, ex);
            }

            return;
        }

        lock (_gate)
        {
            _unlisted.Remove(root);
        }

        // One folder at a time, never the root: a failed folder is retried on its own, and a
        // retry of the root would delete the downloads made since.
        foreach (var folder in leftovers)
        {
            bool live;
            lock (_gate)
            {
                live = _folders.ContainsKey(Path.GetFileName(folder));
            }

            if (!live)
            {
                DeleteTree(folder);
            }
        }
    }

    /// <summary>Removes a folder and everything in it, or keeps it for the next sweep.</summary>
    private void DeleteTree(string folder)
    {
        // Directory.Exists answers false when it cannot look, so only Delete tells a folder
        // that is gone from one it may not reach.
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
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

            return;
        }

        lock (_gate)
        {
            _failed.Remove(folder);
        }
    }

    public void RetryFailed()
    {
        List<string> unlisted;
        List<string> failed;
        lock (_gate)
        {
            unlisted = _unlisted.ToList();
            failed = _failed.ToList();
        }

        unlisted.ForEach(DeleteLeftovers);
        failed.ForEach(DeleteTree);
    }
}
