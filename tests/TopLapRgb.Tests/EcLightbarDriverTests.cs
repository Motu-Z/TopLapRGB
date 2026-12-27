using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class EcLightbarDriverTests
{
    private const int SupportAc = EcLightbarProtocol.SupportAcAddress;
    private const int SupportDc = EcLightbarProtocol.SupportDcAddress;
    private const int AcControl = EcLightbarProtocol.AcControl;
    private const int AcRed = EcLightbarProtocol.AcRed;
    private const int AcGreen = EcLightbarProtocol.AcGreen;
    private const int AcBlue = EcLightbarProtocol.AcBlue;
    private const int DcControl = EcLightbarProtocol.DcControl;
    private const int DcRed = EcLightbarProtocol.DcRed;
    private const int DcGreen = EcLightbarProtocol.DcGreen;
    private const int DcBlue = EcLightbarProtocol.DcBlue;

    private static FakeEc SupportedEc()
    {
        var ec = new FakeEc();
        ec.Registers[SupportAc] = EcLightbarProtocol.SupportAcBit;
        ec.Registers[AcControl] = 0x16; // bit1/bit2/bit4 其它模式位
        ec.Registers[DcControl] = 0x42; // bit1/bit6 其它模式位
        return ec;
    }

    private static EcLightbarDevice CreateDevice(FakeEc ec) =>
        new(ec, new DeviceKey(EcLightbarDevice.KeyValue));

    private static NativeEffectRequest Effect(string effect, string color = "#FFFFFF", float brightness = 1f, bool enabled = true) =>
        new(effect, color, 0f, brightness, enabled);

    private static TongfangDeviceLeaseProvider TestLeaseProvider() =>
        new("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));

    private static KeyboardLayout Layout() => KeyboardLayout.CreateLinearZones("ec-lightbar-1", "LightBar (1)", 1);

    [Fact]
    public void Protocol_ScaleChannelMatchesReferenceFormula()
    {
        Assert.Equal(200, EcLightbarProtocol.ScaleChannel(255, 4));
        Assert.Equal(100, EcLightbarProtocol.ScaleChannel(255, 2));
        Assert.Equal(100, EcLightbarProtocol.ScaleChannel(128, 4));
        Assert.Equal(50, EcLightbarProtocol.ScaleChannel(128, 2));
        Assert.Equal(25, EcLightbarProtocol.ScaleChannel(128, 1));
        Assert.Equal(0, EcLightbarProtocol.ScaleChannel(0, 4));
    }

    [Fact]
    public void Device_Capabilities()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.Equal("ec:tongfang:lightbar", device.Key.Value);
        Assert.Equal("tongfang-ec-lightbar", device.DriverId);
        var caps = device.Capabilities;
        Assert.Equal(HwCapability.None, caps.Primary);
        Assert.Equal(1, caps.ZoneCount);
        Assert.Equal(DeviceFormFactor.LightBar, caps.FormFactor);
        Assert.True(caps.IsBuiltIn);
        Assert.False(caps.SupportsMask);
        Assert.Equal("EC Lightbar", caps.DefaultName);
        Assert.Equal(["static", "breathing", "color-cycle"], caps.SupportedEffects!);
        Assert.Equal(4, caps.BrightnessSteps);
        Assert.Equal(new EffectParamSupport("rgb", false, true, false), caps.EffectParams!["static"]);
        Assert.Equal(new EffectParamSupport("none", false, true, false), caps.EffectParams["color-cycle"]);
        Assert.Equal("混色", caps.NativeEffects!["color-cycle"]);
        Assert.Null(device.Firmware);
    }

    [Fact]
    public void DriverEntry_MountsWhen1893Bit6Set()
    {
        var ec = new FakeEc();
        ec.Registers[SupportAc] = EcLightbarProtocol.SupportAcBit;
        using var entry = new EcLightbarDriverEntry(ec, TestLeaseProvider(), () => []);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        var device = Assert.Single(devices);
        Assert.Equal(EcLightbarDevice.KeyValue, device.Key.Value);
        Assert.Equal(EcLightbarDevice.Id, device.DriverId);
        Assert.Contains("experimental", detail);
        device.Dispose();
    }

    [Fact]
    public void DriverEntry_MountsWhen1934Bit4Set()
    {
        var ec = new FakeEc();
        ec.Registers[SupportDc] = EcLightbarProtocol.SupportDcBit;
        using var entry = new EcLightbarDriverEntry(ec, TestLeaseProvider(), () => []);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Single(devices);
        Assert.Contains("experimental", detail);
        devices[0].Dispose();
    }

    [Fact]
    public void DriverEntry_DoesNotMountWhenUsb7001Present()
    {
        var ec = SupportedEc();
        var lightbar = TongfangTestData.Descriptor(pid: 0x7001, usagePage: 0xFF02, usage: 2, iface: 0, outLen: 65, featureLen: 9);
        using var entry = new EcLightbarDriverEntry(ec, TestLeaseProvider(), () => [lightbar]);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Empty(devices);
        Assert.Equal("", detail);
    }

    [Fact]
    public void DriverEntry_DoesNotMountWithoutSupportBits()
    {
        var ec = new FakeEc();
        using var entry = new EcLightbarDriverEntry(ec, TestLeaseProvider(), () => []);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out _));
        Assert.Empty(devices);
    }

    [Fact]
    public void DriverEntry_ReadFailureFailsClosed()
    {
        var ec = SupportedEc();
        ec.FailReads = true;
        using (var entry = new EcLightbarDriverEntry(ec, TestLeaseProvider(), () => []))
        {
            var devices = new List<ILightingDevice>();
            Assert.False(entry.TryOpen(Layout(), devices, out _));
            Assert.Empty(devices);
        }

        var partial = SupportedEc();
        partial.FailReadAddresses.Add(SupportDc);
        using (var entry = new EcLightbarDriverEntry(partial, TestLeaseProvider(), () => []))
        {
            var devices = new List<ILightingDevice>();
            Assert.False(entry.TryOpen(Layout(), devices, out _));
            Assert.Empty(devices);
        }
    }

    [Fact]
    public void DriverEntry_LeaseContentionBlocksSecondEntry()
    {
        var ec = SupportedEc();
        var provider = TestLeaseProvider();
        using var first = new EcLightbarDriverEntry(ec, provider, () => []);
        using var second = new EcLightbarDriverEntry(ec, provider, () => []);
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
    public void Device_StaticWritesControlsAndScaledRgbToAcAndDc()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FF8000", 1f)));

        // 效果位：(old & 0x72) | 0x01，保留 bit1/bit4/bit6 等非效果位。
        Assert.Equal((byte)0x13, ec.Registers[AcControl]);
        Assert.Equal((byte)0x43, ec.Registers[DcControl]);
        Assert.Equal((byte)200, ec.Registers[AcRed]);
        Assert.Equal((byte)100, ec.Registers[AcGreen]);
        Assert.Equal((byte)0, ec.Registers[AcBlue]);
        Assert.Equal((byte)200, ec.Registers[DcRed]);
        Assert.Equal((byte)100, ec.Registers[DcGreen]);
        Assert.Equal((byte)0, ec.Registers[DcBlue]);
    }

    [Fact]
    public void Device_BreathingAndColorCycleSetEffectBitsAndScaleBrightness()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(Effect("breathing", "#FFFFFF", 0.5f)));
        Assert.Equal((byte)0x1B, ec.Registers[AcControl]); // (0x16 & 0x72) | 0x09
        Assert.Equal((byte)0x4B, ec.Registers[DcControl]);
        Assert.Equal((byte)100, ec.Registers[AcRed]); // 255 * 100 / 255 * 2 * (2 / 4)
        Assert.Equal((byte)100, ec.Registers[DcGreen]);

        ec.Registers[AcControl] = 0x16;
        ec.Registers[DcControl] = 0x42;
        Assert.True(device.ApplyNativeEffect(Effect("color-cycle", "#FF8000", 1f)));
        Assert.Equal((byte)0x9B, ec.Registers[AcControl]); // (0x16 & 0x72) | 0x89
        Assert.Equal((byte)0xCB, ec.Registers[DcControl]);
        Assert.Equal((byte)200, ec.Registers[AcRed]);
        Assert.Equal((byte)100, ec.Registers[AcGreen]);
    }

    [Fact]
    public void Device_OffAndDisabledSetPowerOffPreservingOtherBits()
    {
        var ec = SupportedEc();
        ec.Registers[AcRed] = 77;
        ec.Registers[DcRed] = 88;
        using var device = CreateDevice(ec);
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(NativeEffectRequest.Off));
        Assert.Equal((byte)0x17, ec.Registers[AcControl]); // (0x16 & 0xFA) | 0x05
        Assert.Equal((byte)0x47, ec.Registers[DcControl]); // (0x42 & 0xFA) | 0x05
        Assert.Equal((byte)77, ec.Registers[AcRed]);
        Assert.Equal((byte)88, ec.Registers[DcRed]);

        ec.Registers[AcControl] = 0x16;
        ec.Registers[DcControl] = 0x42;
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FFFFFF", 1f, enabled: false)));
        Assert.Equal((byte)0x17, ec.Registers[AcControl]);
        Assert.Equal((byte)0x47, ec.Registers[DcControl]);

        ec.Registers[AcControl] = 0x16;
        ec.Registers[DcControl] = 0x42;
        Assert.True(device.ApplyNativeEffect(Effect("static", "#FFFFFF", 0f)));
        Assert.Equal((byte)0x17, ec.Registers[AcControl]);
        Assert.Equal((byte)0x47, ec.Registers[DcControl]);
    }

    [Fact]
    public void Device_TryReadStatusUsesPowerBitsAndHalvesRgb()
    {
        var ec = new FakeEc();
        ec.Registers[AcControl] = 0x01;
        ec.Registers[AcRed] = 200;
        ec.Registers[AcGreen] = 100;
        ec.Registers[AcBlue] = 50;

        Assert.True(EcLightbarDevice.TryReadStatus(ec, out EcLightbarStatus status));
        Assert.True(status.On);
        Assert.Equal(100, status.Red);
        Assert.Equal(50, status.Green);
        Assert.Equal(25, status.Blue);
        Assert.Equal(0x01, status.Control);

        ec.Registers[AcControl] = 0x05;
        Assert.True(EcLightbarDevice.TryReadStatus(ec, out status));
        Assert.False(status.On);

        ec.Registers[AcControl] = 0x00;
        Assert.True(EcLightbarDevice.TryReadStatus(ec, out status));
        Assert.False(status.On);

        ec.FailReads = true;
        Assert.False(EcLightbarDevice.TryReadStatus(ec, out _));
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
        Assert.False(device.ApplyNativeEffect(Effect("static", "#00FF00", 1f)));
        Assert.Equal(opsAfterFail, ec.Ops.Count);
        Assert.True(device.HandBackToFirmware());
        Assert.Equal(opsAfterFail, ec.Ops.Count);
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
