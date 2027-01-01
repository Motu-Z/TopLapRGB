using TopLapRgb.Core;
using TopLapRgb.Core.Effects;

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
            string trigger = SystemRuleOptions.NormalizeTrigger(raw.Trigger);
            string eventId = (raw.EventId ?? "").Trim().ToLowerInvariant();
            if (trigger == SystemRuleOptions.TriggerEvent && !SignalNamespaces.IsValidId(eventId)) continue;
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
            int actionSeconds = Math.Clamp(raw.ActionSeconds, SystemRuleOptions.MinActionSeconds, SystemRuleOptions.MaxActionSeconds);
            double dim = double.IsFinite(raw.Dim) ? Math.Clamp(raw.Dim, 0.0, 1.0) : SystemRuleOptions.DefaultDim;
            var fx = EffectCatalog.Create(effectId);
            var parameters = NormalizeParams(effectId, raw.Params, fx.Schema);
            result.Add(new SystemRule
            {
                Id = id,
                Enabled = raw.Enabled,
                Trigger = trigger,
                Metric = SystemRuleOptions.NormalizeMetric(raw.Metric),
                Operator = SystemRuleOptions.NormalizeOperator(raw.Operator),
                Threshold = threshold,
                DurationSeconds = duration,
                EventId = trigger == SystemRuleOptions.TriggerEvent ? eventId : "",
                EventValue = trigger == SystemRuleOptions.TriggerEvent ? (raw.EventValue ?? "").Trim() : "",
                EffectId = effectId,
                Params = parameters,
                Lifecycle = SystemRuleOptions.NormalizeLifecycle(raw.Lifecycle),
                ActionSeconds = actionSeconds,
                Composition = SystemRuleOptions.NormalizeComposition(raw.Composition),
                Dim = dim,
            });
        }
        return result;
    }

    private static Dictionary<string, string> NormalizeParams(string effectId, Dictionary<string, string>? raw, IReadOnlyList<ParamDef> schema)
    {
        var normalized = EffectPackValidator.NormalizeEffectParams(raw, schema);
        if (effectId != SystemStatusEffect.EffectId) return normalized;
        foreach (string key in new[] { "metric", "row1", "row2", "row3", "row4" })
        {
            if (!normalized.TryGetValue(key, out string? value)) continue;
            normalized[key] = SystemStatusEffect.NormalizeMetricId(value);
        }
        if (normalized.TryGetValue("mode", out string? mode) && mode is "metric-bar" or "metric-dashboard")
            normalized["mode"] = mode == "metric-dashboard" ? SystemStatusEffect.ModeDashboard : SystemStatusEffect.ModeBar;
        return normalized;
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
                Trigger = rule.Trigger,
                Metric = rule.Metric,
                Operator = rule.Operator,
                Threshold = rule.Threshold,
                DurationSeconds = rule.DurationSeconds,
                EventId = rule.EventId,
                EventValue = rule.EventValue,
                EffectId = rule.EffectId,
                Params = rule.Params == null ? null : new Dictionary<string, string>(rule.Params),
                Lifecycle = rule.Lifecycle,
                ActionSeconds = rule.ActionSeconds,
                Composition = rule.Composition,
                Dim = rule.Dim,
            });
        }
        return copy;
    }

    internal static SystemRuleTarget ToTarget(SystemRule rule) =>
        new(rule.Id, rule.EffectId, rule.Params == null ? null : new Dictionary<string, string>(rule.Params), rule.Composition, rule.Dim);

    private static string CleanId(string? value)
    {
        string id = (value ?? "").Trim();
        return id.Length <= SystemRuleOptions.MaxRuleIdLength ? id : id[..SystemRuleOptions.MaxRuleIdLength];
    }
}
