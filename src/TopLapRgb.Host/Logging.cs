using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>日志级别；数值越大越严重。</summary>
public enum LogSeverity
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

public static class LogLevels
{
    public static int Threshold(string? level) =>
        LightingOptions.NormalizeLogLevel(level) switch
        {
            LightingOptions.LogLevelDebug => (int)LogSeverity.Debug,
            LightingOptions.LogLevelWarn => (int)LogSeverity.Warn,
            LightingOptions.LogLevelError => (int)LogSeverity.Error,
            _ => (int)LogSeverity.Info,
        };

    public static bool Allows(int threshold, LogSeverity severity) => (int)severity >= threshold;
}
