using System;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Romm;

/// <summary>
/// Keeps the last good snapshot of a RomM library. Requests read the snapshot without waiting
/// on RomM, a stale one is refreshed in the background, and a failed refresh keeps the old
/// snapshot, so RomM going offline never empties the library (or its cached artwork).
/// </summary>
public sealed class RommInventory
{
    private readonly Func<CancellationToken, Task<RommSnapshot>> _load;
    private readonly RommSnapshotStore? _store;
    private readonly TimeSpan _maxAge;
    private readonly TimeSpan _retryAfterFailure;
    private readonly TimeSpan _firstLoadWait;
    private readonly TimeSpan _loadTimeout;
    private readonly object _gate = new object();
    private RommSnapshot? _snapshot;
    private string? _signature;
    private string? _savedSignature;
    private Task? _refresh;
    private bool _loadedOnce;
    private readonly Task _restored;
    private DateTime _lastFailureUtc = DateTime.MinValue;

    public RommInventory(
        Func<CancellationToken, Task<RommSnapshot>> load,
        TimeSpan? maxAge = null,
        TimeSpan? retryAfterFailure = null,
        TimeSpan? firstLoadWait = null,
        TimeSpan? loadTimeout = null,
        RommSnapshotStore? store = null)
    {
        _load = load;
        _store = store;
        _maxAge = maxAge ?? TimeSpan.FromMinutes(5);
        _retryAfterFailure = retryAfterFailure ?? TimeSpan.FromSeconds(30);
        _firstLoadWait = firstLoadWait ?? TimeSpan.FromSeconds(10);
        // Each RomM request has its own timeout, so this only bounds a load that keeps answering.
        // A large library takes a while: 72,000 games is about 145 pages of 5 MB each.
        _loadTimeout = loadTimeout ?? TimeSpan.FromMinutes(15);

        // The last good snapshot from disk serves the first request; it is old enough that Get
        // starts a refresh immediately, so the library is fresh once RomM answers. It is read in
        // the background: a large library's cache takes a moment to parse, and the caller holds
        // the source's lock.
        _restored = store == null ? Task.CompletedTask : Task.Run(() => Restore(store));
    }

    private void Restore(RommSnapshotStore store)
    {
        var persisted = store.Load();
        if (persisted == null)
        {
            return;
        }

        var signature = persisted.ContentSignature();
        lock (_gate)
        {
            // A load from RomM that beat the disk is newer.
            if (_snapshot != null)
            {
                return;
            }

            _signature = signature;
            _savedSignature = signature;
            Volatile.Write(ref _snapshot, persisted);
        }
    }

    /// <summary>Raised after a load that changed what clients see, including the first one.</summary>
    public event Action? Changed;

    public RommSnapshot? Current => Volatile.Read(ref _snapshot);

    /// <summary>
    /// Waits, up to the first-load wait, for the disk cache to be read, so a caller checking
    /// <see cref="Current"/> right after a restart sees the cached library rather than none.
    /// </summary>
    public async Task WaitForRestoreAsync()
    {
        if (!_restored.IsCompleted)
        {
            await Task.WhenAny(_restored, Task.Delay(_firstLoadWait)).ConfigureAwait(false);
        }
    }

    public string? LastError { get; private set; }

    /// <summary>
    /// The current snapshot. When none has loaded yet this waits briefly for the first load,
    /// so the first browse after a restart still lists games.
    /// </summary>
    public RommSnapshot? Get()
    {
        if (Current == null && !_restored.IsCompleted)
        {
            // The disk cache is the fastest first answer there is.
            _restored.Wait(_firstLoadWait);
        }

        var snapshot = Current;
        var pending = snapshot == null || DateTime.UtcNow - snapshot.LoadedUtc > _maxAge
            ? StartRefresh()
            : null;
        if (snapshot != null || pending == null)
        {
            return snapshot;
        }

        try
        {
            pending.Wait(_firstLoadWait);
        }
        catch (AggregateException)
        {
            // RefreshCoreAsync records its own failure. The caller just sees no snapshot.
        }

        return Current;
    }

    /// <summary>
    /// Starts a background load unless one is running or the last one failed moments ago.
    /// Returns the running load, or null when none was started.
    /// </summary>
    public Task? StartRefresh()
    {
        lock (_gate)
        {
            if (_refresh != null)
            {
                return _refresh;
            }

            if (DateTime.UtcNow - _lastFailureUtc < _retryAfterFailure)
            {
                return null;
            }

            _refresh = Task.Run(RefreshCoreAsync);
            return _refresh;
        }
    }

    private async Task RefreshCoreAsync()
    {
        var changed = false;
        try
        {
            using var timeout = new CancellationTokenSource(_loadTimeout);
            var loaded = await _load(timeout.Token).ConfigureAwait(false);
            var signature = loaded.ContentSignature();
            lock (_gate)
            {
                // The first load from RomM always counts as a change: a snapshot restored from
                // disk was installed without one, and listeners (artwork reconciliation, linked
                // users' views) still need to hear the library is there.
                changed = !_loadedOnce || !string.Equals(signature, _signature, StringComparison.Ordinal);
                _loadedOnce = true;
                _signature = signature;
                Volatile.Write(ref _snapshot, loaded);
            }

            LastError = null;
            // Compared with what was last written, not last loaded, so a failed write is retried
            // by the next refresh even when RomM's content hasn't changed since.
            if (_store != null && (!string.Equals(signature, _savedSignature, StringComparison.Ordinal) || !_store.Exists))
            {
                try
                {
                    _store.Save(loaded);
                    _savedSignature = signature;
                }
                catch (Exception)
                {
                    // A cache write must not turn a good load into a failed one.
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex is OperationCanceledException ? "RomM didn't answer in time" : ex.Message;
            _lastFailureUtc = DateTime.UtcNow;
        }
        finally
        {
            lock (_gate)
            {
                _refresh = null;
            }
        }

        if (changed)
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception)
            {
                // A listener failing must not turn a good load into a failed one.
            }
        }
    }
}
