using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>系统规则归一化：复用效果参数边界，未知效果规则直接拒绝，数量与字段范围收敛。</summary>
internal static class SystemRuleNormalizer
{
    internal static List<SystemRule> Normalize(IEnumerable<SystemRule>? rules)
    {
        var result = new List<SystemRule>();
        if (rules == null) return result;
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SystemRule? raw in rules)
        {
            if (raw == null || result.Count >= SystemRuleOptions.MaxRules) continue;
            string effectId = (raw.EffectId ?? "").Trim();
            if (effectId.Length == 0 || !EffectCatalog.Contains(effectId)) continue;
            string id = CleanId(raw.Id);
            if (id.Length == 0) id = $"rule-{result.Count + 1}";
            if (!usedIds.Add(id))
            {
                string baseId = id;
                for (int n = 2; ; n++)
                {
                    string candidate = $"{baseId}-{n}";
                    if (candidate.Length > SystemRuleOptions.MaxRuleIdLength)
                        candidate = candidate[..SystemRuleOptions.MaxRuleIdLength];
                    if (usedIds.Add(candidate))
                    {
                        id = candidate;
                        break;
                    }
                }
            }
            double threshold = double.IsFinite(raw.Threshold)
                ? Math.Clamp(raw.Threshold, SystemRuleOptions.MinThreshold, SystemRuleOptions.MaxThreshold)
                : SystemRuleOptions.DefaultThreshold;
            int duration = Math.Clamp(raw.DurationSeconds, SystemRuleOptions.MinDurationSeconds, SystemRuleOptions.MaxDurationSeconds);
            var fx = EffectCatalog.Create(effectId);
            result.Add(new SystemRule
            {
                Id = id,
                Enabled = raw.Enabled,
                Metric = SystemRuleOptions.NormalizeMetric(raw.Metric),
                Operator = SystemRuleOptions.NormalizeOperator(raw.Operator),
                Threshold = threshold,
                DurationSeconds = duration,
                EffectId = effectId,
                Params = EffectPackValidator.NormalizeEffectParams(raw.Params, fx.Schema),
            });
        }
        return result;
    }

    internal static List<SystemRule> Clone(IEnumerable<SystemRule>? rules)
    {
        var copy = new List<SystemRule>();
        if (rules == null) return copy;
        foreach (SystemRule? rule in rules)
        {
            if (rule == null) continue;
            copy.Add(new SystemRule
            {
                Id = rule.Id,
                Enabled = rule.Enabled,
                Metric = rule.Metric,
                Operator = rule.Operator,
                Threshold = rule.Threshold,
                DurationSeconds = rule.DurationSeconds,
                EffectId = rule.EffectId,
                Params = rule.Params == null ? null : new Dictionary<string, string>(rule.Params),
            });
        }
        return copy;
    }

    internal static SystemRuleTarget? ToTarget(SystemRule rule) =>
        new(rule.Id, rule.EffectId, rule.Params == null ? null : new Dictionary<string, string>(rule.Params));

    private static string CleanId(string? value)
    {
        string id = (value ?? "").Trim();
        return id.Length <= SystemRuleOptions.MaxRuleIdLength ? id : id[..SystemRuleOptions.MaxRuleIdLength];
    }
}
