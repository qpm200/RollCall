namespace RollCallApp.WinUI3.Helpers;

internal static class RosterPathResolver
{
    private const string DefaultRosterFileName = "随机点名助手.txt";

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

    public static string ResolveInitialRosterPath()
    {
        string localFallback = GetLocalAppDataFilePath();
        if (File.Exists(localFallback))
        {
            return localFallback;
        }

        return GetExecutableDirectoryFilePath();
    }
}
