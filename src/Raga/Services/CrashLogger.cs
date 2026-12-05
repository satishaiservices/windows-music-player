using System.IO;
using System.Text;

namespace Raga.Services;

public static class CrashLogger
{
    private static readonly object SyncLock = new();

    public static void LogException(string source, Exception? exception, string? customLogPath = null)
    {
        if (exception is null)
        {
            return;
        }

        string logPath = string.IsNullOrWhiteSpace(customLogPath)
            ? AppPaths.CrashLogPath
            : customLogPath;

        try
        {
            string? directory = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine($"Timestamp (UTC) : {DateTimeOffset.UtcNow:O}");
            sb.AppendLine($"Timestamp (Local): {DateTimeOffset.Now:O}");
            sb.AppendLine($"Source          : {source}");
            sb.AppendLine($"OS              : {Environment.OSVersion}");
            sb.AppendLine($".NET Runtime    : {Environment.Version}");
            sb.AppendLine($"Process         : {Environment.ProcessPath}");
            sb.AppendLine($"Exception       : {exception}");
            sb.AppendLine();

            lock (SyncLock)
            {
                File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Crash logging must never throw a secondary unhandled exception.
        }
    }
}
