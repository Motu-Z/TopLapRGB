using TopLapRgb.Host;

namespace TopLapRgb.App;

/// <summary>宿主进程日志阈值：由 global.logLevel 驱动，控制控制台与落盘输出。</summary>
internal static class AppLog
{
    private static int _threshold = (int)LogSeverity.Info;

    public static void SetLevel(string? level) => Volatile.Write(ref _threshold, LogLevels.Threshold(level));

    public static bool Allows(LogSeverity severity) => LogLevels.Allows(Volatile.Read(ref _threshold), severity);

    public static void Write(LogSeverity severity, string message)
    {
        if (!Allows(severity)) return;
        if (severity >= LogSeverity.Warn) Console.Error.WriteLine(message);
        else Console.WriteLine(message);
    }

    public static void Info(string message) => Write(LogSeverity.Info, message);
    public static void Warn(string message) => Write(LogSeverity.Warn, message);
    public static void Error(string message) => Write(LogSeverity.Error, message);
}
