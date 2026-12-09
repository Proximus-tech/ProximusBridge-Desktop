namespace ProximusBridge.Core;

public static class AppRuntime
{
    public static bool IsPortable { get; }
    public static string ExecutableDirectory { get; }
    public static string DataDirectory { get; }
    public static string DefaultDownloadDirectory { get; }
    public static string PlatformName => IsPortable ? "windows_portable" : "windows";

    static AppRuntime()
    {
        var exePath = Environment.ProcessPath;
        var exeDir = !string.IsNullOrWhiteSpace(exePath)
            ? Path.GetDirectoryName(exePath)
            : AppContext.BaseDirectory;
        ExecutableDirectory = string.IsNullOrWhiteSpace(exeDir) ? AppContext.BaseDirectory : exeDir;

        var exeName = !string.IsNullOrWhiteSpace(exePath) ? Path.GetFileName(exePath) : string.Empty;
        bool portableByFlag = File.Exists(Path.Combine(ExecutableDirectory, "portable.flag"));
        bool portableByName = exeName.Contains("portable", StringComparison.OrdinalIgnoreCase);

#if PORTABLE
        IsPortable = true;
#else
        IsPortable = portableByFlag || portableByName;
#endif

        if (IsPortable)
        {
            DataDirectory = Path.Combine(ExecutableDirectory, "ProximusBridge_Data");
            DefaultDownloadDirectory = Path.Combine(DataDirectory, "Received");
        }
        else
        {
            DataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ProximusBridge"
            );
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            DefaultDownloadDirectory = Path.Combine(userProfile, "Downloads", "ProximusBridge");
        }
    }
}
