using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class IdleEcoTests
{
    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 3500)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(15).ConfigureAwait(false);
        }
        return condition();
    }

    private static LayerState StaticLayer(string color) => new()
    {
        Id = "l1",
        Effect = "static",
        Visible = true,
        Blend = "Normal",
        Opacity = 1,
        Params = new Dictionary<string, string> { ["color"] = color },
    };

    [Fact]
    public void Engine_EcoIdle_CapsBrightnessAndSpeedWithoutBlackout()
    {
        var state = new LightingState
        {
            TargetFps = 60,
            IdleTimeoutSeconds = 1,
            IdleAction = "eco",
            IdleEcoMaxFps = 10,
            IdleEcoBrightnessCap = 0.35,
            IdleEcoSpeedScale = 0.5,
            Layers = [StaticLayer("#ff0000")],
        };
        var harness = RenderHarness.Create(state);

        var normal = harness.FrameAt(0)[0];
        Assert.Equal(255, normal.R);
        Assert.Equal(60, harness.Engine.EffectiveFpsAt(0.5));

        Assert.Equal(1.0, harness.Engine.IdleFadeLevelAt(2), 6);
        Assert.Equal(10, harness.Engine.EffectiveFpsAt(2));
        var eco = harness.FrameAt(0.5);
        Assert.Equal(0.5, harness.Engine.WorldTime, 6);
        var dim = harness.FrameAt(2.0)[0];
        Assert.Equal(new LinearRgba(0.35f, 0f, 0f, 1f).ToOpaqueSrgb().R, dim.R);
        Assert.True(dim.R > 0 && dim.R < 255);
        Assert.Equal(1.25, harness.Engine.WorldTime, 6);

        harness.Engine.NotifyUserActivity(2.1);
        Assert.Equal(60, harness.Engine.EffectiveFpsAt(2.2));
        Assert.Equal(255, harness.FrameAt(2.2)[0].R);
    }

    [Fact]
    public async Task Runtime_EcoIdle_DimsAndRecoversOnActivity_OffStillBlacksOut()
    {
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9101:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                TargetFps = 60,
                IdleTimeoutSeconds = 1,
                IdleAction = "eco",
                IdleEcoMaxFps = 10,
                IdleEcoBrightnessCap = 0.35,
                IdleEcoSpeedScale = 0.5,
                WakeFadeSeconds = 0,
            },
        };
        doc.Devices[dev.Key.Value] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            SyncMode = "independent",
            CoordRect = new CoordRect(),
            Brightness = 1,
            Enabled = true,
            Layers = [StaticLayer("#ff0000")],
        };

        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R > 0.95f));
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R is > 0.2f and < 0.5f), "eco should cap brightness without blackout");
        Assert.True(dev.SoftwareStreaming);
        Assert.Equal(0, dev.HandBackCalls);

        runtime.NotifyUserActivity();
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R > 0.95f), "activity should restore full brightness");

        var global = runtime.GetGlobalStateSnapshot();
        global.IdleAction = "off";
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R < 0.01f), "off action should black out on idle");
        await runtime.StopAsync();
    }
}
