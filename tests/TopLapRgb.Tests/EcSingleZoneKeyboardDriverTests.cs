using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class EcSingleZoneKeyboardDriverTests
{
    private const int Support = EcSingleZoneKeyboardProtocol.RegKeyboardSupport;
    private const int Backlight = EcSingleZoneKeyboardProtocol.RegBacklight;
    private const int Trigger = EcSingleZoneKeyboardProtocol.RegTrigger;
    private const int Red = EcSingleZoneKeyboardProtocol.RegRed;
    private const int Green = EcSingleZoneKeyboardProtocol.RegGreen;
    private const int Blue = EcSingleZoneKeyboardProtocol.RegBlue;
    private const int Breathing = EcSingleZoneKeyboardProtocol.RegBreathing;

    private static FakeEc SupportedEc()
    {
        var ec = new FakeEc();
        ec.Registers[Support] = EcSingleZoneKeyboardProtocol.SingleZoneBit;
        ec.Registers[Backlight] = 0x4D; // 高 4 位档位 2，低 4 位含 0x0D
        ec.Registers[Trigger] = 0x85; // Rainbow + 其它触发位，Latch 未置
        ec.Registers[Breathing] = 0xA5; // 高 5 位其它状态 + 呼吸色码 5
        ec.Registers[Red] = 0x20;
        ec.Registers[Green] = 0x10;
        ec.Registers[Blue] = 0x05;
        return ec;
    }

    private static EcSingleZoneKeyboardDevice CreateDevice(FakeEc ec) =>
        new(ec, new DeviceKey(EcSingleZoneKeyboardDevice.KeyValue));

    private static TongfangDeviceLeaseProvider TestLeaseProvider() =>
        new("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));

    private static EcSingleZoneKeyboardDriverEntry Entry(FakeEc ec, IReadOnlyList<HidDeviceDescriptor>? hid = null, IDeviceLeaseProvider? lease = null) =>
        new(ec, lease ?? TestLeaseProvider(), () => hid ?? []);

    private static NativeEffectRequest Effect(string effect, string color = "#FFFFFF", float brightness = 1f, bool enabled = true) =>
        new(effect, color, 0f, brightness, enabled);

    private static KeyboardLayout Layout() => KeyboardLayout.CreateLinearZones("ec-keyboard-1", "Keyboard (1)", 1);

    [Fact]
    public void Protocol_ScaleChannelAndWhiteSpecial()
    {
        Assert.Equal(0, EcSingleZoneKeyboardProtocol.ScaleChannel(0));
        Assert.Equal(1, EcSingleZoneKeyboardProtocol.ScaleChannel(1));
        Assert.Equal(25, EcSingleZoneKeyboardProtocol.ScaleChannel(128));
        Assert.Equal(50, EcSingleZoneKeyboardProtocol.ScaleChannel(255));
        Assert.Equal((50, 40, 40), EcSingleZoneKeyboardProtocol.ScaleColor(RgbColor.FromHex("#FFFFFF")));
        Assert.Equal((50, 25, 0), EcSingleZoneKeyboardProtocol.ScaleColor(RgbColor.FromHex("#FF8000")));
    }

    [Fact]
    public void Protocol_DecodeLevelMapsHighNibble()
    {
        Assert.Equal(0, EcSingleZoneKeyboardProtocol.DecodeLevel(0x00));
        Assert.Equal(1, EcSingleZoneKeyboardProtocol.DecodeLevel(0x20));
        Assert.Equal(1, EcSingleZoneKeyboardProtocol.DecodeLevel(0x30));
        Assert.Equal(2, EcSingleZoneKeyboardProtocol.DecodeLevel(0x40));
        Assert.Equal(2, EcSingleZoneKeyboardProtocol.DecodeLevel(0x50));
        Assert.Equal(3, EcSingleZoneKeyboardProtocol.DecodeLevel(0x60));
        Assert.Equal(3, EcSingleZoneKeyboardProtocol.DecodeLevel(0x70));
        Assert.Equal(4, EcSingleZoneKeyboardProtocol.DecodeLevel(0x80));
        Assert.Equal(4, EcSingleZoneKeyboardProtocol.DecodeLevel(0x90));
        Assert.Equal(0, EcSingleZoneKeyboardProtocol.DecodeLevel(0xA0));
    }

    [Fact]
    public void Device_ExposesKeyAndCapabilities()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.Equal("ec:tongfang:keyboard", device.Key.Value);
        Assert.Equal("tongfang-ec-keyboard", device.DriverId);
        var caps = device.Capabilities;
        Assert.Equal(HwCapability.None, caps.Primary);
        Assert.Equal(1, caps.ZoneCount);
        Assert.Equal(DeviceFormFactor.Keyboard, caps.FormFactor);
        Assert.True(caps.IsBuiltIn);
        Assert.False(caps.SupportsMask);
        Assert.Equal("EC Keyboard", caps.DefaultName);
        Assert.Equal(["static", "breathing", "color-cycle"], caps.SupportedEffects!);
        Assert.Equal(4, caps.BrightnessSteps);
        Assert.Equal(new EffectParamSupport("rgb", false, true, false), caps.EffectParams!["static"]);
        Assert.Equal(new EffectParamSupport("preset", false, true, false), caps.EffectParams["breathing"]);
        Assert.Equal(new EffectParamSupport("none", false, true, false), caps.EffectParams["color-cycle"]);
        Assert.Equal(
            new Dictionary<string, string> { ["static"] = "单色", ["breathing"] = "呼吸", ["color-cycle"] = "混色" },
            caps.NativeEffects);
        Assert.False(caps.SupportsCalibration);
        Assert.False(caps.SupportsFirmwareRead);
        Assert.Null(device.Firmware);
    }

    [Fact]
    public void Device_BeginCapturesSnapshotWithoutWriting()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.DoesNotContain(ec.Ops, op => op.Write);
        Assert.False(device.Faulted);
    }

    [Fact]
    public void Device_StaticWritesScaledRgbClearsRainbowAndLatch()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF8000", 1f)));

        Assert.Equal((byte)0x25, ec.Registers[Trigger]); // 清 bit7、置 bit5、保留 bit2/bit0
        Assert.Equal((byte)0xA0, ec.Registers[Breathing]); // 高 5 位保留，低 3 位清 0
        Assert.Equal((byte)50, ec.Registers[Red]);
        Assert.Equal((byte)25, ec.Registers[Green]);
        Assert.Equal((byte)0, ec.Registers[Blue]);
        Assert.Equal((byte)0x9D, ec.Registers[Backlight]); // (0x4D & 0x0D) | 0x90
    }

    [Fact]
    public void Device_BrightnessLevelsPreserveBacklightMask()
    {
        var ec = SupportedEc();
        ec.Registers[Backlight] = 0x4F; // bit1 电源禁用位预置为 1，开灯应清掉
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("static", "#000000", 0.3f)));
        Assert.Equal((byte)0x3D, ec.Registers[Backlight]); // (0x4F & 0x0D) | 0x30
        Assert.True(device.ApplyNativeEffect(Effect("static", "#000000", 0.6f)));
        Assert.Equal((byte)0x5D, ec.Registers[Backlight]);
        Assert.True(device.ApplyNativeEffect(Effect("static", "#000000", 0.8f)));
        Assert.Equal((byte)0x7D, ec.Registers[Backlight]);
        Assert.True(device.ApplyNativeEffect(Effect("static", "#000000", 1f)));
        Assert.Equal((byte)0x9D, ec.Registers[Backlight]);
    }

    [Fact]
    public void Device_WhiteSpecialUsesFixedRawTriplet()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("static", "#FFFFFF", 0.5f)));
        Assert.Equal((byte)50, ec.Registers[Red]);
        Assert.Equal((byte)40, ec.Registers[Green]);
        Assert.Equal((byte)40, ec.Registers[Blue]);
    }

    [Fact]
    public void Device_BreathingUsesNearestPaletteAndKeepsLatchAndRgb()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF8000", 1f)));
        ec.Registers[Trigger] = 0x85; // 重新准备含 Rainbow 的触发位

        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#FF0000", 0.5f)));
        Assert.Equal((byte)0x05, ec.Registers[Trigger]); // 只清 bit7，不碰 bit5
        Assert.Equal((byte)0xA2, ec.Registers[Breathing]); // 高 5 位保留，色码 2 红
        Assert.Equal((byte)50, ec.Registers[Red]); // 呼吸不写 RGB
        Assert.Equal((byte)25, ec.Registers[Green]);
        Assert.Equal((byte)0, ec.Registers[Blue]);
        Assert.Equal((byte)0x5D, ec.Registers[Backlight]);

        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#FFFFFF", 0.5f)));
        Assert.Equal((byte)0xA1, ec.Registers[Breathing]); // 色码 1 白
        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#8A00FF", 0.5f)));
        Assert.Equal((byte)0xA6, ec.Registers[Breathing]); // 色码 6 紫
    }

    [Fact]
    public void Device_ColorCycleClearsBreathingAndRgbAndSetsRainbowKeepingLatch()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF8000", 1f))); // Trigger=0x25, Latch 置位
        Assert.Equal((byte)0x25, ec.Registers[Trigger]);

        Assert.True(device.ApplyNativeEffect(Effect("color-cycle", "#FF8000", 0.5f)));
        Assert.Equal((byte)0xA5, ec.Registers[Trigger]); // 置 bit7，bit5 保持置位
        Assert.Equal((byte)0xA0, ec.Registers[Breathing]);
        Assert.Equal((byte)0, ec.Registers[Red]);
        Assert.Equal((byte)0, ec.Registers[Green]);
        Assert.Equal((byte)0, ec.Registers[Blue]);
        Assert.Equal((byte)0x5D, ec.Registers[Backlight]);
    }

    [Fact]
    public void Device_OffClearsPowerBreathingRgbAndPreservesOtherBits()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF8000", 1f)));
        Assert.True(device.ApplyNativeEffect(Effect("color-cycle", "#FF8000", 1f))); // Trigger=0xA5
        Assert.Equal((byte)0xA5, ec.Registers[Trigger]);

        Assert.True(device.ApplyNativeEffect(NativeEffectRequest.Off));
        Assert.Equal((byte)0x25, ec.Registers[Trigger]); // 清 bit7，bit5 保留
        Assert.Equal((byte)0xA0, ec.Registers[Breathing]);
        Assert.Equal((byte)0x1F, ec.Registers[Backlight]); // (0x4D & 0x0D) | 0x12
        Assert.Equal((byte)0, ec.Registers[Red]);
        Assert.Equal((byte)0, ec.Registers[Green]);
        Assert.Equal((byte)0, ec.Registers[Blue]);
    }

    [Fact]
    public void Device_DisabledOrZeroBrightnessTurnsOff()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF0000", 1f)));

        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF0000", 1f, enabled: false)));
        Assert.Equal((byte)0x1F, ec.Registers[Backlight]);
        Assert.Equal((byte)0, ec.Registers[Red]);

        ec.Registers[Trigger] = 0x85;
        ec.Registers[Breathing] = 0xA5;
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF0000", 0f)));
        Assert.Equal((byte)0x1F, ec.Registers[Backlight]);
        Assert.Equal((byte)0x05, ec.Registers[Trigger]);
        Assert.Equal((byte)0xA0, ec.Registers[Breathing]);
    }

    [Fact]
    public void Device_HandBackRestoresBaselineSnapshot()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("color-cycle", "#00FF00", 1f)));
        Assert.True(device.HandBackToFirmware());

        Assert.False(device.SoftwareStreaming);
        Assert.Equal((byte)0x85, ec.Registers[Trigger]);
        Assert.Equal((byte)0xA5, ec.Registers[Breathing]);
        Assert.Equal((byte)0x20, ec.Registers[Red]);
        Assert.Equal((byte)0x10, ec.Registers[Green]);
        Assert.Equal((byte)0x05, ec.Registers[Blue]);
        Assert.Equal((byte)0x4D, ec.Registers[Backlight]);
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

        Assert.Equal((byte)0x85, ec.Registers[Trigger]);
        Assert.Equal((byte)0xA5, ec.Registers[Breathing]);
        Assert.Equal((byte)0x20, ec.Registers[Red]);
        Assert.Equal((byte)0x10, ec.Registers[Green]);
        Assert.Equal((byte)0x05, ec.Registers[Blue]);
        Assert.Equal((byte)0x4D, ec.Registers[Backlight]);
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
        Assert.Equal((byte)0x85, ec.Registers[Trigger]);
        Assert.Equal((byte)0xA5, ec.Registers[Breathing]);
        Assert.Equal((byte)0x20, ec.Registers[Red]);
        Assert.Equal((byte)0x10, ec.Registers[Green]);
        Assert.Equal((byte)0x05, ec.Registers[Blue]);
        Assert.Equal((byte)0x4D, ec.Registers[Backlight]);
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

        Assert.Equal((byte)0x85, ec.Registers[Trigger]);
        Assert.Equal((byte)0xA5, ec.Registers[Breathing]);
        Assert.Equal((byte)0x20, ec.Registers[Red]);
        Assert.Equal((byte)0x10, ec.Registers[Green]);
        Assert.Equal((byte)0x05, ec.Registers[Blue]);
        Assert.Equal((byte)0x4D, ec.Registers[Backlight]);
    }

    [Fact]
    public void Device_StatusReadbackTreatsColorOrBreathingAsOnWhenBrightnessZero()
    {
        var ec = new FakeEc();
        ec.Registers[Backlight] = 0x00; // 亮度档 0，但 RGB 非零仍判开
        ec.Registers[Red] = 7;
        Assert.True(EcSingleZoneKeyboardDevice.TryReadStatus(ec, out EcSingleZoneKeyboardStatus status));
        Assert.True(status.On);
        Assert.Equal(0, status.Brightness);
        Assert.Equal(7, status.Red);

        ec.Registers[Red] = 0;
        ec.Registers[Breathing] = 0x03; // 仅呼吸色码非零也算开
        Assert.True(EcSingleZoneKeyboardDevice.TryReadStatus(ec, out status));
        Assert.True(status.On);
        Assert.Equal(3, status.BreathingColor);

        ec.Registers[Backlight] = 0x50; // 亮度档 2
        ec.Registers[Breathing] = 0;
        Assert.True(EcSingleZoneKeyboardDevice.TryReadStatus(ec, out status));
        Assert.True(status.On);
        Assert.Equal(2, status.Brightness);

        ec.Registers[Backlight] = 0x12; // bit1 电源禁用位：即使颜色非零也判关
        ec.Registers[Red] = 9;
        Assert.True(EcSingleZoneKeyboardDevice.TryReadStatus(ec, out status));
        Assert.False(status.On);
        Assert.Equal(0, status.Brightness);

        ec.Registers[Backlight] = 0x00;
        ec.Registers[Red] = 0;
        ec.Registers[Green] = 0;
        ec.Registers[Blue] = 0;
        ec.Registers[Breathing] = 0;
        Assert.True(EcSingleZoneKeyboardDevice.TryReadStatus(ec, out status));
        Assert.False(status.On);

        ec.FailReads = true;
        Assert.False(EcSingleZoneKeyboardDevice.TryReadStatus(ec, out _));
    }

    [Fact]
    public void DriverEntry_MountsWhenSingleZoneBitSetAndNoHidCandidates()
    {
        var ec = SupportedEc();
        using var entry = Entry(ec);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        var device = Assert.Single(devices);
        Assert.Equal(EcSingleZoneKeyboardDevice.KeyValue, device.Key.Value);
        Assert.Equal(EcSingleZoneKeyboardDevice.Id, device.DriverId);
        Assert.Contains("experimental", detail);
        Assert.Contains("无声明表纠偏", detail);
        device.Dispose();
    }

    [Fact]
    public void DriverEntry_SharesRegistersWithEcLogoButOnlyOneCanMount()
    {
        var ec = SupportedEc();
        ec.Registers[EcLogoProtocol.ProjectIdAddress] = EcLogoProtocol.ExpectedProjectId;
        ec.Registers[EcLogoProtocol.RegControl] = 0x81;
        // 0x78C 在 0x4D 时 bit0=0，EC Logo 会进入 0x766 bit2 排除分支。
        using var keyboardEntry = Entry(ec);
        using var logoEntry = new EcLogoDriverEntry(ec, TestLeaseProvider(), () => []);

        var keyboardDevices = new List<ILightingDevice>();
        Assert.True(keyboardEntry.TryOpen(Layout(), keyboardDevices, out _));
        Assert.Single(keyboardDevices);

        var logoDevices = new List<ILightingDevice>();
        Assert.False(logoEntry.TryOpen(Layout(), logoDevices, out _));
        Assert.Empty(logoDevices);
        keyboardDevices[0].Dispose();
    }

    [Fact]
    public void DriverEntry_RejectsWhenPerKeyHidPresent()
    {
        var ec = SupportedEc();
        using var entry = Entry(ec, hid: [TongfangTestData.Descriptor()]);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Empty(devices);
        Assert.Equal("", detail);
    }

    [Fact]
    public void DriverEntry_RejectsWhenFourZoneHidPresent()
    {
        var ec = SupportedEc();
        var fourZone = TongfangTestData.Descriptor(pid: 0xCE00, usagePage: 0xFF12, usage: 1, iface: 0, outLen: 65, featureLen: 9);
        using var entry = Entry(ec, hid: [fourZone]);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out _));
        Assert.Empty(devices);
    }

    [Fact]
    public void DriverEntry_RejectsWhenSupportBitClearOrReadFails()
    {
        var ec = SupportedEc();
        ec.Registers[Support] = 0x00; // bit2=0
        using (var entry = Entry(ec))
        {
            var devices = new List<ILightingDevice>();
            Assert.False(entry.TryOpen(Layout(), devices, out _));
            Assert.Empty(devices);
        }

        var failing = SupportedEc();
        failing.FailReadAddresses.Add(Support);
        using (var entry = Entry(failing))
        {
            var devices = new List<ILightingDevice>();
            Assert.False(entry.TryOpen(Layout(), devices, out _));
            Assert.Empty(devices);
        }

        var unreadable = SupportedEc();
        unreadable.FailReads = true;
        using (var entry = Entry(unreadable))
        {
            var devices = new List<ILightingDevice>();
            Assert.False(entry.TryOpen(Layout(), devices, out _));
            Assert.Empty(devices);
        }
    }

    [Fact]
    public void DriverEntry_LeaseContentionPreventsSecondDevice()
    {
        var ec = SupportedEc();
        var provider = TestLeaseProvider();
        using var first = new EcSingleZoneKeyboardDriverEntry(ec, provider, () => []);
        using var second = new EcSingleZoneKeyboardDriverEntry(ec, provider, () => []);
        var firstDevices = new List<ILightingDevice>();
        var secondDevices = new List<ILightingDevice>();

        Assert.True(first.TryOpen(Layout(), firstDevices, out _));
        Assert.False(second.TryOpen(Layout(), secondDevices, out _));
        Assert.Single(firstDevices);
        Assert.Empty(secondDevices);
        Assert.NotEmpty(second.LeaseWarning ?? "");
        firstDevices[0].Dispose();
    }

    [Fact]
    public void LeaseProvider_SupportsEcKeyboardKey()
    {
        var provider = TestLeaseProvider();
        var key = new DeviceKey(EcSingleZoneKeyboardDevice.KeyValue);
        var result = provider.TryAcquire(key, TimeSpan.FromMilliseconds(300));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Lease);
        Assert.Equal(key, result.Lease!.Key);
        result.Lease.Dispose();
    }

    private sealed class FakeEc : IEcByteAccess
    {
        public Dictionary<int, byte> Registers { get; } = new();
        public HashSet<int> FailReadAddresses { get; } = [];
        public List<(bool Write, int Address, byte Value)> Ops { get; } = [];
        public bool FailReads { get; set; }
        public bool FailWrites { get; set; }

        public bool TryReadByte(int address, out byte value)
        {
            if (FailReads || FailReadAddresses.Contains(address))
            {
                value = 0;
                return false;
            }
            value = Registers.TryGetValue(address, out byte current) ? current : (byte)0;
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
