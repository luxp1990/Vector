using System;
using System.IO;

namespace Vector.Services;

/// <summary>
/// 统一解析数据目录：程序旁有 config.json 或 Vector.portable → 便携；否则 %AppData%\Vector。
/// </summary>
public static class AppPaths
{
    public const string PortableMarkerFileName = "Vector.portable";
    public const string ConfigFileName = "config.json";
    public const string LogFileName = "Vector.log";

    public static string GetExeDirectory()
    {
        var exe = Environment.ProcessPath
                  ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
        return Path.GetDirectoryName(exe)
               ?? AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string GetAppDataDirectory()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vector");

    /// <summary>当前应使用的数据目录（启动时决定）。</summary>
    public static string ResolveDataDirectory()
        => ResolveDataDirectory(GetExeDirectory(), GetAppDataDirectory());

    public static string ResolveDataDirectory(string exeDir, string appDataDir)
        => HasPortableConfig(exeDir) ? exeDir : appDataDir;

    public static bool IsPortableMode() => HasPortableConfig(GetExeDirectory());

    private static bool HasPortableConfig(string exeDir)
        => File.Exists(Path.Combine(exeDir, PortableMarkerFileName)) || File.Exists(ConfigPathIn(exeDir));

    public static string ConfigPathIn(string dataDir) => Path.Combine(dataDir, ConfigFileName);
    public static string LogPathIn(string dataDir) => Path.Combine(dataDir, LogFileName);
}
