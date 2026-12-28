using System.Reflection;
using RollCallApp.WinUI3.Helpers;
using RollCallCore;

namespace RollCallApp.WinUI3.Setup;

/// <summary>
/// Slim application facade over <see cref="InstallPathGuard"/>, <see cref="RosterSourceLoader"/>,
/// <see cref="InstallerTransactionService"/>, and <see cref="WindowsShellIntegration"/>.
/// </summary>
internal static class InstallerEngine
{
    public const string AppDisplayName = InstallConstants.AppDisplayName;
    public const string AppShortName = InstallConstants.AppShortName;
    public const string AppPublisher = InstallConstants.AppPublisher;
    public const string AppExeName = InstallConstants.AppExeName;
    public const string RosterFileName = InstallConstants.RosterFileName;
    public const string RosterBackupFileName = InstallConstants.RosterBackupFileName;
    public const string WeightStateFileName = InstallConstants.WeightStateFileName;
    public const string SettingsFileName = InstallConstants.SettingsFileName;
    public const string FontMetricsFileName = InstallConstants.FontMetricsFileName;
    public const string InstallManifestFileName = InstallConstants.InstallManifestFileName;
    public const string InstallManifestHeader = InstallConstants.InstallManifestHeader;
    public const string UninstallRegistryKeyPath = InstallConstants.UninstallRegistryKeyPath;

    public static string AppVersion { get; } = ResolveAppVersion();

    private static readonly InstallerTransactionService TransactionService = new(
        WindowsShellIntegration.Instance,
        AppVersion,
        LogDiagnostic);

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppShortName);

    public static string UserDefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppShortName);

    public static string PreferredDefaultInstallDirectory =>
        IsRunningAsAdministrator() ? DefaultInstallDirectory : UserDefaultInstallDirectory;

    public static bool IsRunningAsAdministrator() =>
        WindowsShellIntegration.Instance.IsRunningAsAdministrator();

    public static bool TryRestartElevated(string arguments) =>
        WindowsShellIntegration.Instance.TryRestartElevated(arguments);

    public static bool CanWriteToDirectory(string? directory) =>
        InstallPathGuard.CanWriteToDirectory(directory);

    public static bool ValidateInstallDirectory(string? rawPath, out string normalizedPath, out string? error) =>
        InstallPathGuard.ValidateInstallDirectory(rawPath, out normalizedPath, out error, LogDiagnostic);

    public static Task<RosterPreviewResult> FetchRosterFromUrlAsync(string url, CancellationToken ct) =>
        RosterSourceLoader.FetchFromUrlAsync(url, ct, LogDiagnostic);

    public static RosterPreviewResult LoadRosterFromLocalFile(string filePath) =>
        RosterSourceLoader.LoadFromLocalFile(filePath, LogDiagnostic);

    public static Task<InstallResult> InstallAsync(
        InstallOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        IInstallerSystemIntegration integration = options.SkipSystemIntegration
            ? NoOpInstallerSystemIntegration.Instance
            : WindowsShellIntegration.Instance;

        var runner = ReferenceEquals(integration, WindowsShellIntegration.Instance)
            ? TransactionService
            : new InstallerTransactionService(integration, AppVersion, LogDiagnostic);
        return runner.InstallAsync(options, progress, ct);
    }

    public static Task<(bool Success, string? ErrorMessage)> UninstallAsync(
        string installDir,
        bool keepRoster,
        bool skipSystemIntegration = false,
        bool scheduleSelfCleanup = true)
    {
        IInstallerSystemIntegration integration = skipSystemIntegration
            ? NoOpInstallerSystemIntegration.Instance
            : WindowsShellIntegration.Instance;

        var runner = ReferenceEquals(integration, WindowsShellIntegration.Instance)
            ? TransactionService
            : new InstallerTransactionService(integration, AppVersion, LogDiagnostic);
        return runner.UninstallAsync(installDir, keepRoster, skipSystemIntegration, scheduleSelfCleanup);
    }

    private static string ResolveAppVersion()
    {
        Assembly assembly = typeof(InstallerEngine).Assembly;
        string? infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return UpdateVersionHelper.ResolveDisplayVersion(infoVersion, assembly.GetName().Version, fallback: "3.6.1");
    }

    private static void LogDiagnostic(string context, string message, Exception? ex)
    {
        if (ex is not null)
        {
            AppLogger.Warn(context, message, ex);
        }
        else
        {
            AppLogger.Info(context, message);
        }
    }
}
