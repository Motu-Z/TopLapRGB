using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>Metric 阈值 + 持续时间防抖：条件连续满足达到时长才触发，瞬时毛刺重置计时。</summary>
internal sealed class SystemRuleEvaluator
{
    private readonly Dictionary<string, double> _candidateSince = new(StringComparer.Ordinal);
    private string? _activeRuleId;

    internal string? ActiveRuleId => _activeRuleId;

    internal SystemRuleTarget? Observe(IReadOnlyList<SystemRule>? rules, Func<string, MetricSample?> readMetric, double nowSeconds)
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
            if (string.Equals(rule.Trigger, SystemRuleOptions.TriggerEvent, StringComparison.Ordinal)) continue;
            enabled.Add(rule.Id);
            MetricSample? sample = readMetric(SystemRuleOptions.NormalizeMetric(rule.Metric));
            bool met = sample.HasValue && SystemRuleOptions.Matches(rule.Operator, sample.Value.Value, rule.Threshold);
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
}
