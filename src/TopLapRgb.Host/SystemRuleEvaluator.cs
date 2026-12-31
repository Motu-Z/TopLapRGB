using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>阈值 + 持续时间防抖：条件连续满足达到时长才触发，瞬时毛刺重置计时。</summary>
internal sealed class SystemRuleEvaluator
{
    private readonly Dictionary<string, double> _candidateSince = new(StringComparer.Ordinal);
    private string? _activeRuleId;

    internal string? ActiveRuleId => _activeRuleId;

    internal SystemRuleTarget? Observe(IReadOnlyList<SystemRule>? rules, Func<SystemMetric, double?> readMetric, double nowSeconds)
    {
        if (rules == null || rules.Count == 0)
        {
            Reset();
            return null;
        }
        var enabled = new HashSet<string>(StringComparer.Ordinal);
        SystemRuleTarget? result = null;
        foreach (SystemRule rule in rules)
        {
            if (rule == null || !rule.Enabled) continue;
            enabled.Add(rule.Id);
            bool met = readMetric(MetricOf(rule.Metric)) is { } value
                && SystemRuleOptions.Matches(rule.Operator, value, rule.Threshold);
            if (!met)
            {
                _candidateSince.Remove(rule.Id);
                continue;
            }
            if (!_candidateSince.TryGetValue(rule.Id, out double since))
            {
                _candidateSince[rule.Id] = nowSeconds;
                since = nowSeconds;
            }
            if (result == null && nowSeconds - since >= Math.Max(0, rule.DurationSeconds))
            {
                _activeRuleId = rule.Id;
                result = SystemRuleNormalizer.ToTarget(rule);
            }
        }
        foreach (string key in _candidateSince.Keys.ToArray())
            if (!enabled.Contains(key)) _candidateSince.Remove(key);
        if (result == null) _activeRuleId = null;
        return result;
    }

    internal void Reset()
    {
        _candidateSince.Clear();
        _activeRuleId = null;
    }

    private static SystemMetric MetricOf(string? metric) =>
        SystemRuleOptions.NormalizeMetric(metric) switch
        {
            SystemRuleOptions.MetricCpu => SystemMetric.Cpu,
            SystemRuleOptions.MetricMemory => SystemMetric.Memory,
            _ => SystemMetric.Battery,
        };
}
