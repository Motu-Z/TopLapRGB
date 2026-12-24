using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class ContractV22Tests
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

    private static LayerState StaticLayer(string color, int[]? mask = null, Dictionary<int, string>? keyColors = null) => new()
    {
        Id = "l1",
        Effect = "static",
        Visible = true,
        Blend = "Normal",
        Opacity = 1,
        Params = new Dictionary<string, string> { ["color"] = color },
        Mask = mask,
        KeyColors = keyColors,
    };

    [Fact]
    public void EffectSupport_ResolvesByWhitelistMinCapZoneCountAndSystemSources()
    {
        var effects = EffectCatalog.CreateAll();
        var perKey = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsMask: true);

        string[] all = EffectSupport.Resolve(effects, perKey, audio: true, screen: true, telemetry: true);
        Assert.Equal(effects.Count, all.Length);
        Assert.Contains("wave", all);
        Assert.Contains("audio-viz", all);
        Assert.Contains("screen-ambient", all);
        Assert.Contains("sys-telemetry", all);

        string[] noSources = EffectSupport.Resolve(effects, perKey, audio: false, screen: false, telemetry: false);
        Assert.Contains("wave", noSources);
        Assert.DoesNotContain("audio-viz", noSources);
        Assert.DoesNotContain("screen-ambient", noSources);
        Assert.DoesNotContain("sys-telemetry", noSources);

        string[] telemetryOnlyMissing = EffectSupport.Resolve(effects, perKey, audio: true, screen: true, telemetry: false);
        Assert.Contains("audio-viz", telemetryOnlyMissing);
        Assert.Contains("screen-ambient", telemetryOnlyMissing);
        Assert.DoesNotContain("sys-telemetry", telemetryOnlyMissing);

        var logo = new DeviceCapabilities(
            HwCapability.None, 1, DeviceFormFactor.Logo, DefaultName: "EC Logo（X6 主板）",
            SupportedEffects: ["static", "breathing", "color-cycle"]);
        Assert.Equal(["static", "breathing", "color-cycle"], EffectSupport.Resolve(effects, logo, false, false, false));

        var lampArray = new DeviceCapabilities(HwCapability.None, 10, DeviceFormFactor.LampArray, SupportsLayers: true);
        Assert.Equal(all, EffectSupport.Resolve(effects, lampArray, true, true, true));

        var unadapted = new DeviceCapabilities(HwCapability.None, 0, DeviceFormFactor.Other);
        Assert.Empty(EffectSupport.Resolve(effects, unadapted, true, true, true));

        var oneZone = new DeviceCapabilities(HwCapability.None, 1, DeviceFormFactor.LightBar);
        string[] one = EffectSupport.Resolve(effects, oneZone, true, true, true);
        Assert.Equal(["static"], one);

        var fourZone = new DeviceCapabilities(HwCapability.None, 3, DeviceFormFactor.LightBar);
        string[] four = EffectSupport.Resolve(effects, fourZone, true, true, true);
        Assert.Contains("breathing", four);
        Assert.Contains("color-cycle", four);
        Assert.DoesNotContain("wave", four);
    }

    [Fact]
    public void StateDocument_RoundTripsV22FieldsAndDefaultsLegacyMissingFields()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-v22-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "state.json");
            var doc = new LightingStateDocument
            {
                Global = new GlobalLightingState
                {
                    MasterBrightness = 35,
                    PrimaryDeviceKey = "hid:FAKE:1",
                    SyncCanvasAspect = 2.0,
                    WakeFadeSeconds = 7,
                    IdleAction = "eco",
                    IdleEcoMaxFps = 12,
                    IdleEcoBrightnessCap = 0.4,
                    IdleEcoSpeedScale = 0.6,
                    ScreenBackendPref = "GDI",
                    LogLevel = "warn",
                },
            };
            doc.Devices["hid:FAKE:1"] = new DeviceLightingState
            {
                Alias = "  My Keyboard  ",
                Enabled = false,
                LayoutId = "generic-ansi-104",
                SyncMode = "canvas",
                ZIndex = 3,
            };
            HotkeyConfigJson.WriteStateFile(path, doc, HotkeyConfig.CreateDefault());
            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Equal(35, loaded.Global.MasterBrightness);
            Assert.Equal("hid:FAKE:1", loaded.Global.PrimaryDeviceKey);
            Assert.Equal(2.0, loaded.Global.SyncCanvasAspect, 6);
            Assert.Equal(7, loaded.Global.WakeFadeSeconds);
            Assert.Equal("eco", loaded.Global.IdleAction);
            Assert.Equal(12, loaded.Global.IdleEcoMaxFps);
            Assert.Equal(0.4, loaded.Global.IdleEcoBrightnessCap, 6);
            Assert.Equal(0.6, loaded.Global.IdleEcoSpeedScale, 6);
            Assert.Equal("GDI", loaded.Global.ScreenBackendPref);
            Assert.Equal("warn", loaded.Global.LogLevel);
            var device = loaded.Devices["hid:FAKE:1"];
            Assert.Equal("My Keyboard", device.Alias);
            Assert.False(device.Enabled);
            Assert.Equal("canvas", device.SyncMode);
            Assert.Equal(3, device.ZIndex);

            string legacy = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacy, "{\"version\":2,\"global\":{\"targetFps\":30},\"devices\":{\"k\":{\"layoutId\":\"generic-ansi-104\"}}}");
            var old = HotkeyConfigJson.ReadStateDocument(legacy);
            Assert.Equal(100, old.Global.MasterBrightness);
            Assert.Equal(2, old.Global.IdleFadeSeconds);
            Assert.Equal("off", old.Global.IdleAction);
            Assert.Equal(10, old.Global.IdleEcoMaxFps);
            Assert.Equal(0.35, old.Global.IdleEcoBrightnessCap, 6);
            Assert.Equal(0.5, old.Global.IdleEcoSpeedScale, 6);
            Assert.Equal("Auto", old.Global.ScreenBackendPref);
            Assert.Equal("info", old.Global.LogLevel);
            Assert.Equal(2, old.Global.WakeFadeSeconds);
            Assert.Equal(16.0 / 9.0, old.Global.SyncCanvasAspect, 6);
            Assert.Null(old.Global.PrimaryDeviceKey);
            var oldDevice = old.Devices["k"];
            Assert.Null(oldDevice.Alias);
            Assert.True(oldDevice.Enabled);
            Assert.Equal(0, oldDevice.ZIndex);
            Assert.Equal("independent", oldDevice.SyncMode);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Runtime_LinkedSharesPrimaryLayersWithoutMaskKeyColorsAndFallsBack()
    {
        var layoutA = TestLayouts.WithLeds(2);
        var layoutB = TestLayouts.WithLeds(4);
        var a = new FakeLightingDevice(key: "hid:FAKE:1001:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:1002:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState { TargetFps = 60, PrimaryDeviceKey = a.Key.Value, WakeFadeSeconds = 0 },
        };
        doc.Devices[a.Key.Value] = DeviceState(layoutA, StaticLayer("#ff0000", mask: [0], keyColors: new Dictionary<int, string> { [0] = "#00ff00" }));
        doc.Devices[b.Key.Value] = DeviceState(layoutB, StaticLayer("#0000ff"));
        doc.Devices[b.Key.Value].SyncMode = "linked";

        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = a, Layout = layoutA },
                new RuntimeDeviceOptions { Device = b, Layout = layoutB },
            ],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => b.LastSubmittedFrame is { Length: 4 } f && f.All(p => p.R > 0.2f && p.G < 0.05f)));
        Assert.False(b.HandBackCalls > 0);

        Assert.True(runtime.ApplyDeviceState(a.Key.Value, DeviceState(layoutA, StaticLayer("#00ff00"))));
        Assert.True(await WaitUntil(() => b.LastSubmittedFrame is { Length: 4 } f && f.All(p => p.G > 0.2f && p.R < 0.05f)));

        var global = runtime.GetGlobalStateSnapshot();
        global.PrimaryDeviceKey = b.Key.Value;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => b.LastSubmittedFrame is { Length: 4 } f && f.All(p => p.B > 0.2f && p.R < 0.05f)));

        global.PrimaryDeviceKey = a.Key.Value;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => b.LastSubmittedFrame is { Length: 4 } f && f.All(p => p.G > 0.2f && p.R < 0.05f)));

        Assert.True(runtime.DetachDevice(a.Key.Value));
        Assert.True(await WaitUntil(() => b.LastSubmittedFrame is { Length: 4 } f && f.All(p => p.B > 0.2f && p.R < 0.05f)));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_MasterBrightnessHotkeyAndDisabledDeviceOutput()
    {
        var layout = TestLayouts.WithLeds(2);
        var dev = new FakeLightingDevice(key: "hid:FAKE:2001:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState { TargetFps = 60, MasterBrightness = 50, WakeFadeSeconds = 0 },
        };
        doc.Devices[dev.Key.Value] = DeviceState(layout, StaticLayer("#ff0000"));

        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            Hotkeys = new HotkeyConfig
            {
                Enabled = true,
                BrightnessStepPercent = 25,
                Bindings = [new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown }],
            },
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 2 } f && f[0].R is > 0.35f and < 0.65f));
        Assert.Equal(0.5, runtime.GetStateSnapshot().Brightness, 6);

        runtime.HandleAcpiKeyCode(177);
        Assert.Equal(25, runtime.GetGlobalStateSnapshot().MasterBrightness);
        Assert.Equal(1.0, runtime.GetDeviceState(dev.Key.Value)!.Brightness, 6);
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 2 } f && f[0].R is > 0.1f and < 0.35f));

        var disabled = runtime.GetDeviceState(dev.Key.Value)!;
        disabled.Enabled = false;
        Assert.True(runtime.ApplyDeviceState(dev.Key.Value, disabled));
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 2 } f && f.All(p => p == default)));
        Assert.True(dev.SoftwareStreaming);
        Assert.Equal(0, dev.HandBackCalls);
        Assert.Equal(0, dev.StopCalls);
        var stored = runtime.GetDeviceState(dev.Key.Value)!;
        Assert.False(stored.Enabled);
        Assert.Equal(1.0, stored.Brightness, 6);
        Assert.Equal(0.25, runtime.GetStateSnapshot().Brightness, 6);
        Assert.NotEmpty(stored.Layers);

        stored.Enabled = true;
        Assert.True(runtime.ApplyDeviceState(dev.Key.Value, stored));
        Assert.True(await WaitUntil(() => dev.LastSubmittedFrame is { Length: 2 } f && f[0].R > 0.1f));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_BackfillsPrimaryDeviceKeyToFirstKeyboardAndPersistsSnapshot()
    {
        var layoutA = TestLayouts.WithLeds(1);
        var layoutB = TestLayouts.WithLeds(4);
        var logo = new FakeLightingDevice(key: "ec:FAKE:logo")
        {
            Capabilities = new DeviceCapabilities(HwCapability.None, 1, DeviceFormFactor.Logo, DefaultName: "Logo", SupportedEffects: ["static"]),
        };
        var keyboard = new FakeLightingDevice(key: "hid:FAKE:3001:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsMask: true),
        };
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0 } };
        doc.Devices[logo.Key.Value] = DeviceState(layoutA, StaticLayer("#ffffff"));
        doc.Devices[keyboard.Key.Value] = DeviceState(layoutB, StaticLayer("#ffffff"));

        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = logo, Layout = layoutA },
                new RuntimeDeviceOptions { Device = keyboard, Layout = layoutB },
            ],
        });
        Assert.Equal(keyboard.Key.Value, runtime.GetGlobalStateSnapshot().PrimaryDeviceKey);
        await runtime.StopAsync();
    }
}
