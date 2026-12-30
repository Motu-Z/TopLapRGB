using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class NativeEffectRuntimeTests
{
    [Fact]
    public async Task Runtime_SyncsNativeDeviceFromStateAndDeduplicates()
    {
        var device = new FakeNativeDevice();
        var layout = LogoLayout();
        var doc = Document(device.Key.Value, 0.8, [Layer("breathing", "#FF0000", 0.75)]);
        doc.Global.MasterBrightness = 50;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
        });

        runtime.Start();

        var first = Assert.Single(device.Applied);
        Assert.Equal(new NativeEffectRequest("breathing", "#FF0000", 0.75f, 0.4f, true), first);
        Assert.Equal(1, device.BeginCalls);
        Assert.True(device.SoftwareStreaming);
        Assert.Equal(0, device.SubmitCalls); // 原厂其他灯光设备不参与逐帧提交

        Assert.True(runtime.ApplyDeviceState(device.Key.Value, State(0.8, [Layer("breathing", "#FF0000", 0.75)])));
        Assert.Single(device.Applied); // 参数相同不重复下发

        Assert.True(runtime.ApplyDeviceState(device.Key.Value, State(1.0, [Layer("static", "#00FF00", 0.2)])));
        Assert.Equal(2, device.Applied.Count);
        Assert.Equal(new NativeEffectRequest("static", "#00FF00", 0.2f, 0.5f, true), device.Applied[^1]);

        Assert.True(runtime.ApplyDeviceState(device.Key.Value, State(1.0, [Layer("static", "#00FF00", 0.2)], enabled: false)));
        Assert.Equal(3, device.Applied.Count);
        Assert.Equal(NativeEffectRequest.Off, device.Applied[^1]);

        Assert.True(runtime.ApplyDeviceState(device.Key.Value, State(1.0, [Layer("static", "#00FF00", 0.2)])));
        Assert.Equal(4, device.Applied.Count);

        var global = runtime.GetGlobalStateSnapshot();
        global.MasterBrightness = 0;
        runtime.ApplyGlobalState(global);
        Assert.Equal(5, device.Applied.Count);
        Assert.Equal(NativeEffectRequest.Off, device.Applied[^1]);

        global.MasterBrightness = 50;
        runtime.ApplyGlobalState(global);
        Assert.Equal(6, device.Applied.Count);
        Assert.Equal(new NativeEffectRequest("static", "#00FF00", 0.2f, 0.5f, true), device.Applied[^1]);
        Assert.False(device.Faulted);

        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_UsesFirstVisibleLayerOnly()
    {
        var device = new FakeNativeDevice();
        var layers = new[]
        {
            Layer("static", "#FF0000", 0.1, visible: false),
            Layer("breathing", "#0000FF", 0.6, visible: true),
            Layer("static", "#00FF00", 0.3, visible: true),
        };
        var doc = Document(device.Key.Value, 1.0, layers);
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = LogoLayout() }],
        });

        runtime.Start();
        Assert.Equal(new NativeEffectRequest("breathing", "#0000FF", 0.6f, 1f, true), Assert.Single(device.Applied));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_HandlesIdleBlackoutAndFirmwareNativeModes()
    {
        var device = new FakeNativeDevice();
        var doc = Document(device.Key.Value, 1.0, [Layer("static", "#FFFFFF", 0.5)]);
        doc.Global.MasterBrightness = 100;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = LogoLayout() }],
        });
        runtime.Start();
        Assert.Single(device.Applied);
        Assert.True(device.SoftwareStreaming);

        var global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Idle;
        runtime.ApplyGlobalState(global);
        Assert.Equal(2, device.Applied.Count);
        Assert.Equal(NativeEffectRequest.Off, device.Applied[^1]);
        Assert.Equal(0, device.HandBackCalls);

        global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Active;
        runtime.ApplyGlobalState(global);
        Assert.Equal(3, device.Applied.Count);
        Assert.Equal(new NativeEffectRequest("static", "#FFFFFF", 0.5f, 1f, true), device.Applied[^1]);
        Assert.Equal(1, device.BeginCalls);
        Assert.Equal(0, device.HandBackCalls);

        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FirmwareKeyboard_KeepsNativeAuxControlled()
    {
        var firmware = new FakeFirmwareController
        {
            State = new FirmwareState(true, true, true, "fw-3",
            [
                new FirmwarePreset("fw-3", "常亮", false, FirmwareColorBehavior.Palette7, true, true, FirmwareDirectionKind.Wave4, "Wave"),
            ]),
        };
        var keyboard = new FakeLightingDevice(firmware, key: "hid:FAKE:7001:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard,
                SupportsFirmwareRead: true, SupportsFirmwarePersist: true, SupportsIdleControl: true),
        };
        var logo = new FakeNativeDevice();
        var keyboardLayout = TestLayouts.WithLeds(4);
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState { WakeFadeSeconds = 0, PrimaryDeviceKey = keyboard.Key.Value },
        };
        doc.Devices[keyboard.Key.Value] = State(1.0, [Layer("static", "#FF0000", 0.5)]);
        var linked = State(1.0, [Layer("static", "#FFFFFF", 0.5)]);
        linked.SyncMode = "linked";
        doc.Devices[logo.Key.Value] = linked;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = keyboard, Layout = keyboardLayout },
                new RuntimeDeviceOptions { Device = logo, Layout = LogoLayout() },
            ],
        });

        runtime.Start();
        await WaitUntilAsync(() => keyboard.SoftwareStreaming);
        Assert.Equal(new NativeEffectRequest("static", "#FF0000", 0.5f, 1f, true), Assert.Single(logo.Applied));
        Assert.Equal(DeviceControlSource.Native, runtime.GetDeviceState(logo.Key.Value)!.ControlSource);

        var next = runtime.GetDeviceState(keyboard.Key.Value)!;
        next.ControlSource = DeviceControlSource.Firmware;
        Assert.True(runtime.ApplyDeviceState(keyboard.Key.Value, next));
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Equal(DeviceControlSource.Firmware, runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        Assert.Equal(DeviceControlSource.Native, runtime.GetDeviceState(logo.Key.Value)!.ControlSource);
        Assert.True(logo.SoftwareStreaming);
        Assert.Single(logo.Applied);

        var global = runtime.GetGlobalStateSnapshot();
        global.MasterBrightness = 40;
        runtime.ApplyGlobalState(global);
        Assert.Equal(new NativeEffectRequest("static", "#FF0000", 0.5f, 0.4f, true), logo.Applied[^1]);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ApplyFailureFaultsDeviceAndLogs()
    {
        var logs = new List<string>();
        var device = new FakeNativeDevice { FailApply = true };
        var doc = Document(device.Key.Value, 1.0, [Layer("static", "#FFFFFF", 0.5)]);
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = LogoLayout() }],
            Log = logs.Add,
        });

        runtime.Start();
        Assert.True(device.Faulted);
        Assert.Contains(logs, line => line.Contains("其他灯光设备灯效写入失败"));
        var view = Assert.Single(runtime.GetDeviceViews());
        Assert.True(view.Faulted);

        Assert.True(runtime.ApplyDeviceState(device.Key.Value, State(1.0, [Layer("static", "#00FF00", 0.5)])));
        Assert.Single(device.Applied); // 故障后不再写入
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_LinkedNativeDeviceInheritsPrimaryLayers()
    {
        var keyboard = new FakeLightingDevice(key: "hid:FAKE:4001:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard),
        };
        var logo = new FakeNativeDevice();
        var logoLayout = LogoLayout();
        var keyboardLayout = TestLayouts.WithLeds(4);
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0, PrimaryDeviceKey = keyboard.Key.Value } };
        doc.Devices[keyboard.Key.Value] = State(1.0, [Layer("static", "#112233", 0.5)]);
        var linked = State(1.0, [Layer("static", "#FFFFFF", 0.5)]);
        linked.SyncMode = "linked";
        doc.Devices[logo.Key.Value] = linked;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = keyboard, Layout = keyboardLayout },
                new RuntimeDeviceOptions { Device = logo, Layout = logoLayout },
            ],
        });

        runtime.Start();
        Assert.Equal(new NativeEffectRequest("static", "#112233", 0.5f, 1f, true), Assert.Single(logo.Applied));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_LinkedUnsupportedEffectMapsToSmoothNativeEffect()
    {
        var keyboard = new FakeLightingDevice(key: "hid:FAKE:4002:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard),
        };
        var logo = new FakeNativeDevice();
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0, PrimaryDeviceKey = keyboard.Key.Value } };
        doc.Devices[keyboard.Key.Value] = State(1.0, [Layer("wave", "#112233", 0.5)]);
        var linked = State(1.0, [Layer("static", "#FFFFFF", 0.5)]);
        linked.SyncMode = "linked";
        doc.Devices[logo.Key.Value] = linked;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = keyboard, Layout = TestLayouts.WithLeds(4) },
                new RuntimeDeviceOptions { Device = logo, Layout = LogoLayout() },
            ],
        });

        runtime.Start();
        // 动态复杂效果超出附属灯能力：下发一次呼吸并取主键盘主色，平滑动画交给硬件自己跑。
        Assert.Equal(new NativeEffectRequest("breathing", "#112233", 0.5f, 1f, true), Assert.Single(logo.Applied));

        // 主键盘切换到静态源：只在效果变化时重发一次静态，不再周期写入。
        var gradient = new LayerState
        {
            Id = "l1",
            Effect = "static-gradient",
            Visible = true,
            Params = new Dictionary<string, string>
            {
                ["palette"] = "#112233,#112233,#112233",
                ["speed"] = "0.5",
            },
        };
        Assert.True(runtime.ApplyDeviceState(keyboard.Key.Value, State(1.0, [gradient])));
        Assert.Equal(2, logo.AppliedCount);
        Assert.Equal(new NativeEffectRequest("static", "#112233", 0.5f, 1f, true), logo.LastApplied);
        Assert.NotEqual("color-cycle", logo.LastApplied.Effect);

        await Task.Delay(900);
        Assert.Equal(2, logo.AppliedCount);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_LinkedMultiColorFollowUsesNativeColorCycleWhenSupported()
    {
        var keyboard = new FakeLightingDevice(key: "hid:FAKE:4003:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard),
        };
        var logo = new FakeNativeDevice();
        var primaryLayer = new LayerState
        {
            Id = "l1",
            Effect = "breathing",
            Visible = true,
            Params = new Dictionary<string, string>
            {
                ["color"] = "#FFFFFF",
                ["colorMode"] = "multi",
                ["palette"] = "#3344CC,#22AA33,#AA1122",
                ["speed"] = "0.5",
            },
        };
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0, PrimaryDeviceKey = keyboard.Key.Value } };
        doc.Devices[keyboard.Key.Value] = State(1.0, [primaryLayer]);
        var linked = State(1.0, [Layer("static", "#FFFFFF", 0.5)]);
        linked.SyncMode = "linked";
        doc.Devices[logo.Key.Value] = linked;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = keyboard, Layout = TestLayouts.WithLeds(4) },
                new RuntimeDeviceOptions { Device = logo, Layout = LogoLayout() },
            ],
        });

        runtime.Start();
        // 呼吸 + 多色：先看颜色，即使 breathing 双方都支持也下发原生 color-cycle，颜色取饱和度最高的一色（不做平均）。
        Assert.Equal(new NativeEffectRequest("color-cycle", "#AA1122", 0.5f, 1f, true), Assert.Single(logo.Applied));
        var view = runtime.GetDeviceViews().Single(v => v.DeviceKey == logo.Key.Value);
        Assert.Equal(logo.LastApplied.Color, view.NativeColor);
        Assert.Equal("color-cycle", view.NativeEffect);

        // 不按帧或周期重复写 EC/HID。
        await Task.Delay(900);
        Assert.Equal(1, logo.AppliedCount);

        // 配色变化：重发一次对应颜色。
        var nextLayer = new LayerState
        {
            Id = "l1",
            Effect = "breathing",
            Visible = true,
            Params = new Dictionary<string, string>
            {
                ["color"] = "#FFFFFF",
                ["colorMode"] = "multi",
                ["palette"] = "#FF0000,#00FF00",
                ["speed"] = "0.5",
            },
        };
        Assert.True(runtime.ApplyDeviceState(keyboard.Key.Value, State(1.0, [nextLayer])));
        Assert.Equal(2, logo.AppliedCount);
        Assert.Equal(new NativeEffectRequest("color-cycle", "#FF0000", 0.5f, 1f, true), logo.LastApplied);
        await Task.Delay(900);
        Assert.Equal(2, logo.AppliedCount);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_LinkedMultiColorFollowFallsBackToMostSaturatedColor()
    {
        var keyboard = new FakeLightingDevice(key: "hid:FAKE:4004:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard),
        };
        var logo = new FakeNativeDevice(["static", "breathing"]);
        var primaryLayer = new LayerState
        {
            Id = "l1",
            Effect = "breathing",
            Visible = true,
            Params = new Dictionary<string, string>
            {
                ["color"] = "#FFFFFF",
                ["colorMode"] = "multi",
                ["palette"] = "#3344CC,#22AA33,#AA1122",
                ["speed"] = "0.5",
            },
        };
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0, PrimaryDeviceKey = keyboard.Key.Value } };
        doc.Devices[keyboard.Key.Value] = State(1.0, [primaryLayer]);
        var linked = State(1.0, [Layer("static", "#FFFFFF", 0.5)]);
        linked.SyncMode = "linked";
        doc.Devices[logo.Key.Value] = linked;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = keyboard, Layout = TestLayouts.WithLeds(4) },
                new RuntimeDeviceOptions { Device = logo, Layout = LogoLayout() },
            ],
        });

        runtime.Start();
        // 附属灯不支持混色：呼吸 + 多色仍退回呼吸，颜色取饱和度最高的一色（非平均色、非首色）。
        Assert.Equal(new NativeEffectRequest("breathing", "#AA1122", 0.5f, 1f, true), Assert.Single(logo.Applied));

        // 静态多色渐变：退回静态，同样取饱和度最高的一色。
        var gradient = new LayerState
        {
            Id = "l1",
            Effect = "static-gradient",
            Visible = true,
            Params = new Dictionary<string, string>
            {
                ["palette"] = "#3344CC,#AA1122",
                ["speed"] = "0.5",
            },
        };
        Assert.True(runtime.ApplyDeviceState(keyboard.Key.Value, State(1.0, [gradient])));
        Assert.Equal(2, logo.AppliedCount);
        Assert.Equal(new NativeEffectRequest("static", "#AA1122", 0.5f, 1f, true), logo.LastApplied);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_LinkedDualFollowTreatsShadingSecondaryAsSingleColor()
    {
        var keyboard = new FakeLightingDevice(key: "hid:FAKE:4005:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard),
        };
        var logo = new FakeNativeDevice();
        LayerState Dual(string effect, string color, string color2) => new()
        {
            Id = "l1",
            Effect = effect,
            Visible = true,
            Params = new Dictionary<string, string>
            {
                ["color"] = color,
                ["color2"] = color2,
                ["colorMode"] = "dual",
                ["speed"] = "0.5",
            },
        };
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0, PrimaryDeviceKey = keyboard.Key.Value } };
        doc.Devices[keyboard.Key.Value] = State(1.0, [Dual("vortex", "#00e5ff", "#12204a")]);
        var linked = State(1.0, [Layer("static", "#FFFFFF", 0.5)]);
        linked.SyncMode = "linked";
        doc.Devices[logo.Key.Value] = linked;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = keyboard, Layout = TestLayouts.WithLeds(4) },
                new RuntimeDeviceOptions { Device = logo, Layout = LogoLayout() },
            ],
        });

        runtime.Start();
        // 漩涡的次色仅作暗部修饰：按主色跟随，不走混色循环。
        Assert.Equal(new NativeEffectRequest("breathing", "#00E5FF", 0.5f, 1f, true), Assert.Single(logo.Applied));

        // 呼吸的双色是两色交替显示：仍走混色循环。
        Assert.True(runtime.ApplyDeviceState(keyboard.Key.Value, State(1.0, [Dual("breathing", "#ff6a1a", "#1e6bff")])));
        Assert.Equal(2, logo.AppliedCount);
        Assert.Equal(new NativeEffectRequest("color-cycle", "#FF6A1A", 0.5f, 1f, true), logo.LastApplied);
        await runtime.StopAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20);
    }

    private static KeyboardLayout LogoLayout() => KeyboardLayout.CreateLinearZones("ec-logo-1", "Logo", 1);

    private static LayerState Layer(string effect, string color, double speed, bool visible = true) => new()
    {
        Id = "l1",
        Effect = effect,
        Visible = visible,
        Params = new Dictionary<string, string>
        {
            ["color"] = color,
            ["speed"] = speed.ToString(System.Globalization.CultureInfo.InvariantCulture),
        },
    };

    private static DeviceLightingState State(double brightness, LayerState[] layers, bool enabled = true) => new()
    {
        Enabled = enabled,
        Brightness = brightness,
        Layers = [.. layers],
    };

    private static LightingStateDocument Document(string key, double brightness, LayerState[] layers)
    {
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0 } };
        doc.Devices[key] = State(brightness, layers);
        return doc;
    }

    private sealed class FakeNativeDevice : ILightingDevice, INativeEffectDevice
    {
        private readonly object _gate = new();
        private bool _streaming;
        private bool _faulted;
        private int _beginCalls;
        private int _handBackCalls;
        private int _submitCalls;

        public DeviceKey Key { get; } = new("hid:FAKE:5001:0:0");
        public string DriverId => "fake-native";

        public FakeNativeDevice(string[]? supportedEffects = null)
        {
            Capabilities = new DeviceCapabilities(
                HwCapability.None,
                1,
                DeviceFormFactor.Logo,
                IsBuiltIn: true,
                SupportsLayers: true,
                SupportsMask: false,
                DefaultName: "Fake Logo",
                SupportedEffects: supportedEffects ?? ["static", "breathing", "color-cycle"],
                EffectParams: new Dictionary<string, EffectParamSupport>
                {
                    ["static"] = new("rgb", false, true),
                    ["breathing"] = new("rgb", true, true),
                    ["color-cycle"] = new("none", true, true),
                },
                BrightnessSteps: 4);
        }

        public DeviceCapabilities Capabilities { get; }
        public IFirmwareController? Firmware => null;
        public bool FailApply { get; set; }
        public List<NativeEffectRequest> Applied { get; } = [];
        public int BeginCalls => Volatile.Read(ref _beginCalls);
        public int HandBackCalls => Volatile.Read(ref _handBackCalls);
        public int SubmitCalls => Volatile.Read(ref _submitCalls);
        public bool SoftwareStreaming { get { lock (_gate) return _streaming; } }
        public bool Faulted { get { lock (_gate) return _faulted; } }
        public int AppliedCount { get { lock (_gate) return Applied.Count; } }
        public NativeEffectRequest LastApplied { get { lock (_gate) return Applied[^1]; } }

        public bool BeginSoftwareStreaming()
        {
            Interlocked.Increment(ref _beginCalls);
            lock (_gate)
            {
                if (_faulted) return false;
                _streaming = true;
                return true;
            }
        }

        public bool ReenterSoftwareStreaming() => BeginSoftwareStreaming();

        public void StopSoftwareStreaming()
        {
            lock (_gate) _streaming = false;
        }

        public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
        {
            Interlocked.Increment(ref _submitCalls);
            return true;
        }

        public bool ApplyNativeEffect(NativeEffectRequest request)
        {
            lock (_gate)
            {
                Applied.Add(request);
                if (FailApply)
                {
                    _faulted = true;
                    return false;
                }
                return true;
            }
        }

        public bool HandBackToFirmware()
        {
            Interlocked.Increment(ref _handBackCalls);
            lock (_gate)
            {
                _streaming = false;
                return true;
            }
        }

        public bool HandBackBestEffort() => HandBackToFirmware();

        public void Dispose()
        {
            lock (_gate) _streaming = false;
        }
    }
}
