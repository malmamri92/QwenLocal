using System.Globalization;
using System.IO;

namespace QwenLocal.Services;

/// <summary>
/// Minimal append-only logger for the WPF-side orchestration
/// (server launch, ToolServer, backend process, communication failures).
/// Python's backend logs to AgentBackend/logs/backend.log separately.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static readonly string LogDirectory =
        Path.Combine(AppContext.BaseDirectory, "Logs");

    private static readonly string LogFile =
        Path.Combine(LogDirectory, "wpf.log");

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message) => Write("ERROR", message);

    public static void Error(string message, Exception ex) =>
        Write("ERROR", $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);

                var timestamp = DateTime.Now.ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture);

                File.AppendAllText(
                    LogFile,
                    $"{timestamp} {level} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
