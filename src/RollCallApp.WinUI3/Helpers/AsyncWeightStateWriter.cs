#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using RollCallCore;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Serialized, coalescing (latest-wins) background writer for weight-state JSON persistence.
/// Prevents synchronous disk writes on the UI thread while preserving durability on shutdown via <see cref="Flush"/>.
/// Kept compatible with net6.0 linked compilation in RollCallCore.Tests.
/// </summary>
internal sealed class AsyncWeightStateWriter
{
    private readonly IWeightStateStore _store;
    private readonly string _fallbackPath;
    private readonly Action<string, Exception>? _onError;
    private readonly object _sync = new();

    private string _currentPath;
    private DynamicWeightSnapshot? _pendingSnapshot;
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
            lock (_sync)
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

        lock (_sync)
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

        lock (_sync)
        {
            _pendingSnapshot = snapshot;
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

        lock (_sync)
        {
            workerToWait = _workerTask;
        }

        if (workerToWait is not null)
        {
            try
            {
                workerToWait.Wait(timeoutMs);
            }
            catch
            {
                // Write errors are handled and reported inside WriteWithFallback.
            }
        }

        DynamicWeightSnapshot? remaining;
        lock (_sync)
        {
            remaining = _pendingSnapshot;
            _pendingSnapshot = null;
        }

        DynamicWeightSnapshot? fallbackFlush = remaining ?? (workerToWait is not null && !workerToWait.IsCompleted ? finalSnapshot : null);
        if (fallbackFlush is not null)
        {
            WriteWithFallback(fallbackFlush);
        }
    }

    private void DrainQueue()
    {
        while (true)
        {
            DynamicWeightSnapshot? next;
            lock (_sync)
            {
                next = _pendingSnapshot;
                _pendingSnapshot = null;
                if (next is null)
                {
                    return;
                }
            }

            WriteWithFallback(next);
        }
    }

    private void WriteWithFallback(DynamicWeightSnapshot snapshot)
    {
        string targetPath = CurrentPath;
        try
        {
            _store.Save(targetPath, snapshot);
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
                UpdatePath(_fallbackPath);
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
