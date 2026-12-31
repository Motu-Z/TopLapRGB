using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    private readonly SystemRuleArbiter _systemRuleArbiter = new();
    private readonly SystemRuleEvaluator _systemRuleEvaluator = new();
    private readonly ISystemMetricSource _systemMetrics;
    private double _nextSystemRulePoll; // _gate
    private SystemRuleTarget? _appliedSystemTarget; // _gate
    private ActiveLightSource _appliedLightSource = ActiveLightSource.Base; // _gate
    private List<LayerState>? _arbiterLayers; // _gate

    internal ActiveLightSource CurrentLightSource
    {
        get { lock (_gate) return _appliedLightSource; }
    }

    internal SystemRuleTarget? CurrentSystemTarget
    {
        get { lock (_gate) return _appliedSystemTarget; }
    }

    /// <summary>仅在存在启用规则或热键速览态时进入按需轮询；无需求时零采样。</summary>
    private void StepSystemRulesLocked(double nowSeconds, ref bool changed)
    {
        bool hasEnabledRules = HasEnabledSystemRulesLocked();
        bool peekActive = _systemRuleArbiter.IsPeekActive(nowSeconds);
        if ((hasEnabledRules || peekActive) && nowSeconds >= _nextSystemRulePoll)
        {
            _nextSystemRulePoll = nowSeconds + 1.0;
            PollSystemRulesLocked(nowSeconds, peekActive);
        }
        if (SyncSystemOverlayLocked(nowSeconds)) changed = true;
    }

    private bool HasEnabledSystemRulesLocked()
    {
        var rules = _document.Global.SystemRules;
        if (rules == null) return false;
        foreach (SystemRule rule in rules)
            if (rule is { Enabled: true }) return true;
        return false;
    }

    private void PollSystemRulesLocked(double nowSeconds, bool peekActive)
    {
        var rules = _document.Global.SystemRules;
        bool anyEnabled = HasEnabledSystemRulesLocked();
        if (!anyEnabled)
        {
            _systemRuleEvaluator.Reset();
            _systemRuleArbiter.SetThresholdRule(null);
            if (peekActive)
            {
                _systemMetrics.TryRead(SystemMetric.Battery, out _);
                _systemMetrics.TryRead(SystemMetric.Cpu, out _);
                _systemMetrics.TryRead(SystemMetric.Memory, out _);
            }
            return;
        }
        double? battery = null, cpu = null, memory = null;
        bool batteryRead = false, cpuRead = false, memoryRead = false;
        double? Read(SystemMetric metric)
        {
            switch (metric)
            {
                case SystemMetric.Battery:
                    if (!batteryRead)
                    {
                        batteryRead = true;
                        if (_systemMetrics.TryRead(SystemMetric.Battery, out double v)) battery = v;
                    }
                    return battery;
                case SystemMetric.Cpu:
                    if (!cpuRead)
                    {
                        cpuRead = true;
                        if (_systemMetrics.TryRead(SystemMetric.Cpu, out double v)) cpu = v;
                    }
                    return cpu;
                default:
                    if (!memoryRead)
                    {
                        memoryRead = true;
                        if (_systemMetrics.TryRead(SystemMetric.Memory, out double v)) memory = v;
                    }
                    return memory;
            }
        }
        var target = _systemRuleEvaluator.Observe(rules, Read, nowSeconds);
        _systemRuleArbiter.SetThresholdRule(target);
    }

    /// <summary>仲裁结果变化时才重建覆盖层并重编译引擎；稳定态直接复用现有省帧机制。</summary>
    private bool SyncSystemOverlayLocked(double nowSeconds)
    {
        var (source, target) = _systemRuleArbiter.Evaluate(nowSeconds);
        if (source == _appliedLightSource && SameSystemTarget(target, _appliedSystemTarget)) return false;
        List<LayerState>? layers = null;
        if (target != null)
        {
            string effectId = (target.EffectId ?? "").Trim();
            if (effectId.Length == 0 || !EffectCatalog.Contains(effectId))
            {
                source = ActiveLightSource.Base;
                target = null;
            }
            else
            {
                layers = new List<LayerState>(1)
                {
                    new()
                    {
                        Id = "system-rule",
                        Effect = effectId,
                        Visible = true,
                        Blend = "Normal",
                        Opacity = 1,
                        LumaKey = false,
                        Params = target.Params == null ? null : new Dictionary<string, string>(target.Params),
                    },
                };
            }
        }
        _appliedLightSource = source;
        _appliedSystemTarget = target;
        _arbiterLayers = layers;
        foreach (var slot in _slots) ApplyEngineToSlotLocked(slot, refreshCanvas: false);
        _nextFrame = 0;
        _forceFrameAll = true;
        _staticHoldActive = false;
        _lastRenderStartMs = 0;
        return true;
    }

    /// <summary>用户主动切换灯效/预设/设备图层时收回控制权。</summary>
    private void NotifyManualSystemRuleSwitchLocked()
    {
        _systemRuleArbiter.NotifyManualEffectSwitch();
        SyncSystemOverlayLocked(_clock.Elapsed.TotalSeconds);
    }

    private void HandleSystemRuleHotkey(HotkeyAction action)
    {
        string message;
        bool changed = false;
        lock (_gate)
        {
            if (_stopping) return;
            var target = BuildSystemPeekTargetLocked();
            if (target == null)
            {
                message = "全局热键：系统状态速览跳过（无启用的系统规则）";
            }
            else
            {
                double now = _clock.Elapsed.TotalSeconds;
                if (action == HotkeyAction.PeekSystemRule)
                {
                    double seconds = Math.Clamp(_hotkeyConfig?.SystemPeekSeconds ?? HotkeyConfig.DefaultSystemPeekSeconds, 1, 60);
                    _systemRuleArbiter.TriggerTimedPeek(target, now, seconds);
                    message = $"全局热键：系统状态速览 {seconds:0}s";
                }
                else
                {
                    bool on = _systemRuleArbiter.TogglePeek(target);
                    message = on ? "全局热键：系统状态持续显示开" : "全局热键：系统状态持续显示关";
                }
                changed = SyncSystemOverlayLocked(now);
            }
        }
        if (changed)
        {
            SyncSignalSources();
            SyncNativeDevices();
            RequestFrameNow();
        }
        Report(message);
    }

    private SystemRuleTarget? BuildSystemPeekTargetLocked()
    {
        var rules = _document.Global.SystemRules;
        if (rules == null) return null;
        foreach (SystemRule rule in rules)
        {
            if (rule is not { Enabled: true }) continue;
            if (string.IsNullOrWhiteSpace(rule.EffectId) || !EffectCatalog.Contains(rule.EffectId)) continue;
            return SystemRuleNormalizer.ToTarget(rule);
        }
        return null;
    }

    private static bool SameSystemTarget(SystemRuleTarget? a, SystemRuleTarget? b)
    {
        if (a == null || b == null) return a == null && b == null;
        if (!string.Equals(a.RuleId, b.RuleId, StringComparison.Ordinal)
            || !string.Equals(a.EffectId, b.EffectId, StringComparison.Ordinal)) return false;
        var ap = a.Params;
        var bp = b.Params;
        if (ap == null || bp == null) return ap == null && bp == null;
        if (ap.Count != bp.Count) return false;
        foreach (var (key, value) in ap)
            if (!bp.TryGetValue(key, out string? other) || !string.Equals(value, other, StringComparison.Ordinal)) return false;
        return true;
    }

    private static bool SameSystemRuleList(List<SystemRule>? a, List<SystemRule>? b)
    {
        int ac = a?.Count ?? 0;
        int bc = b?.Count ?? 0;
        if (ac != bc) return false;
        for (int i = 0; i < ac; i++)
        {
            var x = a![i];
            var y = b![i];
            if (x == null || y == null)
            {
                if (x != null || y != null) return false;
                continue;
            }
            if (x.Enabled != y.Enabled
                || !string.Equals(x.Id, y.Id, StringComparison.Ordinal)
                || !string.Equals(x.Metric, y.Metric, StringComparison.Ordinal)
                || !string.Equals(x.Operator, y.Operator, StringComparison.Ordinal)
                || x.Threshold != y.Threshold
                || x.DurationSeconds != y.DurationSeconds
                || !string.Equals(x.EffectId, y.EffectId, StringComparison.Ordinal)
                || !SameParams(x.Params, y.Params)) return false;
        }
        return true;
    }

    private static bool SameParams(Dictionary<string, string>? a, Dictionary<string, string>? b)
    {
        if (a == null || b == null) return (a?.Count ?? 0) == (b?.Count ?? 0);
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
            if (!b.TryGetValue(key, out string? other) || !string.Equals(value, other, StringComparison.Ordinal)) return false;
        return true;
    }

    private static bool SameLayerStack(List<LayerState>? a, List<LayerState>? b)
    {
        int ac = a?.Count ?? 0;
        int bc = b?.Count ?? 0;
        if (ac != bc) return false;
        for (int i = 0; i < ac; i++)
        {
            var x = a![i];
            var y = b![i];
            if (x == null || y == null)
            {
                if (x != null || y != null) return false;
                continue;
            }
            if (x.Visible != y.Visible
                || Math.Abs(x.Opacity - y.Opacity) > 1e-6
                || x.LumaKey != y.LumaKey
                || !string.Equals(x.Id, y.Id, StringComparison.Ordinal)
                || !string.Equals(x.Effect, y.Effect, StringComparison.Ordinal)
                || !string.Equals(x.Blend, y.Blend, StringComparison.Ordinal)
                || !SameParams(x.Params, y.Params)) return false;
        }
        return true;
    }
}
