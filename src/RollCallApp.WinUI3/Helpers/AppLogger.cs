using System.Text;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Lightweight, bounded, thread-safe file logger under %LocalAppData%\RollCall\logs\rollcall.log.
/// Creates the directory lazily on first write and never throws.
/// </summary>
internal static class AppLogger
{
    private const long MaxLogBytes = 256L * 1024;
    private static readonly object Sync = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string LogFilePath => ResolveLogFilePath();

    public static void Info(string context, string message) => Write("INFO", context, message, null);

    public static void Warn(string context, string message, Exception? ex = null) => Write("WARN", context, message, ex);

    public static void Error(string context, string message, Exception? ex = null) => Write("ERROR", context, message, ex);

    private static string ResolveLogFilePath()
    {
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                return Path.Combine(localAppData, "RollCall", "logs", "rollcall.log");
            }
        }
        catch (Exception)
        {
            // AppLogger path resolution must never throw.
        }

        return Path.Combine(Path.GetTempPath(), "RollCall", "rollcall.log");
    }

    private static void Write(string level, string context, string message, Exception? ex)
    {
        try
        {
            string logPath = ResolveLogFilePath();
            string? dir = Path.GetDirectoryName(logPath);
            if (string.IsNullOrEmpty(dir))
            {
                return;
            }

            var sb = new StringBuilder(160);
            sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"));
            sb.Append(" [").Append(level).Append("] ");
            sb.Append(string.IsNullOrWhiteSpace(context) ? "App" : context);
            sb.Append(": ").Append(message ?? string.Empty);
            if (ex is not null)
            {
                sb.AppendLine();
                sb.Append("  ").Append(ex.GetType().FullName).Append(" (0x").Append(ex.HResult.ToString("X8")).Append("): ").Append(ex.Message);
                if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                {
                    sb.AppendLine();
                    sb.Append(ex.StackTrace);
                }
            }

            sb.AppendLine();
            string line = sb.ToString();

            lock (Sync)
            {
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var info = new FileInfo(logPath);
                if (info.Exists && info.Length > MaxLogBytes)
                {
                    string rotated = logPath + ".1";
                    File.Move(logPath, rotated, overwrite: true);
                }

                File.AppendAllText(logPath, line, Utf8NoBom);
            }
        }
        catch (Exception)
        {
            // Logging must never crash the application.
        }
    }
}
