using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class WakeFadeTests
{
    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 2500)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(15).ConfigureAwait(false);
        }
        return condition();
    }

    private static DeviceLightingState DeviceState(KeyboardLayout layout, params LayerState[] layers) => new()
    {
        LayoutId = layout.Id,
        SyncMode = "independent",
        CoordRect = new CoordRect(),
        Brightness = 1,
        Enabled = true,
        Layers = layers.ToList(),
    };

    private static LayerState StaticLayer(string color) => new()
    {
        Id = "l1",
        Effect = "static-solid",
        Visible = true,
        Blend = "Normal",
        Opacity = 1,
        Params = new Dictionary<string, string> { ["color"] = color },
    };

    [Fact]
    public void Engine_WakeFade_RampsLinearlyAndResumesFromPartialLevel()
    {
        var state = new LightingState
        {
            WakeFadeSeconds = 4,
            Layers = [StaticLayer("#ffffff")],
        };
        var harness = RenderHarness.Create(state);

        harness.Engine.BeginWakeFade(0, 0);
        Assert.Equal(0.0, harness.Engine.WakeFadeLevelAt(0));
        Assert.Equal(0.25, harness.Engine.WakeFadeLevelAt(1), 6);
        Assert.Equal(0.5, harness.Engine.WakeFadeLevelAt(2), 6);
        Assert.Equal(1.0, harness.Engine.WakeFadeLevelAt(4), 6);

        Assert.Equal(new RgbColor(0, 0, 0, 255), harness.FrameAt(0)[0]);
        var mid = harness.FrameAt(1)[0];
        Assert.True(mid.R > 0 && mid.R < 255, $"expected intermediate brightness, got {mid.R}");
        Assert.Equal(new RgbColor(255, 255, 255, 255), harness.FrameAt(4)[0]);

        harness.Engine.BeginWakeFade(5, 0.5);
        Assert.Equal(0.5, harness.Engine.WakeFadeLevelAt(5), 6);
        Assert.Equal(0.75, harness.Engine.WakeFadeLevelAt(6), 6);
        Assert.Equal(1.0, harness.Engine.WakeFadeLevelAt(7), 6);

        state.WakeFadeSeconds = 0;
        harness.Engine.ApplyState(state);
        harness.Engine.BeginWakeFade(8, 0);
        Assert.Equal(1.0, harness.Engine.WakeFadeLevelAt(8));
    }

    [Fact]
    public async Task Runtime_WakeFade_AppliesOnStartIdleWakeAndReEnable()
    {
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9001:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 1,
                IdleFadeSeconds = 0,
                WakeFadeSeconds = 1,
                IdleAction = LightingOptions.IdleActionOff,
            },
        };
        doc.Devices[dev.Key.Value] = DeviceState(layout, StaticLayer("#ff0000"));
        doc.Devices[dev.Key.Value].TargetFps = 60;

        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R > 0.95f));
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R < 0.01f), "idle blackout expected");

        runtime.NotifyUserActivity();
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R > 0.03f && f[0].R < 0.95f, 1500), "idle wake should ramp in");
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R > 0.95f));

        var disabled = runtime.GetDeviceState(dev.Key.Value)!;
        disabled.Enabled = false;
        Assert.True(runtime.ApplyDeviceState(dev.Key.Value, disabled));
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R == 0f));
        var enabled = runtime.GetDeviceState(dev.Key.Value)!;
        enabled.Enabled = true;
        Assert.True(runtime.ApplyDeviceState(dev.Key.Value, enabled));
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R > 0.03f && f[0].R < 0.95f, 1500), "re-enable should ramp in");
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R > 0.95f));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_WakeFade_AppliesWhenSwitchingBackToSoftwareMode()
    {
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9002:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState { WakeFadeSeconds = 1 },
        };
        doc.Devices[dev.Key.Value] = DeviceState(layout, StaticLayer("#00ff00"));
        doc.Devices[dev.Key.Value].TargetFps = 60;

        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].G > 0.95f));

        var global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Idle;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].G == 0f));

        global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Active;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].G > 0.03f && f[0].G < 0.95f, 1500), "mode switch should ramp in");
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].G > 0.95f));
        await runtime.StopAsync();
    }
}
