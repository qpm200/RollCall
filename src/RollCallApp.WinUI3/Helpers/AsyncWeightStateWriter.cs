#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using RollCallCore;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Serialized, coalescing (latest-wins) background writer for weight-state JSON persistence.
/// Guarantees exclusive file I/O and monotonic snapshot ordering even when <see cref="Flush"/>
/// times out waiting on a slow background write.
/// Kept compatible with net6.0 linked compilation in RollCallCore.Tests.
/// </summary>
internal sealed class AsyncWeightStateWriter
{
    private readonly IWeightStateStore _store;
    private readonly string _fallbackPath;
    private readonly Action<string, Exception>? _onError;
    private readonly object _queueSync = new();
    private readonly object _writeSync = new();

    private string _currentPath;
    private DynamicWeightSnapshot? _pendingSnapshot;
    private long _pendingSequence;
    private long _nextSequence;
    private long _lastCommittedSequence;
    private Task? _workerTask;

    public AsyncWeightStateWriter(
        IWeightStateStore store,
        string initialPath,
        string fallbackPath,
        Action<string, Exception>? onError = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _currentPath = initialPath ?? throw new ArgumentNullException(nameof(initialPath));
        _fallbackPath = fallbackPath ?? throw new ArgumentNullException(nameof(fallbackPath));
        _onError = onError;
    }

    public string CurrentPath
    {
        get
        {
            lock (_writeSync)
            {
                return _currentPath;
            }
        }
    }

    public void UpdatePath(string newPath)
    {
        if (string.IsNullOrWhiteSpace(newPath))
        {
            return;
        }

        lock (_writeSync)
        {
            _currentPath = newPath;
        }
    }

    public void EnqueueSave(DynamicWeightSnapshot snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        lock (_queueSync)
        {
            _pendingSnapshot = snapshot;
            _pendingSequence = ++_nextSequence;
            if (_workerTask is null || _workerTask.IsCompleted)
            {
                _workerTask = Task.Run(DrainQueue);
            }
        }
    }

    public void Flush(DynamicWeightSnapshot? finalSnapshot = null, int timeoutMs = 1500)
    {
        Task? workerToWait;
        if (finalSnapshot is not null)
        {
            EnqueueSave(finalSnapshot);
        }

        lock (_queueSync)
        {
            workerToWait = _workerTask;
        }

        if (workerToWait is not null)
        {
            try
            {
                workerToWait.Wait(timeoutMs);
            }
            catch (AggregateException)
            {
                // Write errors are handled and reported inside WriteWithFallback.
            }
        }

        DynamicWeightSnapshot? remaining;
        long remainingSeq;
        lock (_queueSync)
        {
            remaining = _pendingSnapshot;
            remainingSeq = _pendingSequence;
            _pendingSnapshot = null;
        }

        if (remaining is not null)
        {
            WriteWithFallback(remaining, remainingSeq);
        }
    }

    private void DrainQueue()
    {
        while (true)
        {
            DynamicWeightSnapshot? next;
            long seq;
            lock (_queueSync)
            {
                next = _pendingSnapshot;
                seq = _pendingSequence;
                _pendingSnapshot = null;
                if (next is null)
                {
                    return;
                }
            }

            WriteWithFallback(next, seq);
        }
    }

    private void WriteWithFallback(DynamicWeightSnapshot snapshot, long sequence)
    {
        lock (_writeSync)
        {
            if (sequence <= _lastCommittedSequence)
            {
                return;
            }

            string targetPath = _currentPath;
            try
            {
                _store.Save(targetPath, snapshot);
                _lastCommittedSequence = sequence;
                return;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (string.IsNullOrWhiteSpace(_fallbackPath) ||
                    string.Equals(targetPath, _fallbackPath, StringComparison.OrdinalIgnoreCase))
                {
                    _onError?.Invoke($"Failed to save weight state to '{targetPath}'.", ex);
                    return;
                }

                try
                {
                    _store.Save(_fallbackPath, snapshot);
                    _currentPath = _fallbackPath;
                    _lastCommittedSequence = sequence;
                }
                catch (Exception fallbackEx)
                {
                    _onError?.Invoke($"Failed to save weight state to primary '{targetPath}' and fallback '{_fallbackPath}'.", fallbackEx);
                }
            }
            catch (Exception ex)
            {
                _onError?.Invoke($"Unexpected error saving weight state to '{targetPath}'.", ex);
            }
        }
    }
}
