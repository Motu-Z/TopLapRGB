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
        Assert.Equal(0, device.SubmitCalls); // 原厂辅助设备不参与逐帧提交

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
        global.RunMode = RunMode.Idle;
        global.IdleBehavior = IdleBehavior.Blackout;
        runtime.ApplyGlobalState(global);
        Assert.Equal(2, device.Applied.Count);
        Assert.Equal(NativeEffectRequest.Off, device.Applied[^1]);

        global = runtime.GetGlobalStateSnapshot();
        global.RunMode = RunMode.FirmwareNative;
        runtime.ApplyGlobalState(global);
        Assert.Equal(2, device.Applied.Count); // FirmwareNative 不下发
        Assert.Equal(1, device.HandBackCalls);
        Assert.False(device.SoftwareStreaming);

        global = runtime.GetGlobalStateSnapshot();
        global.RunMode = RunMode.ActiveSoftware;
        runtime.ApplyGlobalState(global);
        Assert.Equal(3, device.Applied.Count);
        Assert.Equal(new NativeEffectRequest("static", "#FFFFFF", 0.5f, 1f, true), device.Applied[^1]);
        Assert.Equal(2, device.BeginCalls);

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
        Assert.Contains(logs, line => line.Contains("辅助设备灯效写入失败"));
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
        public DeviceCapabilities Capabilities { get; } = new(
            HwCapability.None,
            1,
            DeviceFormFactor.Logo,
            IsBuiltIn: true,
            SupportsLayers: true,
            SupportsMask: false,
            DefaultName: "Fake Logo",
            SupportedEffects: ["static", "breathing", "color-cycle"],
            EffectParams: new Dictionary<string, EffectParamSupport>
            {
                ["static"] = new("rgb", false, true),
                ["breathing"] = new("rgb", true, true),
                ["color-cycle"] = new("none", true, true),
            },
            BrightnessSteps: 4);
        public IFirmwareController? Firmware => null;
        public bool FailApply { get; set; }
        public List<NativeEffectRequest> Applied { get; } = [];
        public int BeginCalls => Volatile.Read(ref _beginCalls);
        public int HandBackCalls => Volatile.Read(ref _handBackCalls);
        public int SubmitCalls => Volatile.Read(ref _submitCalls);
        public bool SoftwareStreaming { get { lock (_gate) return _streaming; } }
        public bool Faulted { get { lock (_gate) return _faulted; } }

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
