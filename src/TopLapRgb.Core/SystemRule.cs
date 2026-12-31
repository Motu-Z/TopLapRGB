namespace TopLapRgb.Core;

public enum SystemMetric
{
    Battery,
    Cpu,
    Memory,
}

public static class SystemRuleOptions
{
    public const int MaxRules = 16;
    public const string MetricBattery = "battery";
    public const string MetricCpu = "cpu";
    public const string MetricMemory = "memory";
    public const string OperatorLt = "lt";
    public const string OperatorGte = "gte";
    public const string DefaultMetric = MetricBattery;
    public const string DefaultOperator = OperatorLt;
    public const double DefaultThreshold = 20;
    public const int DefaultDurationSeconds = 3;
    public const int MinDurationSeconds = 0;
    public const int MaxDurationSeconds = 3600;
    public const int MaxRuleIdLength = 64;
    public const double MinThreshold = 0;
    public const double MaxThreshold = 100;

    public static string NormalizeMetric(string? value)
    {
        string v = (value ?? "").Trim();
        if (string.Equals(v, MetricCpu, StringComparison.OrdinalIgnoreCase)) return MetricCpu;
        if (string.Equals(v, MetricMemory, StringComparison.OrdinalIgnoreCase)) return MetricMemory;
        return MetricBattery;
    }

    public static string NormalizeOperator(string? value) =>
        string.Equals((value ?? "").Trim(), OperatorGte, StringComparison.OrdinalIgnoreCase) ? OperatorGte : OperatorLt;

    public static bool Matches(string? op, double value, double threshold) =>
        string.Equals(NormalizeOperator(op), OperatorGte, StringComparison.Ordinal)
            ? value >= threshold
            : value < threshold;
}

/// <summary>系统状态阈值/持续规则（持久化在全局状态内）。</summary>
public sealed class SystemRule
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Metric { get; set; } = SystemRuleOptions.DefaultMetric;
    public string Operator { get; set; } = SystemRuleOptions.DefaultOperator;
    public double Threshold { get; set; } = SystemRuleOptions.DefaultThreshold;
    public int DurationSeconds { get; set; } = SystemRuleOptions.DefaultDurationSeconds;
    public string EffectId { get; set; } = "breathing";
    public Dictionary<string, string>? Params { get; set; }
}
