using RollCallCore;

namespace RollCallApp.Net10;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        string? captureDir = null;
        string? rosterPath = null;
        bool captureMode = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--capture-ui", StringComparison.OrdinalIgnoreCase))
            {
                captureMode = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    captureDir = args[++i];
                }
            }
            else if (string.Equals(args[i], "--roster", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                rosterPath = args[++i];
            }
        }

        if (captureMode)
        {
            string outputDirectory = string.IsNullOrWhiteSpace(captureDir)
                ? Path.Combine(AppContext.BaseDirectory, "ui-screenshots")
                : captureDir;
            return UiScreenshotCapturer.CaptureAll(outputDirectory, rosterPath);
        }

        Application.Run(new MainForm(new MemoryRollCallService(), new TextFileNameLoader()));
        return 0;
    }
}
