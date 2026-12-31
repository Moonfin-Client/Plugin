using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Moonfin.LiveTv;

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
    private readonly HashSet<string> _roots;
    private readonly IStateFile _stateFile;
    private readonly string _record;
    private readonly Action<string, Exception> _failure;

    public PreparedDownloadFolders(IStateFile stateFile, string record, Action<string, Exception> failure)
    {
        _stateFile = stateFile;
        _record = record;
        _failure = failure;
        _roots = new HashSet<string>(
            stateFile.Read(record, json => JsonSerializer.Deserialize<List<string>>(json)) ?? new List<string>(),
            StringComparer.Ordinal);
    }

    /// <summary>Makes a download's folder under the transcode folder as it is now.</summary>
    public string Create(string root, string jobId)
    {
        var folder = Path.Combine(root, jobId);

        // Made and recorded under one lock: a search for leftovers that lists the folder then
        // finds it recorded, and a removal finds either the folder or no record. A removal with
        // no record leaves the folder to the one after ffmpeg starts.
        Exception? unrecorded = null;
        lock (_gate)
        {
            if (!_roots.Contains(root))
            {
                unrecorded = SaveRootsLocked(_roots.Append(root));
                if (unrecorded is null)
                {
                    _roots.Add(root);
                }
            }

            Directory.CreateDirectory(folder);
            _folders[jobId] = folder;
        }

        if (unrecorded is not null)
        {
            _failure(_record, unrecorded);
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

    /// <summary>Removes what earlier runs left in the transcode folder and in every earlier one.</summary>
    public void DeleteLeftovers(string current)
    {
        List<string> earlier;
        lock (_gate)
        {
            earlier = _roots.Where(saved => saved != current).ToList();
        }

        DeleteLeftoversIn(current);
        var clean = new List<string>();
        foreach (var saved in earlier)
        {
            DeleteLeftoversIn(saved);
            if (DeleteEmpty(saved))
            {
                clean.Add(saved);
            }
        }

        if (clean.Count == 0)
        {
            return;
        }

        Exception? unrecorded;
        lock (_gate)
        {
            unrecorded = SaveRootsLocked(_roots.Except(clean));
            if (unrecorded is null)
            {
                _roots.ExceptWith(clean);
            }
        }

        if (unrecorded is not null)
        {
            _failure(_record, unrecorded);
        }
    }

    private void DeleteLeftoversIn(string root)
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
                _failure(root, ex);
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

    private static bool DeleteEmpty(string folder)
    {
        try
        {
            Directory.Delete(folder);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private Exception? SaveRootsLocked(IEnumerable<string> roots)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_record)!);
            _stateFile.Write(_record, JsonSerializer.Serialize(roots.ToList()));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex;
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
                _failure(folder, ex);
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

        unlisted.ForEach(DeleteLeftoversIn);
        failed.ForEach(DeleteTree);
    }
}
