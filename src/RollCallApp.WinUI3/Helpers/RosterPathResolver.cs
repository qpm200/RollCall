namespace RollCallApp.WinUI3.Helpers;

internal static class RosterPathResolver
{
    private const string DefaultRosterFileName = "随机点名助手.txt";
    private const string WeightStateSuffix = ".weights.json";
    private const string DefaultWeightStateFileName = "随机点名助手.weights.json";

    public static string GetExecutableDirectoryFilePath()
    {
        string? processPath = Environment.ProcessPath;
        string fileName = !string.IsNullOrWhiteSpace(processPath)
            ? Path.GetFileNameWithoutExtension(processPath) + ".txt"
            : DefaultRosterFileName;
        return Path.Combine(AppContext.BaseDirectory, fileName);
    }

    public static string GetLocalAppDataFilePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "RollCall", DefaultRosterFileName);
    }

    public static string GetWeightStateFilePath(string rosterFilePath)
    {
        if (string.IsNullOrWhiteSpace(rosterFilePath))
        {
            return Path.Combine(AppContext.BaseDirectory, DefaultWeightStateFileName);
        }

        string fullPath = Path.GetFullPath(rosterFilePath);
        string dir = Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory;
        string stem = Path.GetFileNameWithoutExtension(fullPath);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = Path.GetFileNameWithoutExtension(DefaultRosterFileName);
        }

        return Path.Combine(dir, stem + WeightStateSuffix);
    }

    public static string GetLocalAppDataWeightStatePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "RollCall", DefaultWeightStateFileName);
    }

    /// <summary>
    /// Prefers the application's own directory roster when it exists and is at least as new as
    /// any read-only fallback copy in %LocalAppData%, so reinstalling with a newly imported URL/local
    /// roster always takes effect immediately while preserving fallback edits for read-only installs.
    /// </summary>
    public static string ResolveInitialRosterPath()
    {
        string exePath = GetExecutableDirectoryFilePath();
        string localFallback = GetLocalAppDataFilePath();

        bool exeExists = File.Exists(exePath);
        bool localExists = File.Exists(localFallback);

        if (exeExists && localExists)
        {
            try
            {
                DateTime exeWriteUtc = File.GetLastWriteTimeUtc(exePath);
                DateTime localWriteUtc = File.GetLastWriteTimeUtc(localFallback);
                return exeWriteUtc >= localWriteUtc ? exePath : localFallback;
            }
            catch
            {
                return exePath;
            }
        }

        if (exeExists)
        {
            return exePath;
        }

        return localExists ? localFallback : exePath;
    }

    public static string ResolveInitialWeightStatePath(string rosterFilePath)
    {
        string siblingPath = GetWeightStateFilePath(rosterFilePath);
        string localFallback = GetLocalAppDataWeightStatePath();

        if (string.Equals(siblingPath, localFallback, StringComparison.OrdinalIgnoreCase))
        {
            return siblingPath;
        }

        bool siblingExists = File.Exists(siblingPath);
        bool localExists = File.Exists(localFallback);

        if (siblingExists && localExists)
        {
            try
            {
                DateTime siblingWriteUtc = File.GetLastWriteTimeUtc(siblingPath);
                DateTime localWriteUtc = File.GetLastWriteTimeUtc(localFallback);
                return siblingWriteUtc >= localWriteUtc ? siblingPath : localFallback;
            }
            catch
            {
                return siblingPath;
            }
        }

        if (siblingExists)
        {
            return siblingPath;
        }

        return localExists ? localFallback : siblingPath;
    }
}
