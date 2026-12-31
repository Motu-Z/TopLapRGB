namespace TopLapRgb.Host;

public enum ActiveLightSource
{
    Base,
    ThresholdRule,
    HotkeyPeek,
    HotkeyToggle,
}

public sealed record SystemRuleTarget(string RuleId, string EffectId, IReadOnlyDictionary<string, string>? Params = null);

/// <summary>
/// 系统状态外置规则与快捷键速览仲裁器（契约 §4）。
/// 优先级：手动快捷键速览/切换 > 自动阈值/持续规则 > 当前常规灯效。
/// 严禁在此处或调用层硬编码 Caps/CapsLock/Esc 作为状态指示键位。
/// </summary>
public sealed class SystemRuleArbiter
{
    private readonly object _gate = new();
    private SystemRuleTarget? _activeRule;
    private SystemRuleTarget? _peekTarget;
    private bool _peekIsToggle;
    private double _peekExpiresAt = double.NaN;

    public (ActiveLightSource Source, SystemRuleTarget? Target) Evaluate(double nowSeconds)
    {
        lock (_gate)
        {
            ExpirePeekLocked(nowSeconds);

            if (_peekTarget != null)
                return (_peekIsToggle ? ActiveLightSource.HotkeyToggle : ActiveLightSource.HotkeyPeek, _peekTarget);

            if (_activeRule != null)
                return (ActiveLightSource.ThresholdRule, _activeRule);

            return (ActiveLightSource.Base, null);
        }
    }

    /// <summary>当前是否处于热键速览/持续切换态（到期后自动清除）。</summary>
    public bool IsPeekActive(double nowSeconds)
    {
        lock (_gate)
        {
            ExpirePeekLocked(nowSeconds);
            return _peekTarget != null;
        }
    }

    private void ExpirePeekLocked(double nowSeconds)
    {
        if (_peekTarget != null && !_peekIsToggle && !double.IsNaN(_peekExpiresAt) && nowSeconds >= _peekExpiresAt)
        {
            _peekTarget = null;
            _peekExpiresAt = double.NaN;
        }
    }

    /// <summary>更新自动阈值/持续规则状态（传 null 表示当前无报警触发）。</summary>
    public void SetThresholdRule(SystemRuleTarget? rule)
    {
        lock (_gate) _activeRule = rule;
    }

    /// <summary>触发按住式临时速览（松开时调用 EndHoldPeek）。</summary>
    public void BeginHoldPeek(SystemRuleTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            _peekTarget = target;
            _peekIsToggle = false;
            _peekExpiresAt = double.NaN;
        }
    }

    /// <summary>结束按住式临时速览；若报警规则仍激活则自动回到报警灯效，否则回到常规灯效。</summary>
    public void EndHoldPeek(string? ruleId = null)
    {
        lock (_gate)
        {
            if (_peekTarget == null || _peekIsToggle) return;
            if (ruleId == null || string.Equals(_peekTarget.RuleId, ruleId, StringComparison.Ordinal))
            {
                _peekTarget = null;
                _peekExpiresAt = double.NaN;
            }
        }
    }

    /// <summary>点按临时速览 N 秒；到期后按优先级恢复到激活的报警规则或常规灯效。</summary>
    public void TriggerTimedPeek(SystemRuleTarget target, double nowSeconds, double durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(target);
        double dur = Math.Max(0.5, durationSeconds);
        lock (_gate)
        {
            _peekTarget = target;
            _peekIsToggle = false;
            _peekExpiresAt = nowSeconds + dur;
        }
    }

    /// <summary>持续切换：再次触发相同 ruleId 时切回。</summary>
    public bool TogglePeek(SystemRuleTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            if (_peekIsToggle && _peekTarget != null && string.Equals(_peekTarget.RuleId, target.RuleId, StringComparison.Ordinal))
            {
                _peekTarget = null;
                _peekIsToggle = false;
                _peekExpiresAt = double.NaN;
                return false;
            }
            _peekTarget = target;
            _peekIsToggle = true;
            _peekExpiresAt = double.NaN;
            return true;
        }
    }

    /// <summary>
    /// 手动打断语义：用户手动切换常规灯效时一律接管控制权，
    /// 同时清除临时速览（含定时倒计时）与持续切换态（HotkeyToggle）。
    /// </summary>
    public void NotifyManualEffectSwitch()
    {
        lock (_gate)
        {
            _peekTarget = null;
            _peekIsToggle = false;
            _peekExpiresAt = double.NaN;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _activeRule = null;
            _peekTarget = null;
            _peekIsToggle = false;
            _peekExpiresAt = double.NaN;
        }
    }
}
