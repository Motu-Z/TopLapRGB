using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class IdleOverrideTests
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

    private static LayerState RedLayer() => new()
    {
        Id = "l1",
        Effect = "static-solid",
        Visible = true,
        Blend = "Normal",
        Opacity = 1,
        Params = new Dictionary<string, string> { ["color"] = "#ff0000" },
    };

    private static DeviceLightingState DeviceState(string layoutId, DeviceIdleOverride? idleOverride = null) => new()
    {
        LayoutId = layoutId,
        SyncMode = "independent",
        CoordRect = new CoordRect(),
        Brightness = 1,
        Enabled = true,
        TargetFps = 30,
        IdleOverride = idleOverride,
        Layers = [RedLayer()],
    };

    private static bool IsRed(FakeLightingDevice dev) =>
        dev.LastSubmittedFrame is { Length: > 0 } f && f.Any(c => c.R > 0.95f);

    private static bool IsBlack(FakeLightingDevice dev) =>
        dev.LastSubmittedFrame is { Length: > 0 } f && f.All(c => c.R < 0.01f && c.G < 0.01f && c.B < 0.01f);

    [Fact]
    public async Task Runtime_IdleOverride_DefaultFollowsGlobalAndResumes()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9201:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 1,
                IdleFadeSeconds = 0,
                IdleAction = "off",
                WakeFadeSeconds = 0,
            },
        };
        doc.Devices[dev.Key.Value] = DeviceState(layout.Id);
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsRed(dev)));
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsBlack(dev)), "follow-global should black out after global timeout");
        Assert.Equal(0, dev.HandBackCalls);
        runtime.NotifyUserActivity();
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsRed(dev)), "activity should resume software streaming");
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IdleOverride_IndependentTimeoutTriggersBeforeGlobal()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(1);
        var a = new FakeLightingDevice(key: "hid:FAKE:9202:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:9203:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 30,
                IdleFadeSeconds = 0,
                IdleAction = "off",
                WakeFadeSeconds = 0,
            },
        };
        doc.Devices[a.Key.Value] = DeviceState(layout.Id, new DeviceIdleOverride
        {
            TimeoutSeconds = 1,
            Behavior = DeviceIdleBehavior.Blackout,
            IdleFadeSeconds = 0,
            WakeFadeSeconds = 0,
        });
        doc.Devices[b.Key.Value] = DeviceState(layout.Id);
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = a, Layout = layout },
                new RuntimeDeviceOptions { Device = b, Layout = layout },
            ],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => a.SoftwareStreaming && IsRed(a) && b.SoftwareStreaming && IsRed(b)));
        Assert.True(await WaitUntil(() => IsBlack(a)), "device override timeout should black out first");
        Assert.True(b.SoftwareStreaming && IsRed(b), "other device should keep following global timeout");
        Assert.Equal(0, b.HandBackCalls);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IdleOverride_NeverStaysLitWhileOthersIdle()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(1);
        var a = new FakeLightingDevice(key: "hid:FAKE:9204:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:9205:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 1,
                IdleFadeSeconds = 0,
                IdleAction = "off",
                WakeFadeSeconds = 0,
            },
        };
        doc.Devices[a.Key.Value] = DeviceState(layout.Id, new DeviceIdleOverride
        {
            TimeoutSeconds = 0,
            Behavior = DeviceIdleBehavior.Blackout,
            IdleFadeSeconds = 0,
            WakeFadeSeconds = 0,
        });
        doc.Devices[b.Key.Value] = DeviceState(layout.Id);
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = a, Layout = layout },
                new RuntimeDeviceOptions { Device = b, Layout = layout },
            ],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => a.SoftwareStreaming && IsRed(a) && b.SoftwareStreaming && IsRed(b)));
        Assert.True(await WaitUntil(() => IsBlack(b)), "follow-global device should black out");
        Assert.True(a.SoftwareStreaming && IsRed(a), "Never override should keep device lit");
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IdleOverride_FullOverrideBeatsGlobalAndResumes()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9206:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 0,
                IdleFadeSeconds = 5,
                IdleAction = "eco",
                WakeFadeSeconds = 5,
            },
        };
        doc.Devices[dev.Key.Value] = DeviceState(layout.Id, new DeviceIdleOverride
        {
            TimeoutSeconds = 1,
            Behavior = DeviceIdleBehavior.Blackout,
            IdleFadeSeconds = 0,
            WakeFadeSeconds = 0,
        });
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsRed(dev)));
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsBlack(dev), 2500),
            "full override should black out even when global is Never + Eco with long fade");
        Assert.Equal(0, dev.HandBackCalls);
        runtime.NotifyUserActivity();
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsRed(dev)), "activity should resume software streaming");
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IdleOverride_Eco_UsesDeviceCaps()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9208:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 1,
                IdleFadeSeconds = 0,
                IdleAction = "eco",
                WakeFadeSeconds = 0,
                IdleEcoBrightnessCap = 0.2,
            },
        };
        doc.Devices[dev.Key.Value] = DeviceState(layout.Id, new DeviceIdleOverride
        {
            TimeoutSeconds = 1,
            Behavior = DeviceIdleBehavior.Eco,
            IdleFadeSeconds = 0,
            WakeFadeSeconds = 0,
            IdleEcoBrightnessCap = 0.6,
            IdleEcoSpeedScale = 0.25,
        });
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsRed(dev)));
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 1 } f && f[0].R is > 0.45f and < 0.75f),
            "device eco override should dim to its own brightness cap instead of the global cap");
        Assert.True(dev.SoftwareStreaming);
        Assert.Equal(0, dev.HandBackCalls);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ManualGlobalIdle_OverridesPerDevicePolicy()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9207:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 0,
                IdleFadeSeconds = 0,
                IdleAction = "off",
                WakeFadeSeconds = 0,
            },
        };
        doc.Devices[dev.Key.Value] = DeviceState(layout.Id, new DeviceIdleOverride
        {
            TimeoutSeconds = 0,
            Behavior = DeviceIdleBehavior.Eco,
            IdleFadeSeconds = 0,
            WakeFadeSeconds = 0,
        });
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsRed(dev)));

        var global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Idle;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsBlack(dev)),
            "manual Idle should black out all software devices regardless of per-device policy");
        Assert.Equal(0, dev.HandBackCalls);
        Assert.Equal(DeviceControlSource.Software, runtime.GetDeviceState(dev.Key.Value)!.ControlSource);

        global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Active;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming && IsRed(dev)), "manual resume should restore software output");
        await runtime.StopAsync();
    }
}
