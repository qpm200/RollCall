using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// User-session-scoped single-instance guard for the normal MainWindow mode.
/// Secondary launches silently signal the existing instance over a local named pipe and exit.
/// </summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    private const string WakePayload = "WAKE";

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public event Action? WakeRequested;

    private SingleInstanceGuard(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
        _ = Task.Run(() => RunWakeListenerAsync(_cts.Token));
    }

    public static bool TryAcquire(out SingleInstanceGuard? guard)
    {
        guard = null;
        string userTag = ComputeUserScopeTag();
        string mutexName = $"Local\\RollCall.WinUI3.Main.{userTag}";
        string pipeName = $"RollCall.WinUI3.Wake.{userTag}";

        try
        {
            var mutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
            if (createdNew)
            {
                guard = new SingleInstanceGuard(mutex, pipeName);
                return true;
            }

            mutex.Dispose();
            TrySignalExistingInstance(pipeName);
            return false;
        }
        catch
        {
            // Never block startup if mutex creation fails in a restricted sandbox
            return true;
        }
    }

    private static void TrySignalExistingInstance(string pipeName)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(350);
            byte[] bytes = Encoding.UTF8.GetBytes(WakePayload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch
        {
        }
    }

    private async Task RunWakeListenerAsync(CancellationToken ct)
    {
        byte[] buffer = new byte[32];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                int read = await server.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read > 0)
                {
                    string msg = Encoding.UTF8.GetString(buffer, 0, read);
                    if (msg.Contains(WakePayload, StringComparison.Ordinal))
                    {
                        try
                        {
                            WakeRequested?.Invoke();
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(150, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static string ComputeUserScopeTag()
    {
        string scope = $"{Environment.UserDomainName}\\{Environment.UserName}".ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(scope));
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
        try { _mutex.ReleaseMutex(); } catch { }
        try { _mutex.Dispose(); } catch { }
    }
}
