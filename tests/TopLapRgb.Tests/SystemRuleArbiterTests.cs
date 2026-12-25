using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class SystemRuleArbiterTests
{
    private static SystemRuleTarget Target(string id, string effect = "static-solid") => new(id, effect);

    [Fact]
    public void ManualSwitchClearsHotkeyToggleAndTimedPeek()
    {
        var arbiter = new SystemRuleArbiter();
        Assert.Equal(ActiveLightSource.Base, arbiter.Evaluate(0).Source);

        Assert.True(arbiter.TogglePeek(Target("cpu-temp")));
        Assert.Equal(ActiveLightSource.HotkeyToggle, arbiter.Evaluate(0.5).Source);

        arbiter.NotifyManualEffectSwitch();
        var after = arbiter.Evaluate(0.6);
        Assert.Equal(ActiveLightSource.Base, after.Source);
        Assert.Null(after.Target);

        // 有报警规则时，手动切换清掉 HotkeyToggle 后回到 ThresholdRule
        arbiter.SetThresholdRule(Target("temp-alert", "breathing"));
        arbiter.TogglePeek(Target("fan-speed"));
        Assert.Equal(ActiveLightSource.HotkeyToggle, arbiter.Evaluate(1.0).Source);
        arbiter.NotifyManualEffectSwitch();
        Assert.Equal(ActiveLightSource.ThresholdRule, arbiter.Evaluate(1.1).Source);

        // 手动切换同样取消点按 N 秒倒计时（不再自动恢复）
        arbiter.TriggerTimedPeek(Target("battery"), nowSeconds: 2.0, durationSeconds: 3.0);
        Assert.Equal(ActiveLightSource.HotkeyPeek, arbiter.Evaluate(2.5).Source);
        arbiter.NotifyManualEffectSwitch();
        Assert.Equal(ActiveLightSource.ThresholdRule, arbiter.Evaluate(2.6).Source);
        Assert.Equal(ActiveLightSource.ThresholdRule, arbiter.Evaluate(6.0).Source);
    }

    [Fact]
    public void TimedPeekExpiryFallsBackToActiveThresholdRuleThenBase()
    {
        var arbiter = new SystemRuleArbiter();
        var rule = Target("temp-alert", "breathing");
        arbiter.SetThresholdRule(rule);
        arbiter.TriggerTimedPeek(Target("gpu-load"), nowSeconds: 10.0, durationSeconds: 2.0);

        Assert.Equal(ActiveLightSource.HotkeyPeek, arbiter.Evaluate(11.9).Source);
        var expired = arbiter.Evaluate(12.0);
        Assert.Equal(ActiveLightSource.ThresholdRule, expired.Source);
        Assert.Equal("temp-alert", expired.Target!.RuleId);

        // 无报警规则时到期回 Base
        var arb2 = new SystemRuleArbiter();
        arb2.TriggerTimedPeek(Target("gpu-load"), nowSeconds: 0, durationSeconds: 1.0);
        Assert.Equal(ActiveLightSource.HotkeyPeek, arb2.Evaluate(0.5).Source);
        Assert.Equal(ActiveLightSource.Base, arb2.Evaluate(1.0).Source);
    }

    [Fact]
    public void HoldPeekPriorityAndReleaseReturnsToThresholdRuleAndSameToggleReverts()
    {
        var arbiter = new SystemRuleArbiter();
        arbiter.SetThresholdRule(Target("rule"));
        arbiter.BeginHoldPeek(Target("hold"));
        Assert.Equal(ActiveLightSource.HotkeyPeek, arbiter.Evaluate(0).Source);
        arbiter.EndHoldPeek("other");
        Assert.Equal(ActiveLightSource.HotkeyPeek, arbiter.Evaluate(0.1).Source);
        arbiter.EndHoldPeek("hold");
        Assert.Equal(ActiveLightSource.ThresholdRule, arbiter.Evaluate(0.2).Source);

        Assert.True(arbiter.TogglePeek(Target("tog")));
        Assert.False(arbiter.TogglePeek(Target("tog")));
        Assert.Equal(ActiveLightSource.ThresholdRule, arbiter.Evaluate(0.3).Source);
    }
}
