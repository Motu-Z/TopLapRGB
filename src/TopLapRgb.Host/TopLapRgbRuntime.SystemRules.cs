using System.Globalization;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

/// <summary>宿主只读信号视图：每次按需采样整体替换，灯效只能读取当前样本。</summary>
public sealed class RuntimeSignalBus : ISignalReader
{
    private readonly object _gate = new();
    private Dictionary<string, MetricSample> _samples = new(StringComparer.Ordinal);

    public MetricSample? Current(string metricId)
    {
        if (string.IsNullOrEmpty(metricId)) return null;
        lock (_gate) return _samples.TryGetValue(metricId, out MetricSample sample) ? sample : null;
    }

    internal bool Replace(Dictionary<string, MetricSample> next)
    {
        lock (_gate)
        {
            bool same = _samples.Count == next.Count;
            if (same)
            {
                foreach (var (key, value) in next)
                    if (!_samples.TryGetValue(key, out MetricSample old) || old != value)
                    {
                        same = false;
                        break;
                    }
            }
            if (same) return false;
            _samples = next;
            return true;
        }
    }
}

public sealed partial class TopLapRgbRuntime
{
    private const double DefaultFadeSeconds = 0.18;
    private const double DefaultSignalPollSeconds = 1.0;

    private readonly SystemRuleArbiter _systemRuleArbiter = new();
    private readonly SystemRuleEvaluator _systemRuleEvaluator = new();
    private readonly RuntimeSignalBus _signalBus = new();
    private readonly ISignalSource _signalSource;
    private double _nextSignalPoll; // _gate
    private SystemRuleTarget? _appliedSystemTarget; // _gate
    private ActiveLightSource _appliedLightSource = ActiveLightSource.Base; // _gate
    private List<LayerState>? _arbiterLayers; // _gate
    private bool _arbiterReplace = true; // _gate
    private SystemRuleTarget? _fadeTarget; // _gate
    private double _fadeStart; // _gate
    private double _fadeSeconds = DefaultFadeSeconds; // _gate
    private string? _lastPowerState; // _gate

    internal ActiveLightSource CurrentLightSource
    {
        get { lock (_gate) return _appliedLightSource; }
    }

    internal SystemRuleTarget? CurrentSystemTarget
    {
        get { lock (_gate) return _appliedSystemTarget; }
    }

    public IReadOnlyList<MetricDescriptor> MetricDescriptors => _signalSource.Metrics;

    public IReadOnlyList<SignalEventDescriptor> SignalEvents => _signalSource.Events;

    public bool IsSystemPeekActive
    {
        get
        {
            lock (_gate) return _systemRuleArbiter.IsPeekActive(_clock.Elapsed.TotalSeconds);
        }
    }

    /// <summary>宿主注入离散事件（如 mrt.perf_mode = "turbo"）；只驱动匹配规则，不直控灯。</summary>
    public void EmitEvent(string id, string? value = null)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_stopping) return;
            double now = _clock.Elapsed.TotalSeconds;
            if (DispatchEventLocked(id, value, now)) changed = true;
        }
        if (changed)
        {
            SyncSignalSources();
            SyncNativeDevices();
            RequestFrameNow();
        }
    }

    /// <summary>每帧检查事件/速览到期与覆盖层切换；按需采集指标，无需求时零采样。</summary>
    private void StepSystemRulesLocked(double nowSeconds, ref bool changed, ref bool continuous)
    {
        HashSet<string> required = CollectRequiredMetricsLocked(out int pollMs);
        if (required.Count > 0)
        {
            if (nowSeconds >= _nextSignalPoll)
            {
                _nextSignalPoll = nowSeconds + Math.Clamp(pollMs, 250, 5000) / 1000.0;
                var samples = new Dictionary<string, MetricSample>(StringComparer.Ordinal);
                foreach (string id in required)
                    if (_signalSource.TryRead(id, out MetricSample sample)) samples[id] = sample;
                if (samples.TryGetValue(SystemRuleOptions.MetricBattery, out MetricSample battery) && battery.State != null)
                {
                    string power = battery.State == "dc" ? "dc" : "ac";
                    if (_lastPowerState != null && !string.Equals(_lastPowerState, power, StringComparison.Ordinal))
                        DispatchEventLocked(SystemRuleOptions.EventPower, power, nowSeconds);
                    _lastPowerState = power;
                }
                if (_signalBus.Replace(samples)) changed = true;
            }
            if (HasEnabledMetricRulesLocked())
            {
                var target = _systemRuleEvaluator.Observe(_document.Global.SystemRules, id => _signalBus.Current(id), nowSeconds);
                _systemRuleArbiter.SetThresholdRule(target);
            }
            else
            {
                _systemRuleEvaluator.Reset();
                _systemRuleArbiter.SetThresholdRule(null);
            }
        }
        else
        {
            _nextSignalPoll = 0;
            _systemRuleEvaluator.Reset();
            _systemRuleArbiter.SetThresholdRule(null);
            if (_signalBus.Replace(new Dictionary<string, MetricSample>(StringComparer.Ordinal))) changed = true;
        }
        if (SyncSystemOverlayLocked(nowSeconds, ref continuous)) changed = true;
    }

    private bool HasEnabledMetricRulesLocked()
    {
        var rules = _document.Global.SystemRules;
        if (rules == null) return false;
        foreach (SystemRule rule in rules)
            if (rule is { Enabled: true } && rule.Trigger != SystemRuleOptions.TriggerEvent) return true;
        return false;
    }

    private HashSet<string> CollectRequiredMetricsLocked(out int pollMs)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int poll = 1000;
        var rules = _document.Global.SystemRules;
        if (rules != null)
        {
            foreach (SystemRule rule in rules)
            {
                if (rule == null || !rule.Enabled || rule.Trigger == SystemRuleOptions.TriggerEvent) continue;
                string id = SystemRuleOptions.NormalizeMetric(rule.Metric);
                ids.Add(id);
            }
        }
        void AddFromEffect(string? effectId, IReadOnlyDictionary<string, string>? parameters)
        {
            if (!string.Equals(effectId, SystemStatusEffect.EffectId, StringComparison.Ordinal)) return;
            poll = Math.Min(poll, SystemStatusEffect.PollMsOf(parameters));
            foreach (string id in SystemStatusEffect.ReferencedMetrics(parameters)) ids.Add(id);
        }
        foreach (var slot in _slots)
        {
            if (!slot.Engine.SignalConsumersActive) continue;
            foreach (LayerState layer in slot.State.Layers)
            {
                if (!layer.Visible || layer.Opacity <= 0f) continue;
                AddFromEffect(layer.Effect, layer.Params);
            }
        }
        if (_arbiterLayers != null)
        {
            foreach (LayerState layer in _arbiterLayers)
                if (layer.Visible && layer.Opacity > 0f) AddFromEffect(layer.Effect, layer.Params);
        }
        var (_, current) = _systemRuleArbiter.Evaluate(_clock.Elapsed.TotalSeconds);
        if (current != null) AddFromEffect(current.EffectId, current.Params);
        pollMs = poll;
        return ids;
    }

    private bool DispatchEventLocked(string id, string? value, double nowSeconds)
    {
        var rules = _document.Global.SystemRules;
        if (rules == null || rules.Count == 0) return false;
        string eventId = (id ?? "").Trim().ToLowerInvariant();
        string eventValue = value ?? "";
        SystemRule? matched = null;
        foreach (SystemRule rule in rules)
        {
            if (rule == null || !rule.Enabled) continue;
            if (!string.Equals(rule.Trigger, SystemRuleOptions.TriggerEvent, StringComparison.Ordinal)) continue;
            if (!string.Equals(rule.EventId, eventId, StringComparison.Ordinal)) continue;
            if (rule.EventValue.Length > 0 && !string.Equals(rule.EventValue, eventValue, StringComparison.Ordinal)) continue;
            matched = rule;
            break;
        }
        if (matched == null) return false;
        var target = SystemRuleNormalizer.ToTarget(matched);
        if (string.Equals(matched.Lifecycle, SystemRuleOptions.LifecycleToggle, StringComparison.Ordinal))
            _systemRuleArbiter.ToggleEvent(target);
        else
            _systemRuleArbiter.TriggerEvent(target, nowSeconds, matched.ActionSeconds);
        _nextSignalPoll = 0;
        bool continuous = false;
        return SyncSystemOverlayLocked(nowSeconds, ref continuous);
    }

    /// <summary>仲裁结果变化时才重建覆盖层并重编译引擎；速览/事件到期用短淡出把覆盖层透明度降到 0。</summary>
    private bool SyncSystemOverlayLocked(double nowSeconds, ref bool continuous)
    {
        var (source, target) = _systemRuleArbiter.Evaluate(nowSeconds);
        if (target != null)
        {
            _fadeTarget = null;
            return ApplySystemOverlayLocked(source, target, 1f);
        }
        if (_fadeTarget != null)
        {
            double elapsed = nowSeconds - _fadeStart;
            float k = _fadeSeconds <= 0 ? 0f : (float)(1.0 - elapsed / _fadeSeconds);
            if (k > 0f)
            {
                var layers = BuildOverlayLayers(_fadeTarget, k);
                _arbiterReplace = !IsOverlay(_fadeTarget);
                _appliedLightSource = ActiveLightSource.Base;
                _appliedSystemTarget = null;
                if (SameLayerStack(layers, _arbiterLayers)) return false;
                _arbiterLayers = layers;
                ApplyOverlayLayersLocked();
                continuous = true;
                return true;
            }
            _fadeTarget = null;
        }
        if (_appliedSystemTarget != null && _appliedLightSource is ActiveLightSource.HotkeyPeek or ActiveLightSource.HotkeyToggle or ActiveLightSource.EventFeedback)
        {
            _fadeTarget = _appliedSystemTarget;
            _fadeStart = nowSeconds;
            _fadeSeconds = FadeSecondsOf(_fadeTarget);
            var layers = BuildOverlayLayers(_fadeTarget, 1f);
            _arbiterReplace = !IsOverlay(_fadeTarget);
            _appliedLightSource = ActiveLightSource.Base;
            _appliedSystemTarget = null;
            _arbiterLayers = layers;
            ApplyOverlayLayersLocked();
            continuous = true;
            return true;
        }
        return ApplySystemOverlayLocked(source, target, 1f);
    }

    private static double FadeSecondsOf(SystemRuleTarget target)
    {
        if (!string.Equals(target.EffectId, SystemStatusEffect.EffectId, StringComparison.Ordinal)) return DefaultFadeSeconds;
        int ms = SystemStatusEffect.FadeMsOf(target.Params);
        return ms <= 0 ? 0 : ms / 1000.0;
    }

    private bool ApplySystemOverlayLocked(ActiveLightSource source, SystemRuleTarget? target, float opacity)
    {
        List<LayerState>? layers = null;
        bool replace = true;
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
                layers = BuildOverlayLayers(target, opacity);
                replace = !IsOverlay(target);
            }
        }
        if (source == _appliedLightSource && replace == _arbiterReplace && SameSystemTarget(target, _appliedSystemTarget) && SameLayerStack(layers, _arbiterLayers))
            return false;
        _appliedLightSource = source;
        _appliedSystemTarget = target;
        _arbiterReplace = replace;
        _arbiterLayers = layers;
        ApplyOverlayLayersLocked();
        return true;
    }

    private static bool IsOverlay(SystemRuleTarget target) =>
        string.Equals(target.Composition, SystemRuleOptions.CompositionOverlay, StringComparison.Ordinal);

    private static List<LayerState> BuildOverlayLayers(SystemRuleTarget target, float opacity)
    {
        var layers = new List<LayerState>(2);
        if (IsOverlay(target))
        {
            double dim = Math.Clamp(double.IsFinite(target.Dim) ? target.Dim : SystemRuleOptions.DefaultDim, 0.0, 1.0);
            if (dim > 0.001 && opacity > 0f)
            {
                layers.Add(new LayerState
                {
                    Id = "system-dim",
                    Effect = "static-solid",
                    Visible = true,
                    Blend = "Normal",
                    Opacity = (float)(opacity * dim),
                    LumaKey = false,
                    Params = new Dictionary<string, string> { ["color"] = "#000000" },
                });
            }
        }
        layers.Add(new LayerState
        {
            Id = "system-rule",
            Effect = target.EffectId,
            Visible = true,
            Blend = "Normal",
            Opacity = opacity,
            LumaKey = false,
            Params = target.Params == null ? null : new Dictionary<string, string>(target.Params),
        });
        return layers;
    }

    private void ApplyOverlayLayersLocked()
    {
        foreach (var slot in _slots) ApplyEngineToSlotLocked(slot, refreshCanvas: false);
        _nextFrame = 0;
        _forceFrameAll = true;
        _staticHoldActive = false;
        _lastRenderStartMs = 0;
    }

    /// <summary>用户主动切换灯效/预设/设备图层时立即收回控制权。</summary>
    private void NotifyManualSystemRuleSwitchLocked()
    {
        _systemRuleArbiter.NotifyManualEffectSwitch();
        _fadeTarget = null;
        _appliedSystemTarget = null;
        _appliedLightSource = ActiveLightSource.Base;
        // 强制重建一次，确保被清除的顶层覆盖层从引擎层栈移除。
        _arbiterLayers = null;
        _arbiterReplace = true;
        bool continuous = false;
        SyncSystemOverlayLocked(_clock.Elapsed.TotalSeconds, ref continuous);
    }

    /// <summary>设置页「结束速览」/同热键再按：立即退出并恢复常规或报警灯效。</summary>
    public bool EndSystemPeek()
    {
        bool changed;
        lock (_gate)
        {
            if (_stopping) return false;
            if (!_systemRuleArbiter.HasPeek) return false;
            _systemRuleArbiter.EndPeek();
            _fadeTarget = null;
            _appliedSystemTarget = null;
            _appliedLightSource = ActiveLightSource.Base;
            _arbiterLayers = null;
            _arbiterReplace = true;
            bool continuous = false;
            changed = SyncSystemOverlayLocked(_clock.Elapsed.TotalSeconds, ref continuous);
        }
        if (changed)
        {
            SyncSignalSources();
            SyncNativeDevices();
            RequestFrameNow();
        }
        return true;
    }

    private void HandleSystemRuleHotkey(HotkeyAction action)
    {
        string message;
        bool changed = false;
        lock (_gate)
        {
            if (_stopping) return;
            double now = _clock.Elapsed.TotalSeconds;
            bool continuous = false;
            if (action == HotkeyAction.PeekSystemRule)
            {
                if (_systemRuleArbiter.HasPeek)
                {
                    _systemRuleArbiter.EndPeek();
                    _fadeTarget = null;
                    _appliedSystemTarget = null;
                    _appliedLightSource = ActiveLightSource.Base;
                    _arbiterLayers = null;
                    _arbiterReplace = true;
                    message = "全局热键：系统状态速览已结束";
                }
                else
                {
                    var target = BuildSystemPeekTargetLocked();
                    double seconds = Math.Clamp(_hotkeyConfig?.SystemPeekSeconds ?? HotkeyConfig.DefaultSystemPeekSeconds, 1, 60);
                    _systemRuleArbiter.TriggerTimedPeek(target, now, seconds);
                    _nextSignalPoll = 0;
                    message = $"全局热键：系统状态速览 {seconds:0}s";
                }
                changed = SyncSystemOverlayLocked(now, ref continuous);
                if (!_systemRuleArbiter.HasPeek) goto done;
                StepSystemRulesLocked(now, ref changed, ref continuous);
            }
            else
            {
                var target = BuildSystemPeekTargetLocked();
                bool on = _systemRuleArbiter.TogglePeek(target);
                if (!on)
                {
                    _fadeTarget = null;
                    _appliedSystemTarget = null;
                    _appliedLightSource = ActiveLightSource.Base;
                    _arbiterLayers = null;
                    _arbiterReplace = true;
                }
                else
                {
                    _nextSignalPoll = 0;
                }
                message = on ? "全局热键：系统状态持续显示开" : "全局热键：系统状态持续显示关";
                changed = SyncSystemOverlayLocked(now, ref continuous);
                if (on) StepSystemRulesLocked(now, ref changed, ref continuous);
            }
            done: ;
        }
        if (changed)
        {
            SyncSignalSources();
            SyncNativeDevices();
            RequestFrameNow();
        }
        Report(message);
    }

    private SystemRuleTarget BuildSystemPeekTargetLocked()
    {
        string content = HotkeyConfig.NormalizePeekContent(_hotkeyConfig?.SystemPeekContent);
        double dim = double.IsFinite(_hotkeyConfig?.SystemPeekDim ?? HotkeyConfig.DefaultSystemPeekDim)
            ? Math.Clamp(_hotkeyConfig?.SystemPeekDim ?? HotkeyConfig.DefaultSystemPeekDim, 0.0, 1.0)
            : HotkeyConfig.DefaultSystemPeekDim;
        string mode = content == "dashboard" ? SystemStatusEffect.ModeDashboard : SystemStatusEffect.ModeBar;
        string metric = content switch
        {
            "cpu" => SystemRuleOptions.MetricCpu,
            "memory" => SystemRuleOptions.MetricMemory,
            _ => SystemRuleOptions.MetricBattery,
        };
        var parameters = new Dictionary<string, string>
        {
            ["mode"] = mode,
            ["metric"] = metric,
            ["dim"] = dim.ToString("0.##", CultureInfo.InvariantCulture),
            ["fadeMs"] = "180",
            ["pollMs"] = "1000",
        };
        return new SystemRuleTarget("peek-" + content, SystemStatusEffect.EffectId, parameters, SystemRuleOptions.CompositionOverlay, dim);
    }

    private static bool SameSystemTarget(SystemRuleTarget? a, SystemRuleTarget? b)
    {
        if (a == null || b == null) return a == null && b == null;
        if (!string.Equals(a.RuleId, b.RuleId, StringComparison.Ordinal)
            || !string.Equals(a.EffectId, b.EffectId, StringComparison.Ordinal)
            || !string.Equals(a.Composition, b.Composition, StringComparison.Ordinal)
            || Math.Abs(a.Dim - b.Dim) > 1e-6) return false;
        return SameParams(ToDict(a.Params), ToDict(b.Params));
    }

    private static Dictionary<string, string>? ToDict(IReadOnlyDictionary<string, string>? source) =>
        source == null ? null : new Dictionary<string, string>(source);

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
                || !string.Equals(x.Trigger, y.Trigger, StringComparison.Ordinal)
                || !string.Equals(x.Metric, y.Metric, StringComparison.Ordinal)
                || !string.Equals(x.Operator, y.Operator, StringComparison.Ordinal)
                || x.Threshold != y.Threshold
                || x.DurationSeconds != y.DurationSeconds
                || !string.Equals(x.EventId, y.EventId, StringComparison.Ordinal)
                || !string.Equals(x.EventValue, y.EventValue, StringComparison.Ordinal)
                || !string.Equals(x.EffectId, y.EffectId, StringComparison.Ordinal)
                || !string.Equals(x.Lifecycle, y.Lifecycle, StringComparison.Ordinal)
                || x.ActionSeconds != y.ActionSeconds
                || !string.Equals(x.Composition, y.Composition, StringComparison.Ordinal)
                || Math.Abs(x.Dim - y.Dim) > 1e-6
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
