using Microsoft.UI.Xaml;
using RollCallApp.WinUI3.Helpers;
using RollCallApp.WinUI3.Setup;
using RollCallCore;

namespace RollCallApp.WinUI3;

public partial class App : Application
{
    private readonly IRollCallService _rollService = new MemoryRollCallService();
    private readonly IRosterStore _rosterStore = new TextFileNameLoader();
    private MainWindow? _mainWindow;
    private InstallerWindow? _installerWindow;
    private SingleInstanceGuard? _singleInstanceGuard;

    internal AppSettings Settings { get; private set; } = new();
    internal string SettingsPath { get; private set; } = string.Empty;

    public ElementTheme CurrentTheme { get; private set; } = ElementTheme.Default;

    public AppBackdropMaterial CurrentBackdropMaterial { get; private set; } = AppBackdropMaterial.Mica;

    public bool AnimationsUserPreference { get; private set; } = true;

    public bool IsAnimationsEnabled =>
        AnimationsUserPreference && Controls.SlotReelPresenter.IsSystemAnimationsEnabled();

    public event Action<ElementTheme>? ThemeChanged;
    public event Action<AppBackdropMaterial>? BackdropMaterialChanged;

    public App()
    {
        InitializeComponent();
    }

    public void SetTheme(ElementTheme theme)
    {
        CurrentTheme = theme;
        Settings.SetElementTheme(theme);
        ThemeChanged?.Invoke(theme);
    }

    public void SetBackdropMaterial(AppBackdropMaterial material)
    {
        CurrentBackdropMaterial = material;
        Settings.SetBackdropMaterial(material);
        BackdropMaterialChanged?.Invoke(material);
    }

    public void SetAnimationsUserPreference(bool enabled)
    {
        AnimationsUserPreference = enabled;
        Settings.AnimationsEnabled = enabled;
    }

    internal void SaveSettings()
    {
        if (string.IsNullOrWhiteSpace(SettingsPath))
        {
            return;
        }

        SettingsPath = AppSettingsStore.Save(Settings, SettingsPath);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] cliArgs = Environment.GetCommandLineArgs();
        string? captureDir = null;
        string? rosterPath = null;
        string? payloadDir = null;
        string? updateTargetDir = null;
        string? smokeDir = null;
        bool captureMode = false;
        bool setupMode = false;
        bool uninstallMode = false;
        bool quietMode = false;
        bool elevatedRetry = false;

        for (int i = 1; i < cliArgs.Length; i++)
        {
            if (string.Equals(cliArgs[i], "--capture-ui", StringComparison.OrdinalIgnoreCase))
            {
                captureMode = true;
                if (i + 1 < cliArgs.Length && !cliArgs[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    captureDir = cliArgs[++i];
                }
            }
            else if (string.Equals(cliArgs[i], "--roster", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
            {
                rosterPath = cliArgs[++i];
            }
            else if (string.Equals(cliArgs[i], "--setup", StringComparison.OrdinalIgnoreCase))
            {
                setupMode = true;
            }
            else if (string.Equals(cliArgs[i], "--payload", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
            {
                payloadDir = cliArgs[++i];
            }
            else if (string.Equals(cliArgs[i], "--update", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
            {
                setupMode = true;
                updateTargetDir = cliArgs[++i];
            }
            else if (string.Equals(cliArgs[i], "--uninstall", StringComparison.OrdinalIgnoreCase))
            {
                uninstallMode = true;
            }
            else if (string.Equals(cliArgs[i], "--quiet", StringComparison.OrdinalIgnoreCase))
            {
                quietMode = true;
            }
            else if (string.Equals(cliArgs[i], "--elevated", StringComparison.OrdinalIgnoreCase))
            {
                elevatedRetry = true;
            }
            else if (string.Equals(cliArgs[i], "--smoke-installer", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
            {
                smokeDir = cliArgs[++i];
            }
        }

        if (!string.IsNullOrWhiteSpace(smokeDir))
        {
            _ = RunInstallerSmokeTestAsync(smokeDir, rosterPath);
            return;
        }

        if (captureMode)
        {
            string outputDirectory = string.IsNullOrWhiteSpace(captureDir)
                ? Path.Combine(AppContext.BaseDirectory, "ui-screenshots")
                : captureDir;
            _ = UiScreenshotCapturer.RunAsync(this, outputDirectory, rosterPath);
            return;
        }

        if (setupMode || uninstallMode)
        {
            string? sanitizedPayload = string.IsNullOrWhiteSpace(payloadDir)
                ? null
                : payloadDir.TrimEnd('\\', '/');
            if (sanitizedPayload is not null && sanitizedPayload.Contains('"'))
            {
                sanitizedPayload = null;
            }

            string? sanitizedUpdateTarget = string.IsNullOrWhiteSpace(updateTargetDir)
                ? null
                : updateTargetDir.TrimEnd('\\', '/');
            if (sanitizedUpdateTarget is not null && sanitizedUpdateTarget.Contains('"'))
            {
                sanitizedUpdateTarget = null;
            }

            bool needsElevation = uninstallMode ||
                string.IsNullOrWhiteSpace(sanitizedUpdateTarget) ||
                !InstallerEngine.CanWriteToDirectory(sanitizedUpdateTarget);

            if (needsElevation && !InstallerEngine.IsRunningAsAdministrator() && !elevatedRetry)
            {
                string relaunchArgs;
                if (uninstallMode)
                {
                    relaunchArgs = quietMode ? "--uninstall --quiet --elevated" : "--uninstall --elevated";
                }
                else
                {
                    var parts = new List<string> { "--setup" };
                    if (!string.IsNullOrWhiteSpace(sanitizedPayload))
                    {
                        parts.Add($"--payload \"{sanitizedPayload}\"");
                    }

                    if (!string.IsNullOrWhiteSpace(sanitizedUpdateTarget))
                    {
                        parts.Add($"--update \"{sanitizedUpdateTarget}\"");
                    }

                    parts.Add("--elevated");
                    relaunchArgs = string.Join(" ", parts);
                }

                if (InstallerEngine.TryRestartElevated(relaunchArgs))
                {
                    Exit();
                    return;
                }
            }

            if (uninstallMode && quietMode)
            {
                int exitCode = 1;
                try
                {
                    (bool ok, _) = InstallerEngine.UninstallAsync(
                        AppContext.BaseDirectory,
                        keepRoster: true).GetAwaiter().GetResult();
                    exitCode = ok ? 0 : 1;
                }
                catch
                {
                    exitCode = 1;
                }

                Environment.Exit(exitCode);
                return;
            }

            _installerWindow = new InstallerWindow(sanitizedPayload, uninstallMode, sanitizedUpdateTarget);
            _installerWindow.Activate();
            return;
        }

        if (!SingleInstanceGuard.TryAcquire(out SingleInstanceGuard? guard))
        {
            Environment.Exit(0);
            return;
        }

        _singleInstanceGuard = guard;

        (AppSettings loadedSettings, string settingsPath) = AppSettingsStore.Load();
        Settings = loadedSettings;
        SettingsPath = settingsPath;
        CurrentTheme = loadedSettings.ResolveElementTheme();
        CurrentBackdropMaterial = loadedSettings.ResolveBackdropMaterial();
        AnimationsUserPreference = loadedSettings.AnimationsEnabled;

        _mainWindow = new MainWindow(_rollService, _rosterStore, initialRosterPath: rosterPath, initialSettings: loadedSettings);
        if (_singleInstanceGuard is not null)
        {
            _singleInstanceGuard.WakeRequested += () => _mainWindow?.WakeFromAnotherInstance();
        }

        _mainWindow.Closed += OnMainWindowClosed;
        _mainWindow.Activate();
    }

    private async Task RunInstallerSmokeTestAsync(string sandboxRoot, string? rosterPath)
    {
        int exitCode = 0;
        try
        {
            string targetDir = Path.Combine(sandboxRoot, "InstalledApp");
            byte[]? customBytes = !string.IsNullOrWhiteSpace(rosterPath) && File.Exists(rosterPath)
                ? await File.ReadAllBytesAsync(rosterPath)
                : null;

            // 0. Guardrail test: UninstallAsync MUST refuse an un-manifested directory
            string foreignDir = Path.Combine(sandboxRoot, "ForeignFolder");
            Directory.CreateDirectory(foreignDir);
            string foreignMarker = Path.Combine(foreignDir, "user-notes.txt");
            await File.WriteAllTextAsync(foreignMarker, "do-not-delete");
            (bool foreignOk, _) = await InstallerEngine.UninstallAsync(
                foreignDir,
                keepRoster: false,
                skipSystemIntegration: true,
                scheduleSelfCleanup: false);
            if (foreignOk || !File.Exists(foreignMarker))
            {
                throw new InvalidOperationException("Uninstall guardrail failed: un-manifested directory must be rejected.");
            }

            // 1. Fresh install with default roster -> must write manifest
            InstallResult fresh = await InstallerEngine.InstallAsync(
                new InstallOptions(AppContext.BaseDirectory, targetDir, false, false, null, SkipSystemIntegration: true),
                null,
                CancellationToken.None);
            string manifestPath = Path.Combine(targetDir, InstallerEngine.InstallManifestFileName);
            if (!fresh.Success || !File.Exists(fresh.InstalledExePath) || !File.Exists(fresh.InstalledRosterPath) || !File.Exists(manifestPath))
            {
                throw new InvalidOperationException($"Fresh install failed: {fresh.ErrorMessage}");
            }

            // 2. Upgrade install with custom roster -> must backup old roster to .bak
            bool expectedBak = false;
            if (customBytes is not null)
            {
                InstallResult upgrade = await InstallerEngine.InstallAsync(
                    new InstallOptions(AppContext.BaseDirectory, targetDir, false, false, customBytes, SkipSystemIntegration: true),
                    null,
                    CancellationToken.None);
                if (!upgrade.Success || !upgrade.BackedUpOldRoster || !File.Exists(upgrade.InstalledRosterPath + ".bak"))
                {
                    throw new InvalidOperationException("Upgrade backup check failed.");
                }

                expectedBak = true;
            }

            // Add an unrelated user file inside targetDir -> manifest-scoped uninstall must preserve it
            string userExtraFile = Path.Combine(targetDir, "my-extra-notes.txt");
            await File.WriteAllTextAsync(userExtraFile, "keep-me");

            // 3. Uninstall with keepRoster = true -> exe removed, roster + .bak + unrelated user file preserved
            (bool unOk, string? unErr) = await InstallerEngine.UninstallAsync(
                targetDir,
                keepRoster: true,
                skipSystemIntegration: true,
                scheduleSelfCleanup: false);
            if (!unOk || File.Exists(fresh.InstalledExePath) || !File.Exists(fresh.InstalledRosterPath) || !File.Exists(userExtraFile))
            {
                throw new InvalidOperationException($"Uninstall keepRoster verification failed: {unErr}");
            }

            if (expectedBak && !File.Exists(fresh.InstalledRosterPath + ".bak"))
            {
                throw new InvalidOperationException("Uninstall keepRoster failed to preserve roster .bak backup.");
            }

            await File.WriteAllTextAsync(Path.Combine(sandboxRoot, "smoke-ok.txt"), "OK");
        }
        catch (Exception ex)
        {
            exitCode = 1;
            try
            {
                Directory.CreateDirectory(sandboxRoot);
                await File.WriteAllTextAsync(Path.Combine(sandboxRoot, "smoke-error.txt"), ex.ToString());
            }
            catch
            {
            }
        }
        finally
        {
            Environment.Exit(exitCode);
        }
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
        _rollService.CancelRolling();
        _rollService.Dispose();
    }
}
