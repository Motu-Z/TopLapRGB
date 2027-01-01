using TopLapRgb.Core;

namespace TopLapRgb.Host;

public enum ActiveLightSource
{
    Base,
    Scene,
    ThresholdRule,
    EventFeedback,
    HotkeyPeek,
    HotkeyToggle,
}

public sealed record SystemRuleTarget(
    string RuleId,
    string EffectId,
    IReadOnlyDictionary<string, string>? Params = null,
    string Composition = SystemRuleOptions.CompositionReplace,
    double Dim = SystemRuleOptions.DefaultDim);

/// <summary>
/// 系统状态外置规则与事件/快捷键速览仲裁器（纯触发层）。
/// 优先级：手动热键 / 离散事件瞬态反馈 &gt; 阈值报警 &gt; 场景切换 &gt; 常规灯效。
/// 严禁在此处或调用层硬编码 Caps/CapsLock/Esc 作为状态指示键位。
/// </summary>
public sealed class SystemRuleArbiter
{
    private readonly object _gate = new();
    private SystemRuleTarget? _activeRule;
    private SystemRuleTarget? _sceneTarget;
    private SystemRuleTarget? _topTarget;
    private ActiveLightSource _topSource = ActiveLightSource.Base;
    private bool _topIsToggle;
    private double _topExpiresAt = double.NaN;

    public (ActiveLightSource Source, SystemRuleTarget? Target) Evaluate(double nowSeconds)
    {
        lock (_gate)
        {
            ExpireTopLocked(nowSeconds);

            if (_topTarget != null)
                return (_topSource, _topTarget);

            if (_activeRule != null)
                return (ActiveLightSource.ThresholdRule, _activeRule);

            if (_sceneTarget != null)
                return (ActiveLightSource.Scene, _sceneTarget);

            return (ActiveLightSource.Base, null);
        }
    }

    /// <summary>当前是否处于热键速览/持续切换态（不触发到期清理）。</summary>
    public bool HasPeek
    {
        get
        {
            lock (_gate) return _topTarget != null && _topSource is ActiveLightSource.HotkeyPeek or ActiveLightSource.HotkeyToggle;
        }
    }

    /// <summary>当前顶层是否被事件瞬态反馈占用。</summary>
    public bool HasEventFeedback
    {
        get
        {
            lock (_gate) return _topTarget != null && _topSource == ActiveLightSource.EventFeedback;
        }
    }

    /// <summary>立即结束速览/持续显示态；有报警规则时回落到报警，否则回常规。</summary>
    public bool EndPeek()
    {
        lock (_gate)
        {
            if (_topTarget == null || _topSource is not (ActiveLightSource.HotkeyPeek or ActiveLightSource.HotkeyToggle)) return false;
            ClearTopLocked();
            return true;
        }
    }

    /// <summary>到期瞬间做最后清理；返回是否发生到期。</summary>
    public bool IsPeekActive(double nowSeconds)
    {
        lock (_gate)
        {
            ExpireTopLocked(nowSeconds);
            return _topTarget != null && _topSource is ActiveLightSource.HotkeyPeek or ActiveLightSource.HotkeyToggle;
        }
    }

    private void ExpireTopLocked(double nowSeconds)
    {
        if (_topTarget == null || _topIsToggle || double.IsNaN(_topExpiresAt) || nowSeconds < _topExpiresAt) return;
        ClearTopLocked();
    }

    private void ClearTopLocked()
    {
        _topTarget = null;
        _topSource = ActiveLightSource.Base;
        _topIsToggle = false;
        _topExpiresAt = double.NaN;
    }

    private void SetTopLocked(SystemRuleTarget target, ActiveLightSource source, bool toggle, double expiresAt)
    {
        _topTarget = target;
        _topSource = source;
        _topIsToggle = toggle;
        _topExpiresAt = expiresAt;
    }

    /// <summary>更新自动阈值/持续规则状态（传 null 表示当前无报警触发）。</summary>
    public void SetThresholdRule(SystemRuleTarget? rule)
    {
        lock (_gate) _activeRule = rule;
    }

    /// <summary>场景切换层（优先级低于阈值报警与顶层反馈）。</summary>
    public void SetSceneTarget(SystemRuleTarget? scene)
    {
        lock (_gate) _sceneTarget = scene;
    }

    /// <summary>触发按住式临时速览（松开时调用 EndHoldPeek）。</summary>
    public void BeginHoldPeek(SystemRuleTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate) SetTopLocked(target, ActiveLightSource.HotkeyPeek, false, double.NaN);
    }

    /// <summary>结束按住式临时速览；若报警规则仍激活则自动回到报警灯效，否则回到常规灯效。</summary>
    public void EndHoldPeek(string? ruleId = null)
    {
        lock (_gate)
        {
            if (_topTarget == null || _topSource != ActiveLightSource.HotkeyPeek || _topIsToggle) return;
            if (ruleId == null || string.Equals(_topTarget.RuleId, ruleId, StringComparison.Ordinal))
                ClearTopLocked();
        }
    }

    /// <summary>点按临时速览 N 秒；到期后按优先级恢复到激活的报警规则或常规灯效。</summary>
    public void TriggerTimedPeek(SystemRuleTarget target, double nowSeconds, double durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(target);
        double dur = Math.Max(0.5, durationSeconds);
        lock (_gate) SetTopLocked(target, ActiveLightSource.HotkeyPeek, false, nowSeconds + dur);
    }

    /// <summary>持续切换：再次触发相同 ruleId 时切回。</summary>
    public bool TogglePeek(SystemRuleTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            if (_topIsToggle && _topSource == ActiveLightSource.HotkeyToggle && _topTarget != null
                && string.Equals(_topTarget.RuleId, target.RuleId, StringComparison.Ordinal))
            {
                ClearTopLocked();
                return false;
            }
            SetTopLocked(target, ActiveLightSource.HotkeyToggle, true, double.NaN);
            return true;
        }
    }

    /// <summary>事件触发临时反馈，保留 N 秒后按优先级回落。</summary>
    public void TriggerEvent(SystemRuleTarget target, double nowSeconds, double durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(target);
        double dur = Math.Max(0.1, durationSeconds);
        lock (_gate) SetTopLocked(target, ActiveLightSource.EventFeedback, false, nowSeconds + dur);
    }

    /// <summary>事件持续切换：相同 ruleId 的下一次匹配事件切回。</summary>
    public bool ToggleEvent(SystemRuleTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            if (_topIsToggle && _topSource == ActiveLightSource.EventFeedback && _topTarget != null
                && string.Equals(_topTarget.RuleId, target.RuleId, StringComparison.Ordinal))
            {
                ClearTopLocked();
                return false;
            }
            SetTopLocked(target, ActiveLightSource.EventFeedback, true, double.NaN);
            return true;
        }
    }

    /// <summary>
    /// 手动打断语义：用户手动切换常规灯效时一律接管控制权，
    /// 同时清除临时速览（含倒计时）、事件反馈与持续切换态。
    /// </summary>
    public void NotifyManualEffectSwitch()
    {
        lock (_gate) ClearTopLocked();
    }

    public void Reset()
    {
        lock (_gate)
        {
            _activeRule = null;
            _sceneTarget = null;
            ClearTopLocked();
        }
    }
}
