using System.Text.Json;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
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
        Effect = StaticSolidEffect.EffectId,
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
        Assert.DoesNotContain("sys-telemetry", all);
        Assert.Contains("static-solid", all);
        Assert.Contains("static-gradient", all);
        Assert.Contains("static-zone", all);
        Assert.Contains("reactive-key", all);
        Assert.Contains("reactive-zone", all);
        Assert.Contains("beam", all);
        Assert.Contains("flow", all);
        Assert.Contains("rainbow", all);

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
            HwCapability.None, 1, DeviceFormFactor.Logo, DefaultName: "笔记本 Logo",
            SupportedEffects: ["static", "breathing", "color-cycle"]);
        Assert.Equal(["static", "breathing", "color-cycle"], EffectSupport.Resolve(effects, logo, false, false, false));

        var lampArray = new DeviceCapabilities(HwCapability.None, 10, DeviceFormFactor.LampArray, SupportsLayers: true);
        Assert.Equal(all, EffectSupport.Resolve(effects, lampArray, true, true, true));

        var unadapted = new DeviceCapabilities(HwCapability.None, 0, DeviceFormFactor.Other);
        Assert.Empty(EffectSupport.Resolve(effects, unadapted, true, true, true));

        var oneZone = new DeviceCapabilities(HwCapability.OneZone, 1, DeviceFormFactor.Keyboard);
        string[] one = EffectSupport.Resolve(effects, oneZone, true, true, true);
        Assert.Equal(EffectSupport.NonPerKeyAllowedEffects, one);

        var fourZone = new DeviceCapabilities(HwCapability.FourZone, 4, DeviceFormFactor.Keyboard);
        string[] four = EffectSupport.Resolve(effects, fourZone, true, true, true);
        Assert.Equal(EffectSupport.NonPerKeyAllowedEffects, four);
        Assert.Contains("wave", four);
        Assert.Contains("rainbow", four);
        Assert.DoesNotContain("color-cycle", four);
        Assert.DoesNotContain("static", four);

        var oneByCount = new DeviceCapabilities(HwCapability.None, 1, DeviceFormFactor.LightBar);
        Assert.Equal(EffectSupport.NonPerKeyAllowedEffects, EffectSupport.Resolve(effects, oneByCount, true, true, true));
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
                    Lifecycle = AppLifecycle.Idle,
                    MasterBrightness = 35,
                    PrimaryDeviceKey = "hid:FAKE:1",
                    WakeFadeSeconds = 7,
                    IdleAction = "eco",
                    IdleEcoMaxFps = 22,
                    IdleEcoBrightnessCap = 0.55,
                    IdleEcoSpeedScale = 0.8,
                    GlobalSpeedScale = 0.6,
                    DcMaxFps = 20,
                    DcBrightnessCap = 0.4,
                    DcSpeedScale = 0.6,
                    SyncCanvasAspect = 2.0,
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
                ControlSource = DeviceControlSource.Firmware,
                TargetFps = 30,
                IdleOverride = new DeviceIdleOverride
                {
                    TimeoutSeconds = 60,
                    Behavior = DeviceIdleBehavior.Eco,
                    IdleFadeSeconds = 1,
                    WakeFadeSeconds = 3,
                    IdleEcoMaxFps = 12,
                    IdleEcoBrightnessCap = 0.4,
                    IdleEcoSpeedScale = 0.6,
                },
            };
            HotkeyConfigJson.WriteStateFile(path, doc, HotkeyConfig.CreateDefault());
            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Equal(AppLifecycle.Idle, loaded.Global.Lifecycle);
            Assert.Equal(35, loaded.Global.MasterBrightness);
            Assert.Equal("hid:FAKE:1", loaded.Global.PrimaryDeviceKey);
            Assert.Equal(7, loaded.Global.WakeFadeSeconds);
            Assert.Equal("eco", loaded.Global.IdleAction);
            Assert.Equal(22, loaded.Global.IdleEcoMaxFps);
            Assert.Equal(0.55, loaded.Global.IdleEcoBrightnessCap, 6);
            Assert.Equal(0.8, loaded.Global.IdleEcoSpeedScale, 6);
            Assert.Equal(0.6, loaded.Global.GlobalSpeedScale, 6);
            Assert.Equal(20, loaded.Global.DcMaxFps);
            Assert.Equal(0.4, loaded.Global.DcBrightnessCap, 6);
            Assert.Equal(0.6, loaded.Global.DcSpeedScale, 6);
            Assert.Equal(2.0, loaded.Global.SyncCanvasAspect, 6);
            Assert.Equal("GDI", loaded.Global.ScreenBackendPref);
            Assert.Equal("warn", loaded.Global.LogLevel);
            var device = loaded.Devices["hid:FAKE:1"];
            Assert.Equal("My Keyboard", device.Alias);
            Assert.False(device.Enabled);
            Assert.Equal("canvas", device.SyncMode);
            Assert.Equal(3, device.ZIndex);
            Assert.Equal(DeviceControlSource.Firmware, device.ControlSource);
            Assert.Equal(30, device.TargetFps);
            Assert.Equal(DeviceIdleBehavior.Eco, device.IdleOverride!.Behavior);
            Assert.Equal(12, device.IdleOverride.IdleEcoMaxFps);
            Assert.Equal(0.4, device.IdleOverride.IdleEcoBrightnessCap!.Value, 6);
            Assert.Equal(0.6, device.IdleOverride.IdleEcoSpeedScale!.Value, 6);

            string legacy = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacy, "{\"version\":2,\"global\":{\"targetFps\":30,\"syncCanvasAspect\":2.0},\"devices\":{\"k\":{\"layoutId\":\"generic-ansi-104\"}}}");
            var old = HotkeyConfigJson.ReadStateDocument(legacy);
            Assert.Equal(AppLifecycle.Active, old.Global.Lifecycle);
            Assert.Equal(100, old.Global.MasterBrightness);
            Assert.Equal(2, old.Global.IdleFadeSeconds);
            Assert.Equal("off", old.Global.IdleAction);
            Assert.Equal("Auto", old.Global.ScreenBackendPref);
            Assert.Equal("info", old.Global.LogLevel);
            Assert.Equal(2, old.Global.WakeFadeSeconds);
            Assert.Equal(12, old.Global.IdleEcoMaxFps);
            Assert.Equal(0.35, old.Global.IdleEcoBrightnessCap, 6);
            Assert.Equal(0.5, old.Global.IdleEcoSpeedScale, 6);
            Assert.Equal(1.0, old.Global.GlobalSpeedScale, 6);
            Assert.Equal(12, old.Global.DcMaxFps);
            Assert.Equal(0.5, old.Global.DcBrightnessCap, 6);
            Assert.Equal(0.7, old.Global.DcSpeedScale, 6);
            Assert.Equal(2.0, old.Global.SyncCanvasAspect, 6);
            Assert.Null(old.Global.PrimaryDeviceKey);
            var oldDevice = old.Devices["k"];
            Assert.Null(oldDevice.Alias);
            Assert.True(oldDevice.Enabled);
            Assert.Equal(0, oldDevice.ZIndex);
            Assert.Equal("independent", oldDevice.SyncMode);
            Assert.Equal(DeviceControlSource.Software, oldDevice.ControlSource);
            Assert.Equal(30, oldDevice.TargetFps);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void StateDocument_LegacyRunModeMigratesToLifecycleAndDeviceControlSource()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-v22-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string firmwarePath = Path.Combine(dir, "firmware.json");
            File.WriteAllText(firmwarePath,
                "{\"version\":2,\"global\":{\"runMode\":\"FirmwareNative\",\"targetFps\":24},\"devices\":{\"k\":{\"layoutId\":\"generic-ansi-104\"}}}");
            var firmware = HotkeyConfigJson.ReadStateDocument(firmwarePath, deviceKinds: new Dictionary<string, LegacyDeviceKind> { ["k"] = LegacyDeviceKind.Firmware });
            Assert.Equal(AppLifecycle.Active, firmware.Global.Lifecycle);
            Assert.Equal(DeviceControlSource.Firmware, firmware.Devices["k"].ControlSource);
            Assert.Equal(24, firmware.Devices["k"].TargetFps);

            string idlePath = Path.Combine(dir, "idle.json");
            File.WriteAllText(idlePath,
                "{\"version\":2,\"global\":{\"runMode\":\"Idle\"},\"devices\":{\"k\":{\"layoutId\":\"generic-ansi-104\"}}}");
            var idle = HotkeyConfigJson.ReadStateDocument(idlePath);
            Assert.Equal(AppLifecycle.Idle, idle.Global.Lifecycle);
            Assert.Equal(DeviceControlSource.Software, idle.Devices["k"].ControlSource);
            Assert.Equal(15, idle.Devices["k"].TargetFps);

            string rewritten = HotkeyConfigJson.SerializeStateDocument(firmware, HotkeyConfig.CreateDefault());
            using var parsed = JsonDocument.Parse(rewritten);
            var global = parsed.RootElement.GetProperty("global");
            Assert.Equal("Active", global.GetProperty("lifecycle").GetString());
            Assert.False(global.TryGetProperty("runMode", out _));
            var device = parsed.RootElement.GetProperty("devices").GetProperty("k");
            Assert.Equal("Firmware", device.GetProperty("controlSource").GetString());
            Assert.Equal(24, device.GetProperty("targetFps").GetInt32());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void StateDocument_LegacyFirmwareNative_MigratesMixedDevicesByKind()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-v22-mixed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "mixed.json");
            File.WriteAllText(path,
                "{\"version\":2,\"global\":{\"runMode\":\"FirmwareNative\"},\"devices\":{\"fw\":{\"layoutId\":\"a\"},\"aux\":{\"layoutId\":\"b\"},\"sw\":{\"layoutId\":\"c\"}}}");
            var kinds = new Dictionary<string, LegacyDeviceKind>
            {
                ["fw"] = LegacyDeviceKind.Firmware,
                ["aux"] = LegacyDeviceKind.Native,
                ["sw"] = LegacyDeviceKind.Software,
            };
            var doc = HotkeyConfigJson.ReadStateDocument(path, deviceKinds: kinds);
            Assert.Equal(AppLifecycle.Active, doc.Global.Lifecycle);
            Assert.Equal(DeviceControlSource.Firmware, doc.Devices["fw"].ControlSource);
            Assert.Equal(DeviceControlSource.Native, doc.Devices["aux"].ControlSource);
            Assert.Equal(DeviceControlSource.Software, doc.Devices["sw"].ControlSource);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void StateDocument_LegacyIdleBehaviorMigratesToNeverOrBlackout()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-v22-idle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "idle-legacy.json");
            File.WriteAllText(path,
                "{\"version\":2,\"global\":{\"lifecycle\":\"Active\",\"idleBehavior\":\"HandBack\"},"
                + "\"devices\":{"
                + "\"a\":{\"layoutId\":\"generic-ansi-104\",\"idleOverride\":{\"timeoutSeconds\":30,\"behavior\":\"None\"}},"
                + "\"b\":{\"layoutId\":\"generic-ansi-104\",\"idleOverride\":{\"timeoutSeconds\":45,\"behavior\":\"HandBack\",\"idleFadeSeconds\":1,\"wakeFadeSeconds\":3}},"
                + "\"c\":{\"layoutId\":\"generic-ansi-104\",\"idleOverride\":{\"timeoutSeconds\":20,\"behavior\":\"Eco\"}}}}");
            var doc = HotkeyConfigJson.ReadStateDocument(path);
            var a = doc.Devices["a"].IdleOverride!;
            Assert.Equal(0, a.TimeoutSeconds);
            Assert.Equal(DeviceIdleBehavior.Blackout, a.Behavior);
            var b = doc.Devices["b"].IdleOverride!;
            Assert.Equal(45, b.TimeoutSeconds);
            Assert.Equal(DeviceIdleBehavior.Blackout, b.Behavior);
            Assert.Equal(1, b.IdleFadeSeconds);
            Assert.Equal(3, b.WakeFadeSeconds);
            var c = doc.Devices["c"].IdleOverride!;
            Assert.Equal(20, c.TimeoutSeconds);
            Assert.Equal(DeviceIdleBehavior.Eco, c.Behavior);

            string json = HotkeyConfigJson.SerializeStateDocument(doc, HotkeyConfig.CreateDefault());
            using var parsed = JsonDocument.Parse(json);
            Assert.False(parsed.RootElement.GetProperty("global").TryGetProperty("idleBehavior", out _));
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
            Global = new GlobalLightingState { PrimaryDeviceKey = a.Key.Value, WakeFadeSeconds = 0 },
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
            Global = new GlobalLightingState { MasterBrightness = 50, WakeFadeSeconds = 0 },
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

    [Fact]
    public void EffectSupport_NonPerKeyHidesCoordinateStylesAndParams()
    {
        var byId = EffectCatalog.CreateAll().ToDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var cap in new[] { HwCapability.OneZone, HwCapability.FourZone })
        {
            Assert.Equal(["cloud", "drift"], EffectSupport.FilterStyles("flow", byId["flow"].Schema.Single(d => d.Key == "style").Options!, cap));
            Assert.Equal(["linear", "mirror"], EffectSupport.FilterStyles("wave", byId["wave"].Schema.Single(d => d.Key == "style").Options!, cap));
            Assert.Equal(["linear"], EffectSupport.FilterStyles("rainbow", byId["rainbow"].Schema.Single(d => d.Key == "style").Options!, cap));

            string[] hidden = ["radius", "arms", "twist", "centerX", "centerY", "interference", "width", "trail", "angle"];
            foreach (string id in new[] { "flow", "wave", "rainbow", "vortex", "beam" })
            {
                var schema = EffectSupport.FilterSchema(byId[id], cap);
                Assert.All(hidden, k => Assert.DoesNotContain(schema, d => d.Key == k));
                var styleDef = schema.FirstOrDefault(d => d.Key == "style");
                if (styleDef is { Options: not null })
                {
                    Assert.NotEmpty(styleDef.Options);
                    Assert.Contains(styleDef.Default, styleDef.Options);
                    Assert.DoesNotContain("wisp", styleDef.Options);
                    Assert.DoesNotContain("matrix", styleDef.Options);
                    Assert.DoesNotContain("bars", styleDef.Options);
                    Assert.DoesNotContain("cliff", styleDef.Options);
                    Assert.DoesNotContain("pinwheel", styleDef.Options);
                    Assert.DoesNotContain("radar", styleDef.Options);
                    Assert.DoesNotContain("rotate", styleDef.Options);
                    Assert.DoesNotContain("expand", styleDef.Options);
                }
            }
        }

        // per-key 设备不过滤
        var perKeySchema = EffectSupport.FilterSchema(byId["vortex"], HwCapability.PerKey);
        Assert.Contains(perKeySchema, d => d.Key == "arms");
        Assert.Equal(["spiral", "rings"], EffectSupport.FilterStyles("vortex", ["spiral", "rings"], HwCapability.PerKey));
    }

    [Fact]
    public void Catalog_ContractInvariants_SpeedPaletteEnumAndRetiredIds()
    {
        var all = EffectCatalog.CreateAll();
        string[] retired = ["strobe", "sys-telemetry", "static", "reactive", "aurora", "color-cycle", "meteor"];
        foreach (string id in retired) Assert.False(EffectCatalog.Contains(id), $"retired id still registered: {id}");
        string[] expectedNew = ["static-solid", "static-gradient", "static-zone", "custom-paint", "reactive-key", "reactive-zone", "beam", "flow", "rainbow"];
        foreach (string id in expectedNew) Assert.True(EffectCatalog.Contains(id), $"missing new id: {id}");

        foreach (var fx in all)
        {
            var keys = fx.Schema.Select(d => d.Key).ToList();
            Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
            foreach (var d in fx.Schema)
            {
                if (d.Kind == ParamKind.Enum)
                {
                    Assert.NotNull(d.Options);
                    Assert.NotEmpty(d.Options!);
                    Assert.Contains(d.Default, d.Options!);
                }
                if (d.Key == "speed")
                {
                    Assert.Equal(0.1, d.Min, 6);
                    Assert.Equal(2.0, d.Max, 6);
                    Assert.Equal(0.1, d.Step, 6);
                    Assert.Equal("1.0", d.Default);
                }
                if (d.Key == "decaySpeed")
                {
                    Assert.Equal(0.1, d.Min, 6);
                    Assert.Equal(5.0, d.Max, 6);
                    Assert.Equal(0.1, d.Step, 6);
                    Assert.Equal("1.0", d.Default);
                }
                if (d.Key == "paletteLoop") Assert.Fail($"{fx.Id} still exposes retired paletteLoop");
                if (d.Kind == ParamKind.Palette)
                {
                    Assert.True(d.Max <= 7, $"{fx.Id} palette max {d.Max} > 7");
                    Assert.True(d.Min >= 3, $"{fx.Id} palette min {d.Min} < 3");
                }
                if (d.Key == "color" && fx.Schema.Any(x => x.Key == "colorMode"))
                    Assert.Equal("colorMode", d.VisibleWhen?.Key);
                if (d.Key == "color2")
                    Assert.True(d.VisibleWhen?.Key == "colorMode" && d.VisibleWhen.Values.SequenceEqual(["dual"]), $"{fx.Id} color2 visibleWhen");
            }
            var mode = fx.Schema.FirstOrDefault(d => d.Key == "colorMode");
            if (mode?.Options != null && mode.Options.Contains("multi"))
            {
                Assert.Contains(fx.Schema, d => d.Key == "palette");
                Assert.DoesNotContain(fx.Schema, d => d.Key == "paletteLoop");
            }
        }
    }

    [Fact]
    public void LayerState_DefaultEffectIsRegisteredInCatalog()
    {
        Assert.Equal("static-solid", new LayerState().Effect);
        Assert.True(EffectCatalog.Contains(new LayerState().Effect));
    }
}
