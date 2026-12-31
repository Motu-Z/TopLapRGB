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

    public static LogSeverity Classify(string message)
    {
        if (message.Contains("写入失败", StringComparison.Ordinal) || message.Contains("写入异常", StringComparison.Ordinal)
            || message.Contains("自动恢复失败", StringComparison.Ordinal) || message.Contains("交还固件失败", StringComparison.Ordinal)
            || message.Contains("交还固件异常", StringComparison.Ordinal) || message.Contains("落盘失败", StringComparison.Ordinal)
            || message.Contains("落盘任务异常", StringComparison.Ordinal))
            return LogSeverity.Error;
        if (message.Contains("失败", StringComparison.Ordinal) || message.Contains("异常", StringComparison.Ordinal)
            || message.Contains("故障", StringComparison.Ordinal) || message.Contains("已失效", StringComparison.Ordinal)
            || message.Contains("不可用", StringComparison.Ordinal))
            return LogSeverity.Warn;
        return LogSeverity.Info;
    }
}
