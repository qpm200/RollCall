#nullable enable
using System;
using System.IO;
using RollCallCore;

namespace RollCallApp.WinUI3.Setup;

internal static class InstallConstants
{
    public const string AppDisplayName = "随机点名助手 (WinUI 3)";
    public const string AppShortName = "随机点名助手";
    public const string AppPublisher = "陈消元";
    public const string AppExeName = "随机点名助手.exe";
    public const string RosterFileName = "随机点名助手.txt";
    public const string RosterBackupFileName = "随机点名助手.txt.bak";
    public const string WeightStateFileName = "随机点名助手.weights.json";
    public const string SettingsFileName = "settings.json";
    public const string FontMetricsFileName = "font-metrics.dat";
    public const string InstallManifestFileName = ".rollcall-installed-manifest.txt";
    public const string InstallManifestHeader = "ROLLCALL_WINUI3_INSTALL_MANIFEST_V1";
    public const string UninstallRegistryKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RollCallWinUI3";
}

internal sealed record RosterPreviewResult(
    bool Success,
    string StatusText,
    byte[]? RawBytes,
    RosterEntry[] Entries,
    string SourceKind);

internal sealed record InstallOptions(
    string PayloadDirectory,
    string TargetDirectory,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut,
    byte[]? CustomRosterBytes,
    bool SkipSystemIntegration = false);

internal sealed record InstallResult(
    bool Success,
    string? ErrorMessage,
    string InstalledExePath,
    string InstalledRosterPath,
    bool BackedUpOldRoster);

internal interface IInstallerSystemIntegration
{
    bool IsRunningAsAdministrator();
    bool TryRestartElevated(string arguments);
    string? ReadRegisteredInstallLocation();
    void TryGrantUsersModifyOnFile(string filePath);
    string CreateRollbackBackupDirectory(bool isAdmin);
    void EnsureRollbackDirectoryExists(string rollbackBackupDir, bool isAdmin);
    void TryStopRunningAppInDirectory(string targetDir, bool excludeCurrentProcess = false);
    void ApplyInstallIntegration(
        InstallOptions options,
        string targetDir,
        string targetExe,
        string targetRoster,
        string appVersion,
        long sizeBytes,
        bool isAdmin);
    void RemoveSystemRegistrationAndShortcuts(string fullDir);
    void CleanupLocalAppDataUserFiles();
    bool SchedulePostExitPowerShellCleanup(string installDir, string manifestPath, bool keepRoster);
}

/// <summary>
/// Pure cross-platform no-op OS integration used when <c>SkipSystemIntegration</c> is set
/// or when running transaction tests outside Windows shell/registry infrastructure.
/// </summary>
internal sealed class NoOpInstallerSystemIntegration : IInstallerSystemIntegration
{
    public static NoOpInstallerSystemIntegration Instance { get; } = new();

    private NoOpInstallerSystemIntegration()
    {
    }

    public bool IsRunningAsAdministrator() => false;

    public bool TryRestartElevated(string arguments) => false;

    public string? ReadRegisteredInstallLocation() => null;

    public void TryGrantUsersModifyOnFile(string filePath)
    {
    }

    public string CreateRollbackBackupDirectory(bool isAdmin) =>
        Path.Combine(Path.GetTempPath(), $"rollcall-rollback-{Guid.NewGuid():N}");

    public void EnsureRollbackDirectoryExists(string rollbackBackupDir, bool isAdmin)
    {
        Directory.CreateDirectory(rollbackBackupDir);
    }

    public void TryStopRunningAppInDirectory(string targetDir, bool excludeCurrentProcess = false)
    {
    }

    public void ApplyInstallIntegration(
        InstallOptions options,
        string targetDir,
        string targetExe,
        string targetRoster,
        string appVersion,
        long sizeBytes,
        bool isAdmin)
    {
    }

    public void RemoveSystemRegistrationAndShortcuts(string fullDir)
    {
    }

    public void CleanupLocalAppDataUserFiles()
    {
    }

    public bool SchedulePostExitPowerShellCleanup(string installDir, string manifestPath, bool keepRoster) => false;
}
