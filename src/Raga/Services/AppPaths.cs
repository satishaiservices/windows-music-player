using System.IO;

namespace Raga.Services;

public static class AppPaths
{
    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Raga");

    public static string DatabasePath => Path.Combine(DataDirectory, "raga_library.db");

    public static string CrashLogPath => Path.Combine(DataDirectory, "crash.log");

    public static string ThumbCacheDirectory => Path.Combine(DataDirectory, "ThumbCache");

    public static string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");

    public static void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ThumbCacheDirectory);
    }

    public static bool TryNormalizeFilePath(string? rawPath, out string canonicalPath)
    {
        canonicalPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.IndexOf('\0') >= 0)
        {
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(rawPath.Trim());
            if (!Path.IsPathFullyQualified(fullPath))
            {
                return false;
            }

            canonicalPath = fullPath;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryNormalizeFolderPath(string? rawPath, out string canonicalPath)
    {
        canonicalPath = string.Empty;
        if (!TryNormalizeFilePath(rawPath, out string fullPath))
        {
            return false;
        }

        try
        {
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            // Preserve trailing separator only for drive/root paths like "C:\".
            if (!string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
            {
                fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            canonicalPath = fullPath;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
