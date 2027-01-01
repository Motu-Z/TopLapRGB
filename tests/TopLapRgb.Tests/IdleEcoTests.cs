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
        Effect = "static-solid",
        Visible = true,
        Blend = "Normal",
        Opacity = 1,
        Params = new Dictionary<string, string> { ["color"] = color },
    };

    /// <summary>按帧率步进渲染到目标时刻；dt 已限幅到单帧区间，大步长跨帧需逐帧推进。</summary>
    private static RgbColor[] RunTo(RenderHarness harness, ref double t, double seconds, double fps = 60)
    {
        RgbColor[] frame = harness.FrameAt(t);
        while (t < seconds)
        {
            t = Math.Min(seconds, t + 1.0 / fps);
            frame = harness.FrameAt(t);
        }
        return frame;
    }

    [Fact]
    public void Engine_EcoIdle_CapsBrightnessAndSpeedWithoutBlackout()
    {
        var state = new LightingState
        {
            TargetFps = 60,
            IdleTimeoutSeconds = 1,
            IdleFadeSeconds = 2,
            WakeFadeSeconds = 2,
            IdleAction = "eco",
            IdleEcoMaxFps = 20,
            IdleEcoBrightnessCap = 0.6,
            IdleEcoSpeedScale = 0.25,
            Layers = [StaticLayer("#ff0000")],
        };
        var harness = RenderHarness.Create(state);
        double t = 0;

        Assert.Equal(255, harness.FrameAt(0)[0].R);
        Assert.Equal(60, harness.Engine.EffectiveFpsAt(0.5));

        Assert.Equal(1.0, harness.Engine.IdleFadeLevelAt(2), 6);
        RunTo(harness, ref t, 0.5);
        Assert.Equal(20, harness.Engine.EffectiveFpsAt(1.5));
        Assert.Equal(0.5, harness.Engine.WorldTime, 6);
        int midDim = new LinearRgba(0.9f, 0f, 0f, 1f).ToOpaqueSrgb().R;
        Assert.Equal(midDim, RunTo(harness, ref t, 1.5)[0].R);
        Assert.Equal(20, harness.Engine.EffectiveFpsAt(3.0));
        var dim = RunTo(harness, ref t, 3.0)[0];
        Assert.Equal(new LinearRgba(0.6f, 0f, 0f, 1f).ToOpaqueSrgb().R, dim.R);
        Assert.True(dim.R > 0 && dim.R < midDim);
        // 0.5 常速 + 1.0→1.5 边界起 eco(0.25) + 1.5→3.0 eco(0.25)：未缩放应为 3.0。
        Assert.InRange(harness.Engine.WorldTime, 1.4, 1.6);

        harness.Engine.NotifyUserActivity(3.1);
        Assert.Equal(60, harness.Engine.EffectiveFpsAt(3.2));
        Assert.Equal(dim.R, harness.FrameAt(3.1)[0].R);
        int mid = new LinearRgba(0.7f, 0f, 0f, 1f).ToOpaqueSrgb().R;
        Assert.Equal(mid, harness.FrameAt(3.6)[0].R);
        Assert.True(mid > dim.R && mid < 255);
    }

    [Fact]
    public void Engine_LargeRenderGap_ClampsAnimClock()
    {
        var harness = RenderHarness.Create(new LightingState
        {
            TargetFps = 15,
            Layers = [StaticLayer("#00ff00")],
        });
        harness.FrameAt(0);
        // 模拟长时间无渲染后的恢复帧：WorldTime 按真实间隔累计，动画时钟只推进少量帧区间，动画不瞬移。
        harness.FrameAt(30.0);
        Assert.Equal(30.0, harness.Engine.WorldTime, 6);
        double cap = 2.5 / 15.0;
        Assert.True(harness.Engine.AnimTime <= cap + 1e-6, $"animTime={harness.Engine.AnimTime}");
    }

    [Fact]
    public void Engine_EcoIdle_WithoutWakeFade_RestoresImmediately()
    {
        var state = new LightingState
        {
            TargetFps = 60,
            IdleTimeoutSeconds = 1,
            IdleFadeSeconds = 0,
            IdleAction = "eco",
            WakeFadeSeconds = 0,
            Layers = [StaticLayer("#ff0000")],
        };
        var harness = RenderHarness.Create(state);
        var dim = harness.FrameAt(2.0)[0];
        Assert.True(dim.R is > 0 and < 255);
        harness.Engine.NotifyUserActivity(2.1);
        Assert.Equal(255, harness.FrameAt(2.1)[0].R);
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
                IdleTimeoutSeconds = 1,
                IdleFadeSeconds = 0,
                IdleAction = "eco",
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
            TargetFps = 60,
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
