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
            Assert.Equal(12, old.Global.IdleEcoMaxFps);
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
