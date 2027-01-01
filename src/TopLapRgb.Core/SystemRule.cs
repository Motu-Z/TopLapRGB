namespace TopLapRgb.Core;

public static class SystemRuleOptions
{
    public const int MaxRules = 16;
    public const string TriggerMetric = "metric";
    public const string TriggerEvent = "event";
    public const string MetricBattery = "system.battery.percent";
    public const string MetricCpu = "system.cpu.usage";
    public const string MetricMemory = "system.ram.usage";
    public const string MetricGpu = "system.gpu.usage";
    public const string EventPower = "system.power";
    public const string OperatorLt = "lt";
    public const string OperatorGte = "gte";
    public const string LifecycleOnce = "once";
    public const string LifecycleHold = "hold";
    public const string LifecycleToggle = "toggle";
    public const string CompositionReplace = "replace";
    public const string CompositionOverlay = "overlay";
    public const string DefaultMetric = MetricBattery;
    public const string DefaultOperator = OperatorLt;
    public const double DefaultThreshold = 20;
    public const int DefaultDurationSeconds = 3;
    public const int MinDurationSeconds = 0;
    public const int MaxDurationSeconds = 3600;
    public const int DefaultActionSeconds = 5;
    public const int MinActionSeconds = 1;
    public const int MaxActionSeconds = 30;
    public const double DefaultDim = 0.15;
    public const int MaxRuleIdLength = 64;
    public const double MinThreshold = 0;
    public const double MaxThreshold = 100;

    /// <summary>旧短名归一到命名空间 id；非法值回落默认指标。</summary>
    public static string NormalizeMetric(string? value)
    {
        string v = (value ?? "").Trim();
        if (string.Equals(v, "battery", StringComparison.OrdinalIgnoreCase)) return MetricBattery;
        if (string.Equals(v, "cpu", StringComparison.OrdinalIgnoreCase)) return MetricCpu;
        if (string.Equals(v, "memory", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "ram", StringComparison.OrdinalIgnoreCase)) return MetricMemory;
        if (string.Equals(v, "gpu", StringComparison.OrdinalIgnoreCase)) return MetricGpu;
        return SignalNamespaces.IsValidId(v) ? v.ToLowerInvariant() : DefaultMetric;
    }

    public static string NormalizeTrigger(string? value) =>
        string.Equals((value ?? "").Trim(), TriggerEvent, StringComparison.OrdinalIgnoreCase) ? TriggerEvent : TriggerMetric;

    public static string NormalizeOperator(string? value) =>
        string.Equals((value ?? "").Trim(), OperatorGte, StringComparison.OrdinalIgnoreCase) ? OperatorGte : OperatorLt;

    public static string NormalizeLifecycle(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        LifecycleOnce => LifecycleOnce,
        LifecycleToggle => LifecycleToggle,
        _ => LifecycleHold,
    };

    public static string NormalizeComposition(string? value) =>
        string.Equals((value ?? "").Trim(), CompositionOverlay, StringComparison.OrdinalIgnoreCase) ? CompositionOverlay : CompositionReplace;

    public static bool Matches(string? op, double value, double threshold) =>
        string.Equals(NormalizeOperator(op), OperatorGte, StringComparison.Ordinal)
            ? value >= threshold
            : value < threshold;
}

/// <summary>联动规则：Metric 阈值或 Event 匹配触发，动作播放任意效果并支持替换/透明叠加。</summary>
public sealed class SystemRule
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Trigger { get; set; } = SystemRuleOptions.TriggerMetric;
    public string Metric { get; set; } = SystemRuleOptions.DefaultMetric;
    public string Operator { get; set; } = SystemRuleOptions.DefaultOperator;
    public double Threshold { get; set; } = SystemRuleOptions.DefaultThreshold;
    public int DurationSeconds { get; set; } = SystemRuleOptions.DefaultDurationSeconds;
    public string EventId { get; set; } = "";
    public string EventValue { get; set; } = "";
    public string EffectId { get; set; } = "breathing";
    public Dictionary<string, string>? Params { get; set; }
    public string Lifecycle { get; set; } = SystemRuleOptions.LifecycleHold;
    public int ActionSeconds { get; set; } = SystemRuleOptions.DefaultActionSeconds;
    public string Composition { get; set; } = SystemRuleOptions.CompositionReplace;
    public double Dim { get; set; } = SystemRuleOptions.DefaultDim;
}
