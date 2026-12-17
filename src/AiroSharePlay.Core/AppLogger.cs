using System.IO;

namespace AiroSharePlay.Core;

public static class AppLogger
{
    static readonly object Gate = new();
    public static event Action<string>? Logged;

    public static string DataDir => EnsureDataDir();

    public static string LogFilePath => Path.Combine(DataDir, "aironotch.log");

    static bool _migratedLegacy;

    static string EnsureDataDir()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var current = Path.Combine(localAppData, "AiroNotch");
        if (!_migratedLegacy)
        {
            _migratedLegacy = true;
            try
            {
                if (!Directory.Exists(current))
                {
                    var legacy = Path.Combine(localAppData, "AiroSharePlay");
                    Directory.CreateDirectory(current);
                    if (Directory.Exists(legacy))
                    {
                        foreach (var file in Directory.EnumerateFiles(legacy, "*", SearchOption.TopDirectoryOnly))
                        {
                            var name = Path.GetFileName(file);
                            if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                                name.EndsWith(".log.old", StringComparison.OrdinalIgnoreCase))
                                continue;
                            File.Copy(file, Path.Combine(current, name), overwrite: false);
                        }
                        foreach (var dirName in new[] { "cache", "plugins", "plugin-data" })
                        {
                            var srcSub = Path.Combine(legacy, dirName);
                            if (!Directory.Exists(srcSub)) continue;
                            var dstSub = Path.Combine(current, dirName);
                            Directory.CreateDirectory(dstSub);
                            foreach (var f in Directory.EnumerateFiles(srcSub, "*", SearchOption.AllDirectories))
                            {
                                var rel = Path.GetRelativePath(srcSub, f);
                                var dstFile = Path.Combine(dstSub, rel);
                                Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                                File.Copy(f, dstFile, overwrite: false);
                            }
                        }
                    }
                }
            }
            catch { }
        }
        return current;
    }

    public static void Write(string source, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{source}] {message}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DataDir);
                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 1024 * 1024)
                    File.Move(LogFilePath, LogFilePath + ".old", overwrite: true);
                File.AppendAllText(LogFilePath, line + Environment.NewLine);
            }
        }
        catch (Exception) { }
        Logged?.Invoke(line);
    }
}
