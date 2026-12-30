using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using Xunit;

namespace TopLapRgb.Tests;

public class EnginePolicyTests
{
    private static LightingState State(string effect, params (string Key, string Value)[] parameters)
    {
        var p = new Dictionary<string, string>();
        foreach (var (k, v) in parameters) p[k] = v;
        return new LightingState
        {
            Layers = [new LayerState { Id = "l1", Effect = effect, Params = p }],
        };
    }

    [Fact]
    public void ParamReader_NonFiniteFloatFallsBackToSchemaDefault()
    {
        var schema = new[] { new ParamDef("speed", "速度", ParamKind.Slider, "group", "0.5", 0, 1, 0.01) };
        var reader = new ParamReader(schema, new Dictionary<string, string> { ["speed"] = "NaN" });
        Assert.Equal(0.5f, reader.GetFloat("speed"));
    }

    [Fact]
    public void AudioConsumersActive_TracksVisibleAudioLayers()
    {
        var engine = new LightingEngine(TestLayouts.Generic(), new StubAudio());
        var state = State(AudioVizEffect.EffectId);
        engine.ApplyState(state);
        Assert.True(engine.AudioConsumersActive);

        state.Layers[0].Visible = false;
        engine.ApplyState(state);
        Assert.False(engine.AudioConsumersActive);

        state.Layers[0].Visible = true;
        state.Layers[0].Effect = WaveEffect.EffectId;
        engine.ApplyState(state);
        Assert.False(engine.AudioConsumersActive);

        state.Layers.Add(new LayerState { Id = "bg", Effect = "static-solid", Visible = true });
        state.Layers[0].Effect = AudioVizEffect.EffectId;
        state.Layers[0].Visible = false;
        engine.ApplyState(state);
        Assert.False(engine.AudioConsumersActive);
    }

    [Fact]
    public void ScreenConsumersActive_TracksVisibleScreenLayers()
    {
        var engine = new LightingEngine(TestLayouts.Generic(), screen: new StubScreen());
        var state = State(ScreenAmbientEffect.EffectId);
        engine.ApplyState(state);
        Assert.True(engine.ScreenConsumersActive);

        state.Layers[0].Visible = false;
        engine.ApplyState(state);
        Assert.False(engine.ScreenConsumersActive);

        state.Layers[0].Visible = true;
        state.Layers[0].Opacity = 0.5;
        engine.ApplyState(state);
        Assert.True(engine.ScreenConsumersActive);
        state.Layers[0].Opacity = 0;
        engine.ApplyState(state);
        Assert.False(engine.ScreenConsumersActive);
        state.Layers[0].Opacity = 1;

        state.Layers[0].Visible = true;
        state.Layers[0].Effect = WaveEffect.EffectId;
        engine.ApplyState(state);
        Assert.False(engine.ScreenConsumersActive);
    }

    [Fact]
    public void PowerSave_TakesMinOfEveryCap()
    {
        var state = State(WaveEffect.EffectId);
        state.TargetFps = 60;
        state.Brightness = 0.9;
        state.GlobalSpeedScale = 0.5;
        state.PowerEnv = PowerEnv.DC;
        state.DcPolicy = DcPolicy.PowerSave;
        state.DcMaxFps = 15;
        state.DcBrightnessCap = 0.5;
        state.DcSpeedScale = 0.7;
        var engine = new LightingEngine(TestLayouts.Generic());
        engine.ApplyState(state);
        Assert.Equal(15, engine.EffectiveFps);
        Assert.Equal(0.5f, engine.EffectiveBrightness);
        Assert.Equal(0.5f, engine.EffectiveSpeedScale);

        state.GlobalSpeedScale = 1.0;
        engine.ApplyState(state);
        Assert.Equal(0.7f, engine.EffectiveSpeedScale);

        state.PowerEnv = PowerEnv.AC;
        engine.ApplyState(state);
        Assert.Equal(60, engine.EffectiveFps);
        Assert.Equal(0.9f, engine.EffectiveBrightness);
        Assert.Equal(1.0f, engine.EffectiveSpeedScale);
    }

    [Fact]
    public void PowerSave_CapsFinalBrightness_OnlyOnBattery()
    {
        var state = State(StaticSolidEffect.EffectId, ("color", "#808080"));
        state.Brightness = 1;
        state.DcBrightnessCap = 0.5;
        state.PowerEnv = PowerEnv.DC;
        state.DcPolicy = DcPolicy.PowerSave;
        var dc = RenderHarness.Create(state).FrameAt(0.1);
        Assert.All(dc, c => Assert.InRange(c.R, 91, 93));

        state.PowerEnv = PowerEnv.AC;
        var ac = RenderHarness.Create(state).FrameAt(0.1);
        Assert.All(ac, c => Assert.InRange(c.R, 127, 129));
    }

    [Fact]
    public void DcPolicyOff_KeepsOnlyStaticLayer()
    {
        var wave = new LayerState { Id = "w", Effect = WaveEffect.EffectId, Params = new() { ["color"] = "#ffffff", ["color2"] = "#000000", ["speed"] = "0.45" } };
        var bg = new LayerState { Id = "s", Effect = StaticSolidEffect.EffectId, Params = new() { ["color"] = "#404040" } };
        var state = new LightingState { PowerEnv = PowerEnv.DC, DcPolicy = DcPolicy.Off, Layers = [bg, wave] };
        var off = RenderHarness.Create(state).FrameAt(0.7);
        Assert.All(off, c => Assert.Equal(new RgbColor(0x40, 0x40, 0x40, 255), c));

        state.PowerEnv = PowerEnv.AC;
        var normal = RenderHarness.Create(state).FrameAt(0.7);
        Assert.NotEqual(off, normal);

        state.PowerEnv = PowerEnv.DC;
        state.Layers = [wave];
        var dark = RenderHarness.Create(state).FrameAt(0.7);
        Assert.All(dark, c => Assert.Equal(new RgbColor(0, 0, 0, 255), c));
    }

    [Fact]
    public void IncrementalWorldTime_DoesNotJumpWhenSpeedScaleChanges()
    {
        var state = State(WaveEffect.EffectId, ("speed", "0.45"));
        var harness = RenderHarness.Create(state);
        harness.FrameAt(1.0);
        Assert.Equal(1.0, harness.Engine.WorldTime, 6);

        state.PowerEnv = PowerEnv.DC;
        state.DcPolicy = DcPolicy.PowerSave;
        harness.Engine.ApplyState(state);
        harness.FrameAt(1.1);
        Assert.Equal(1.08, harness.Engine.WorldTime, 6);

        state.PowerEnv = PowerEnv.AC;
        harness.Engine.ApplyState(state);
        harness.FrameAt(1.2);
        Assert.Equal(1.18, harness.Engine.WorldTime, 6);
    }

    [Fact]
    public void IdleTimeout_BlanksFrameUntilActivityResumes()
    {
        var state = State(StaticSolidEffect.EffectId, ("color", "#ff0000"));
        state.IdleTimeoutSeconds = 2;
        state.IdleFadeSeconds = 0;
        state.IdleAction = LightingOptions.IdleActionOff;
        var harness = RenderHarness.Create(state);

        Assert.Equal(new RgbColor(255, 0, 0, 255), harness.FrameAt(0)[0]);
        Assert.Equal(new RgbColor(0, 0, 0, 255), harness.FrameAt(2.5)[0]);

        harness.Engine.NotifyUserActivity(2.6);
        Assert.Equal(new RgbColor(255, 0, 0, 255), harness.FrameAt(2.7)[0]);
        Assert.Equal(new RgbColor(0, 0, 0, 255), harness.FrameAt(5.0)[0]);

        harness.Engine.Trigger(0, 5.1);
        Assert.Equal(new RgbColor(255, 0, 0, 255), harness.FrameAt(5.2)[0]);
    }

    [Fact]
    public void IdleTimeout_FadeSecondsAttenuatesFrameBeforeBlack()
    {
        var state = State(StaticSolidEffect.EffectId, ("color", "#ff0000"));
        state.IdleTimeoutSeconds = 2;
        state.IdleFadeSeconds = 1;
        state.IdleAction = LightingOptions.IdleActionOff;
        var harness = RenderHarness.Create(state);

        Assert.Equal(1.0, harness.Engine.IdleFadeLevelAt(2.0), 6);
        Assert.Equal(0.75, harness.Engine.IdleFadeLevelAt(2.25), 6);
        Assert.Equal(0.5, harness.Engine.IdleFadeLevelAt(2.5), 6);
        Assert.Equal(0.0, harness.Engine.IdleFadeLevelAt(3.0), 6);
        Assert.Equal(0.0, harness.Engine.IdleFadeLevelAt(3.5), 6);

        var mid = harness.FrameAt(2.5)[0];
        Assert.True(mid.R > 0 && mid.R < 255, $"expected attenuated red, got {mid.R}");

        harness.Engine.NotifyUserActivity(2.6);
        Assert.Equal(1.0, harness.Engine.IdleFadeLevelAt(2.7), 6);
        Assert.Equal(new RgbColor(255, 0, 0, 255), harness.FrameAt(2.7)[0]);
        Assert.Equal(new RgbColor(0, 0, 0, 255), harness.FrameAt(5.7)[0]);
    }

    [Fact]
    public void IdleTimeout_IsIdleAtTracksActivity()
    {
        var state = State(StaticSolidEffect.EffectId, ("color", "#ff0000"));
        state.IdleTimeoutSeconds = 2;
        var harness = RenderHarness.Create(state);
        _ = harness.FrameAt(0);
        Assert.False(harness.Engine.IsIdleAt(0));
        Assert.False(harness.Engine.IsIdleAt(2.0));
        Assert.True(harness.Engine.IsIdleAt(2.1));
        harness.Engine.NotifyUserActivity(2.2);
        Assert.False(harness.Engine.IsIdleAt(2.3));
        Assert.True(harness.Engine.IsIdleAt(4.3));
    }

    [Fact]
    public void RunMode_NotActiveSoftware_EmitsBlack()
    {
        var state = State(StaticSolidEffect.EffectId, ("color", "#ffffff"));
        state.RunMode = RunMode.FirmwareNative;
        var harness = RenderHarness.Create(state);
        Assert.All(harness.FrameAt(0.1), c => Assert.Equal(new RgbColor(0, 0, 0, 255), c));
        state.RunMode = RunMode.Idle;
        harness.Engine.ApplyState(state);
        Assert.All(harness.FrameAt(0.2), c => Assert.Equal(new RgbColor(0, 0, 0, 255), c));
    }
}
