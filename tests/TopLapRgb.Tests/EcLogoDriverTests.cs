using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class EcLogoDriverTests
{
    private const int ProjectId = EcLogoProtocol.ProjectIdAddress;
    private const int Mode = EcLogoProtocol.RegMode;
    private const int Red = EcLogoProtocol.RegRed;
    private const int Green = EcLogoProtocol.RegGreen;
    private const int Blue = EcLogoProtocol.RegBlue;
    private const int Apply = EcLogoProtocol.RegApply;
    private const int Breathing = EcLogoProtocol.RegBreathing;
    private const int Control = EcLogoProtocol.RegControl;
    private const int KeyboardSupport = EcLogoProtocol.RegKeyboardSupport;

    private static FakeEc SupportedEc()
    {
        var ec = new FakeEc();
        ec.Registers[ProjectId] = EcLogoProtocol.ExpectedProjectId;
        ec.Registers[Control] = 0x81; // 支持位 + 亮度档 4
        ec.Registers[Mode] = 0xE0; // Mix + Logo + Latch(bit5) 其它状态位
        ec.Registers[Breathing] = 0xA3; // 高 5 位其它状态 + 呼吸色码 3
        ec.Registers[Red] = 0x20;
        ec.Registers[Green] = 0x10;
        ec.Registers[Blue] = 0x05;
        ec.Registers[Apply] = 0x40;
        return ec;
    }

    private static EcLogoDevice CreateDevice(FakeEc ec) =>
        new(ec, new DeviceKey(EcLogoDevice.KeyValue));

    private static TongfangDeviceLeaseProvider TestLeaseProvider() =>
        new("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));

    private static EcLogoDriverEntry Entry(FakeEc ec, IReadOnlyList<HidDeviceDescriptor>? hid = null, IDeviceLeaseProvider? lease = null,
        Func<HidDeviceDescriptor, IteAuxChannel>? auxChannelFactory = null) =>
        new(ec, lease ?? TestLeaseProvider(), () => hid ?? [], auxChannelFactory);

    private static HidDeviceDescriptor UsbLightbarDescriptor() =>
        new(TongfangIds.VendorId, TongfangIds.LightbarProductId, 0xFF02, TongfangIds.LightbarUsage, 0, 65, 9,
            "\\\\?\\hid#vid_048d&pid_7001&mi_00#test");

    private static IteAuxChannel AuxChannel(byte capability) =>
        new(() =>
        {
            var channel = new FakeHidChannel();
            channel.FeatureResponses.Enqueue([0, 0, capability, 0, 0, 0, 0, 0, 0]);
            return channel;
        });

    private static NativeEffectRequest Effect(string effect, string color = "#FFFFFF", float brightness = 1f, float speed = 0.5f) =>
        new(effect, color, speed, brightness, true);

    [Fact]
    public void Protocol_ColorQuantizationMatchesReference()
    {
        Assert.Equal(0, EcLogoProtocol.ToRaw(0));
        Assert.Equal(0, EcLogoProtocol.ToRaw(5));
        Assert.Equal(10, EcLogoProtocol.ToRaw(51));
        Assert.Equal(10, EcLogoProtocol.ToRaw(54));
        Assert.Equal(25, EcLogoProtocol.ToRaw(128));
        Assert.Equal(50, EcLogoProtocol.ToRaw(255));
        Assert.Equal(0x80, EcLogoProtocol.BrightnessBits(EcLogoProtocol.BrightnessFull));
    }

    [Fact]
    public void Device_ExposesKeyAndCapabilities()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.Equal("ec:tongfang:logo", device.Key.Value);
        Assert.Equal(EcLogoDevice.Id, device.DriverId);
        var caps = device.Capabilities;
        Assert.Equal(HwCapability.None, caps.Primary);
        Assert.Equal(1, caps.ZoneCount);
        Assert.Equal(DeviceFormFactor.Logo, caps.FormFactor);
        Assert.True(caps.IsBuiltIn);
        Assert.False(caps.SupportsMask);
        Assert.Equal("EC Logo", caps.DefaultName);
        Assert.NotNull(caps.SupportedEffects);
        Assert.Equal(["static", "breathing", "color-cycle"], caps.SupportedEffects);
        Assert.Equal(4, caps.BrightnessSteps);
        Assert.NotNull(caps.EffectParams);
        var effectParams = caps.EffectParams!;
        Assert.Equal(new EffectParamSupport("rgb", false, true, false), effectParams["static"]);
        Assert.Equal(new EffectParamSupport("preset", false, true, false), effectParams["breathing"]);
        Assert.Equal(new EffectParamSupport("none", false, true, false), effectParams["color-cycle"]);
        Assert.Equal(
            new Dictionary<string, string> { ["static"] = "单色", ["breathing"] = "呼吸", ["color-cycle"] = "混色" },
            caps.NativeEffects);
        string json = System.Text.Json.JsonSerializer.Serialize(caps, TopLapRgb.Host.LightingJson.Options);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal("混色", doc.RootElement.GetProperty("nativeEffects").GetProperty("color-cycle").GetString());
        Assert.False(caps.SupportsCalibration);
        Assert.False(caps.SupportsFirmwareRead);
        Assert.False(caps.SupportsFirmwarePersist);
        Assert.Null(device.Firmware);
    }

    [Fact]
    public void Device_BeginCapturesBaselineWithoutWriting()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.DoesNotContain(ec.Ops, op => op.Write);
        Assert.False(device.Faulted);
    }

    [Fact]
    public void Device_StaticEffectWritesRegistersAndPreservesLatchBit()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF8000", 1f)));

        // R=255→50, G=128→25, B=0→0；Mode 只动 Mix/Logo，bit5 Latch 保留。
        Assert.Equal(0x60, ec.Registers[Mode]);
        Assert.Equal(0xA0, ec.Registers[Breathing]);
        Assert.Equal(50, ec.Registers[Red]);
        Assert.Equal(25, ec.Registers[Green]);
        Assert.Equal(0, ec.Registers[Blue]);
        Assert.Equal(0x81, ec.Registers[Control]);
        Assert.Equal(0x50, ec.Registers[Apply]);
        Assert.Equal(0x20, (byte)(ec.Registers[Mode] & 0x20));
    }

    [Fact]
    public void Device_StaticBrightnessQuantizesToFourSteps()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("static", "#000000", 0.3f)));
        Assert.Equal(0x21, ec.Registers[Control]); // 支持位 + 档位 1
        Assert.True(device.ApplyNativeEffect(Effect("static", "#000000", 0.6f)));
        Assert.Equal(0x41, ec.Registers[Control]); // 档位 2
        Assert.True(device.ApplyNativeEffect(Effect("static", "#000000", 1f)));
        Assert.Equal(0x81, ec.Registers[Control]); // 档位 4
    }

    [Fact]
    public void Device_BreathingUsesNearestPaletteCode()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#FF0000", 0.75f)));
        Assert.Equal(0xA2, ec.Registers[Breathing]); // 高 5 位保留，色码 2 红
        Assert.Equal(0, ec.Registers[Red]);
        Assert.Equal(0, ec.Registers[Green]);
        Assert.Equal(0, ec.Registers[Blue]);
        Assert.Equal(0x60, ec.Registers[Mode]);
        Assert.Equal(0x61, ec.Registers[Control]); // 档位 3 + 支持位
        Assert.Equal(0x50, ec.Registers[Apply]);

        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#FFFFFF", 1f)));
        Assert.Equal(0xA1, ec.Registers[Breathing]); // 色码 1 白

        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#8A00FF", 1f)));
        Assert.Equal(0xA6, ec.Registers[Breathing]); // 色码 6 紫
    }

    [Fact]
    public void Device_ColorCycleSetsMixAndLogoAndClearsRgb()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("color-cycle", "#123456", 0.5f)));
        Assert.Equal(0xA0, ec.Registers[Breathing]);
        Assert.Equal(0, ec.Registers[Red]);
        Assert.Equal(0, ec.Registers[Green]);
        Assert.Equal(0, ec.Registers[Blue]);
        Assert.Equal(0xE0, ec.Registers[Mode]); // Mix + Logo + Latch
        Assert.Equal(0x41, ec.Registers[Control]); // 档位 2 + 支持位
        Assert.Equal(0x50, ec.Registers[Apply]);
    }

    [Fact]
    public void Device_OffClearsBrightnessOnly()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF0000", 1f)));
        Assert.True(device.ApplyNativeEffect(NativeEffectRequest.Off));

        Assert.Equal(0x01, ec.Registers[Control]);
        Assert.Equal(0x60, ec.Registers[Mode]); // 未动 Latch/Logo 位
        Assert.Equal(0x20, (byte)(ec.Registers[Mode] & 0x20));
        Assert.Equal(0x50, ec.Registers[Apply]);
    }

    [Fact]
    public void Device_DisabledOrZeroBrightnessTurnsOff()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("static", "#FF0000", 0.5f, 1f, false)));
        Assert.Equal(0x01, ec.Registers[Control]);

        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF0000", 0f)));
        Assert.Equal(0x01, ec.Registers[Control]);
    }

    [Fact]
    public void Device_BrightnessReadbackMismatchFailsAndFaults()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        ec.ControlReadbackOverride = 0x01; // 写 0x7AB 后高 3 位亮度未生效
        Assert.False(device.ApplyNativeEffect(Effect("static", "#FF0000", 1f)));
        Assert.True(device.Faulted);
    }

    [Fact]
    public void Device_HandBackRestoresBaselineSnapshot()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#00FF00", 1f)));
        Assert.True(device.HandBackToFirmware());

        Assert.False(device.SoftwareStreaming);
        Assert.Equal(0xE0, ec.Registers[Mode]);
        Assert.Equal(0xA3, ec.Registers[Breathing]);
        Assert.Equal(0x20, ec.Registers[Red]);
        Assert.Equal(0x10, ec.Registers[Green]);
        Assert.Equal(0x05, ec.Registers[Blue]);
        Assert.Equal(0x81, ec.Registers[Control]);
        Assert.Equal(0x50, ec.Registers[Apply]);
    }

    [Fact]
    public void Device_ReenterReusesOriginalBaseline()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF0000", 1f)));
        device.StopSoftwareStreaming();
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#00FF00", 1f)));
        Assert.True(device.HandBackToFirmware());

        Assert.Equal(0xE0, ec.Registers[Mode]);
        Assert.Equal(0xA3, ec.Registers[Breathing]);
        Assert.Equal(0x20, ec.Registers[Red]);
        Assert.Equal(0x10, ec.Registers[Green]);
        Assert.Equal(0x05, ec.Registers[Blue]);
        Assert.Equal(0x81, ec.Registers[Control]);
    }

    [Fact]
    public void Device_BeginReadFailureFailsClosed()
    {
        var ec = SupportedEc();
        ec.FailReads = true;
        using var device = CreateDevice(ec);

        Assert.False(device.BeginSoftwareStreaming());
        Assert.True(device.Faulted);
        ec.FailReads = false;
        Assert.False(device.ApplyNativeEffect(Effect("static", "#FF0000", 1f)));
        Assert.Empty(ec.Ops);
    }

    [Fact]
    public void Device_WriteFailureFaultsAndBlocksLaterEffects()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        ec.FailWrites = true;
        Assert.False(device.ApplyNativeEffect(Effect("static", "#FF0000", 1f)));
        Assert.True(device.Faulted);
        int opsAfterFail = ec.Ops.Count;
        ec.FailWrites = false;
        Assert.False(device.ApplyNativeEffect(Effect("static", "#0000FF", 1f)));
        Assert.Equal(opsAfterFail, ec.Ops.Count);

        Assert.True(device.HandBackToFirmware());
        Assert.Equal(0xE0, ec.Registers[Mode]);
        Assert.Equal(0x20, ec.Registers[Red]);
        Assert.Equal(0x10, ec.Registers[Green]);
        Assert.Equal(0x05, ec.Registers[Blue]);
    }

    [Fact]
    public void Device_HandBackFailureKeepsBaselineForBestEffortRetry()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#0000FF", 1f)));
        ec.FailWrites = true;
        Assert.False(device.HandBackToFirmware());
        Assert.True(device.Faulted);
        ec.FailWrites = false;
        Assert.True(device.HandBackBestEffort());
        Assert.Equal(0xE0, ec.Registers[Mode]);
        Assert.Equal(0x20, ec.Registers[Red]);
        Assert.Equal(0x10, ec.Registers[Green]);
        Assert.Equal(0x05, ec.Registers[Blue]);
    }

    [Fact]
    public void Device_ReadStatusReportsProjectSupportAndEffect()
    {
        var ec = SupportedEc();
        Assert.True(EcLogoDevice.TryReadStatus(ec, out EcLogoStatus status));
        Assert.Equal(EcLogoProtocol.ExpectedProjectId, status.ProjectId);
        Assert.True(status.Supported);
        Assert.Equal(4, status.Brightness);
        Assert.Equal("mix", status.Effect);
        Assert.Equal(3, status.BreathingColor);
        Assert.Equal((byte)0x20, status.Red);
        Assert.Equal((byte)0x10, status.Green);
        Assert.Equal((byte)0x05, status.Blue);

        ec.Registers[Mode] = 0x40;
        ec.Registers[Breathing] = 0xA5;
        Assert.True(EcLogoDevice.TryReadStatus(ec, out status));
        Assert.Equal("breathing", status.Effect);
        Assert.Equal(5, status.BreathingColor);

        ec.Registers[Breathing] = 0xA0;
        Assert.True(EcLogoDevice.TryReadStatus(ec, out status));
        Assert.Equal("single", status.Effect);
        Assert.Equal(0, status.BreathingColor);

        ec.FailReads = true;
        Assert.False(EcLogoDevice.TryReadStatus(ec, out _));
    }

    [Fact]
    public void DriverEntry_AcceptsProject0x19AndMarksExperimental()
    {
        var ec = SupportedEc();
        ec.Registers[ProjectId] = EcLogoProtocol.ProjectId19;
        using var entry = Entry(ec);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        var device = Assert.Single(devices);
        Assert.Equal(EcLogoDevice.KeyValue, device.Key.Value);
        Assert.Contains("0x19", detail);
        Assert.Contains("experimental", detail);
    }

    [Fact]
    public void DriverEntry_Project0x1AAllowsWithoutSupportBit()
    {
        var ec = SupportedEc();
        ec.Registers[Control] = 0x80; // 0x7AB bit0=0
        using var entry = Entry(ec);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Single(devices);
        Assert.Contains("X6", detail);
        Assert.DoesNotContain("experimental", detail);
    }

    [Fact]
    public void DriverEntry_ReadFailureFailsClosed()
    {
        var ec = SupportedEc();
        ec.FailReads = true;
        using var entry = Entry(ec);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Empty(devices);
        Assert.Equal("", detail);
    }

    [Fact]
    public void DriverEntry_WhiteKeyboardSharedChannelIsRejected()
    {
        var ec = SupportedEc();
        ec.Registers[Apply] = 0x41; // 0x78C bit0=1
        using var entry = Entry(ec);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out _));
        Assert.Empty(devices);
    }

    [Fact]
    public void DriverEntry_SingleZoneWithoutPerKeyHidIsRejected()
    {
        var ec = SupportedEc();
        ec.Registers[KeyboardSupport] = EcLogoProtocol.SingleZoneKeyboardBit;
        using (var entry = Entry(ec))
        {
            var devices = new List<ILightingDevice>();
            Assert.False(entry.TryOpen(Layout(), devices, out _));
            Assert.Empty(devices);
        }

        // 排除的辅助通道 PID 不计入逐键 HID。
        using (var entry = Entry(ec, hid: [TongfangTestData.Descriptor(pid: 0x6008)]))
        {
            var devices = new List<ILightingDevice>();
            Assert.False(entry.TryOpen(Layout(), devices, out _));
            Assert.Empty(devices);
        }
    }

    [Fact]
    public void DriverEntry_SingleZoneWithPerKeyHidIsAllowed()
    {
        var ec = SupportedEc();
        ec.Registers[KeyboardSupport] = EcLogoProtocol.SingleZoneKeyboardBit;
        using var entry = Entry(ec, hid: [TongfangTestData.Descriptor()]);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out _));
        Assert.Single(devices);
    }

    [Fact]
    public void DriverEntry_UnknownProjectWithoutSupportOrPerKeyHidIsRejected()
    {
        var ec = SupportedEc();
        ec.Registers[ProjectId] = 0x55;
        ec.Registers[Control] = 0x80; // 0x7AB bit0=0
        using var entry = Entry(ec);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out _));
        Assert.Empty(devices);
    }

    [Fact]
    public void DriverEntry_SupportBitAllowsUnknownProject()
    {
        var ec = SupportedEc();
        ec.Registers[ProjectId] = 0x55;
        ec.Registers[Control] = 0x81; // 0x7AB bit0=1
        using var entry = Entry(ec);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Single(devices);
        Assert.DoesNotContain("experimental", detail);
    }

    [Fact]
    public void DriverEntry_PerKeyHidFallbackAllowsUnknownProject()
    {
        var ec = SupportedEc();
        ec.Registers[ProjectId] = 0x55;
        ec.Registers[Control] = 0x80; // 0x7AB bit0=0
        using var entry = Entry(ec, hid: [TongfangTestData.Descriptor()]);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Single(devices);
        Assert.Contains("逐键", detail);
        Assert.Contains("experimental", detail);
    }

    [Fact]
    public void DriverEntry_UsbLogoEvidenceWinsOverProjectCodeWhenSupportBitClear()
    {
        var ec = SupportedEc();
        ec.Registers[ProjectId] = EcLogoProtocol.ProjectId19;
        ec.Registers[Control] = 0x80; // 0x7AB bit0=0
        using var entry = Entry(ec, hid: [UsbLightbarDescriptor()], auxChannelFactory: _ => AuxChannel(0x09));
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out _));
        Assert.Empty(devices);
    }

    [Fact]
    public void DriverSet_UsbLogoEvidenceMountsSingleKeyboardLightbarAndLogo()
    {
        using var marker = new TempMarkerScope();
        var keyboard = TongfangTestData.Descriptor(pid: 0x600B);
        var lightbar = UsbLightbarDescriptor();
        IReadOnlyList<HidDeviceDescriptor> descriptors = [keyboard, lightbar];
        var ec = SupportedEc();
        ec.Registers[ProjectId] = EcLogoProtocol.ProjectId19;
        ec.Registers[Control] = 0x80;
        var lease = TestLeaseProvider();
        var keyboardChannel = new FakeHidChannel(keyboard);
        keyboardChannel.FeatureResponses.Enqueue([0, 0x80, 0x14, 0, 0, 0, 0, 0, 0]);
        keyboardChannel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var keyboardEntry = new TongfangDriverEntry(null, ec, () => descriptors, _ => keyboardChannel, lease);
        using var logoEntry = new EcLogoDriverEntry(ec, lease, () => descriptors, _ => AuxChannel(0x09));
        using var singleZoneEntry = new EcSingleZoneKeyboardDriverEntry(ec, lease, () => descriptors);
        using var iteEntry = new IteAuxDriverEntry(() => descriptors, _ => AuxChannel(0x09), ec, lease);
        using var ecLightbarEntry = new EcLightbarDriverEntry(ec, lease, () => descriptors);
        var devices = new List<ILightingDevice>();
        var layout = TestLayouts.Generic();

        Assert.True(keyboardEntry.TryOpen(layout, devices, out _));
        Assert.False(logoEntry.TryOpen(layout, devices, out _));
        Assert.False(singleZoneEntry.TryOpen(layout, devices, out _));
        Assert.True(iteEntry.TryOpen(layout, devices, out _));
        Assert.False(ecLightbarEntry.TryOpen(layout, devices, out _));

        Assert.Equal(3, devices.Count);
        Assert.Single(devices.OfType<TongfangLightingDevice>());
        Assert.Single(devices.OfType<IteLightbarDevice>());
        var logo = Assert.Single(devices.OfType<IteUsbLogoDevice>());
        Assert.Empty(devices.OfType<EcLogoDevice>());
        Assert.Equal(["static", "breathing", "wave", "rain", "color-cycle"], logo.Capabilities.SupportedEffects!);
        foreach (var device in devices) device.Dispose();
    }

    [Fact]
    public void DriverEntry_LeaseContentionPreventsSecondDevice()
    {
        var ec = SupportedEc();
        var provider = TestLeaseProvider();
        using var first = new EcLogoDriverEntry(ec, provider, () => []);
        using var second = new EcLogoDriverEntry(ec, provider, () => []);
        var firstDevices = new List<ILightingDevice>();
        var secondDevices = new List<ILightingDevice>();

        Assert.True(first.TryOpen(Layout(), firstDevices, out _));
        Assert.False(second.TryOpen(Layout(), secondDevices, out _));
        Assert.Single(firstDevices);
        Assert.Empty(secondDevices);
        Assert.NotEmpty(second.LeaseWarning ?? "");

        Assert.True(first.TryOpen(Layout(), firstDevices, out _));
        Assert.Equal(2, firstDevices.Count);

        first.Dispose();
        using var third = new EcLogoDriverEntry(ec, provider, () => []);
        Assert.True(third.TryOpen(Layout(), secondDevices, out _));
        Assert.Single(secondDevices);
    }

    [Fact]
    public void LeaseProvider_SupportsEcLogoKey()
    {
        var provider = TestLeaseProvider();
        var key = new DeviceKey(EcLogoDevice.KeyValue);
        var result = provider.TryAcquire(key, TimeSpan.FromMilliseconds(300));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Lease);
        Assert.Equal(key, result.Lease!.Key);
        result.Lease.Dispose();
    }

    [Fact]
    public void DeviceIdentityAliases_MapLegacyIdentifiers()
    {
        TongfangIdentityAliases.Register();

        Assert.Equal("ec:tongfang:logo", EcLogoDevice.KeyValue);
        Assert.Equal("tongfang-hid-keyboard", TongfangLightingDevice.Id);
        Assert.Equal(EcLogoDevice.KeyValue, DeviceIdentityAliases.NormalizeDeviceKey(TongfangIdentityAliases.LegacyEcLogoKey));
        Assert.Equal(TongfangLightingDevice.Id, DeviceIdentityAliases.NormalizeDriverId(TongfangIdentityAliases.LegacyKeyboardDriverId));
    }

    [Fact]
    public void LeaseProvider_LegacyEcLogoKey_SharesLeaseWithCurrentKey()
    {
        TongfangIdentityAliases.Register();
        var provider = TestLeaseProvider();
        var current = new DeviceKey(EcLogoDevice.KeyValue);
        var legacy = new DeviceKey(TongfangIdentityAliases.LegacyEcLogoKey);
        var first = provider.TryAcquire(current, TimeSpan.FromMilliseconds(300));
        Assert.True(first.Succeeded);
        Assert.NotNull(first.Lease);

        var blocked = provider.TryAcquire(legacy, TimeSpan.FromMilliseconds(30));
        Assert.False(blocked.Succeeded);
        Assert.Null(blocked.Lease);

        first.Lease!.Dispose();
        var second = provider.TryAcquire(legacy, TimeSpan.FromMilliseconds(300));
        Assert.True(second.Succeeded);
        Assert.NotNull(second.Lease);
        Assert.Equal(legacy, second.Lease!.Key);
        second.Lease.Dispose();
    }

    private static KeyboardLayout Layout() =>
        KeyboardLayout.CreateLinearZones("ec-logo-1", "Logo", 1);

    private sealed class FakeEc : IEcByteAccess
    {
        public Dictionary<int, byte> Registers { get; } = new();
        public List<(bool Write, int Address, byte Value)> Ops { get; } = [];
        public bool FailReads { get; set; }
        public bool FailWrites { get; set; }
        public byte? ControlReadbackOverride { get; set; }

        public bool TryReadByte(int address, out byte value)
        {
            if (FailReads)
            {
                value = 0;
                return false;
            }
            value = address == Control && ControlReadbackOverride is byte forced
                ? forced
                : Registers.TryGetValue(address, out byte current) ? current : (byte)0;
            Ops.Add((false, address, value));
            return true;
        }

        public bool TryWriteByte(int address, byte value)
        {
            if (FailWrites) return false;
            Registers[address] = value;
            Ops.Add((true, address, value));
            return true;
        }
    }
}
