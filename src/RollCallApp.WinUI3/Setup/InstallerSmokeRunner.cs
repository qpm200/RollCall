namespace RollCallApp.WinUI3.Setup;

/// <summary>
/// Headless CI smoke-test runner invoked via <c>--smoke-installer</c> to verify fresh install,
/// upgrade backup (.bak), uninstall guardrails, and manifest-scoped removal.
/// </summary>
internal static class InstallerSmokeRunner
{
    public static async Task RunAsync(string sandboxRoot, string? rosterPath)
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
}
