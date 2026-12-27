#nullable enable
using System;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Parsed and sanitized command-line launch options shared between App startup and unit tests.
/// Kept compatible with net6.0 linked compilation in RollCallCore.Tests.
/// </summary>
internal sealed class LaunchArguments
{
    public bool CaptureMode { get; init; }
    public string? CaptureDir { get; init; }
    public string? RosterPath { get; init; }
    public bool SetupMode { get; init; }
    public string? PayloadDir { get; init; }
    public string? UpdateTargetDir { get; init; }
    public bool UninstallMode { get; init; }
    public bool QuietMode { get; init; }
    public bool ElevatedRetry { get; init; }
    public string? SmokeDir { get; init; }

    public string? SanitizedPayloadDir => SanitizeDirectoryArgument(PayloadDir);

    public string? SanitizedUpdateTargetDir => SanitizeDirectoryArgument(UpdateTargetDir);

    public static LaunchArguments Parse(string[]? cliArgs)
    {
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

        if (cliArgs is not null)
        {
            for (int i = 1; i < cliArgs.Length; i++)
            {
                string arg = cliArgs[i];
                if (string.Equals(arg, "--capture-ui", StringComparison.OrdinalIgnoreCase))
                {
                    captureMode = true;
                    if (i + 1 < cliArgs.Length && !cliArgs[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        captureDir = cliArgs[++i];
                    }
                }
                else if (string.Equals(arg, "--roster", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
                {
                    rosterPath = cliArgs[++i];
                }
                else if (string.Equals(arg, "--setup", StringComparison.OrdinalIgnoreCase))
                {
                    setupMode = true;
                }
                else if (string.Equals(arg, "--payload", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
                {
                    payloadDir = cliArgs[++i];
                }
                else if (string.Equals(arg, "--update", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
                {
                    setupMode = true;
                    updateTargetDir = cliArgs[++i];
                }
                else if (string.Equals(arg, "--uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    uninstallMode = true;
                }
                else if (string.Equals(arg, "--quiet", StringComparison.OrdinalIgnoreCase))
                {
                    quietMode = true;
                }
                else if (string.Equals(arg, "--elevated", StringComparison.OrdinalIgnoreCase))
                {
                    elevatedRetry = true;
                }
                else if (string.Equals(arg, "--smoke-installer", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
                {
                    smokeDir = cliArgs[++i];
                }
            }
        }

        return new LaunchArguments
        {
            CaptureMode = captureMode,
            CaptureDir = captureDir,
            RosterPath = rosterPath,
            SetupMode = setupMode,
            PayloadDir = payloadDir,
            UpdateTargetDir = updateTargetDir,
            UninstallMode = uninstallMode,
            QuietMode = quietMode,
            ElevatedRetry = elevatedRetry,
            SmokeDir = smokeDir
        };
    }

    private static string? SanitizeDirectoryArgument(string? rawDir)
    {
        if (string.IsNullOrWhiteSpace(rawDir))
        {
            return null;
        }

        string trimmed = rawDir.TrimEnd('\\', '/');
        if (trimmed.Contains('"'))
        {
            return null;
        }

        return trimmed.Length == 0 ? null : trimmed;
    }
}
