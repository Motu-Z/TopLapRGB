using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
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

    private static FakeEc SupportedEc()
    {
        var ec = new FakeEc();
        ec.Registers[ProjectId] = EcLogoProtocol.ExpectedProjectId;
        ec.Registers[Control] = 0x81; // 支持位 + 亮度档 4
        ec.Registers[Mode] = 0xC0; // Mix 位 + 其它状态位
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

        Assert.Equal("ec:tongfang:mro57:logo", device.Key.Value);
        Assert.Equal(EcLogoDevice.Id, device.DriverId);
        var caps = device.Capabilities;
        Assert.Equal(HwCapability.None, caps.Primary);
        Assert.Equal(1, caps.ZoneCount);
        Assert.Equal(DeviceFormFactor.Logo, caps.FormFactor);
        Assert.True(caps.IsBuiltIn);
        Assert.False(caps.SupportsMask);
        Assert.Equal("EC Logo（X6 主板）", caps.DefaultName);
        Assert.NotNull(caps.SupportedEffects);
        Assert.Equal(["static", "breathing", "color-cycle"], caps.SupportedEffects);
        Assert.False(caps.SupportsCalibration);
        Assert.False(caps.SupportsFirmwareRead);
        Assert.False(caps.SupportsFirmwarePersist);
        Assert.Null(device.Firmware);
    }

    [Fact]
    public void Device_StreamsSingleColorThenRestoresBaseline()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.DoesNotContain(ec.Ops, op => op.Write);

        // R=255→50, G=128→25, B=0→0
        Assert.True(device.SubmitFrame([new LinearRgba(1f, 0.5f, 0f, 1f)]));
        Assert.Equal(0x40, ec.Registers[Mode]);
        Assert.Equal(0xA0, ec.Registers[Breathing]);
        Assert.Equal(50, ec.Registers[Red]);
        Assert.Equal(25, ec.Registers[Green]);
        Assert.Equal(0, ec.Registers[Blue]);
        Assert.Equal(0x81, ec.Registers[Control]);
        Assert.Equal(0x50, ec.Registers[Apply]);
        int writesAfterFirst = ec.Ops.Count(op => op.Write);
        Assert.Equal(7, writesAfterFirst);

        Assert.True(device.SubmitFrame([new LinearRgba(1f, 0.5f, 0f, 1f)]));
        Assert.Equal(writesAfterFirst, ec.Ops.Count(op => op.Write));

        // R=64→12，仅 R 与 apply 变化
        Assert.True(device.SubmitFrame([new LinearRgba(0.25f, 0.5f, 0f, 1f)]));
        Assert.Equal(12, ec.Registers[Red]);
        Assert.Equal(25, ec.Registers[Green]);
        Assert.Equal(writesAfterFirst + 2, ec.Ops.Count(op => op.Write));

        Assert.True(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(0xC0, ec.Registers[Mode]);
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
        Assert.True(device.SubmitFrame([new LinearRgba(1f, 0f, 0f, 1f)]));
        device.StopSoftwareStreaming();
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SubmitFrame([new LinearRgba(0f, 1f, 0f, 1f)]));
        Assert.True(device.HandBackToFirmware());

        Assert.Equal(0xC0, ec.Registers[Mode]);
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
        Assert.False(device.SubmitFrame([new LinearRgba(1f, 1f, 1f, 1f)]));
        Assert.Empty(ec.Ops);
    }

    [Fact]
    public void Device_WriteFailureFaultsAndBlocksLaterFrames()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        ec.FailWrites = true;
        Assert.False(device.SubmitFrame([new LinearRgba(1f, 0f, 0f, 1f)]));
        Assert.True(device.Faulted);
        ec.FailWrites = false;
        Assert.False(device.SubmitFrame([new LinearRgba(0f, 1f, 0f, 1f)]));

        Assert.True(device.HandBackToFirmware());
        Assert.Equal(0xC0, ec.Registers[Mode]);
        Assert.Equal(0x20, ec.Registers[Red]);
    }

    [Fact]
    public void Device_HandBackFailureKeepsBaselineForBestEffortRetry()
    {
        var ec = SupportedEc();
        using var device = CreateDevice(ec);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SubmitFrame([new LinearRgba(0f, 0f, 1f, 1f)]));
        ec.FailWrites = true;
        Assert.False(device.HandBackToFirmware());
        Assert.True(device.Faulted);
        ec.FailWrites = false;
        Assert.True(device.HandBackBestEffort());
        Assert.Equal(0xC0, ec.Registers[Mode]);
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
    public void DriverEntry_RequiresProjectIdAndSupportBit()
    {
        var ec = SupportedEc();
        using var entry = new EcLogoDriverEntry(ec, TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        ec.Registers[Control] = 0x80; // 无支持位
        Assert.False(entry.TryOpen(Layout(), devices, out string noSupport));
        Assert.Empty(devices);
        Assert.Equal("", noSupport);

        ec.Registers[Control] = 0x81;
        ec.Registers[ProjectId] = 0x19; // 非 X6 主板工程 ID
        Assert.False(entry.TryOpen(Layout(), devices, out string wrongProject));
        Assert.Empty(devices);
        Assert.Equal("", wrongProject);

        ec.Registers[ProjectId] = EcLogoProtocol.ExpectedProjectId;
        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Single(devices);
        Assert.Equal(EcLogoDevice.KeyValue, devices[0].Key.Value);
        Assert.Contains("X6", detail);
    }

    [Fact]
    public void DriverEntry_LeaseContentionPreventsSecondDevice()
    {
        var ec = SupportedEc();
        var provider = TestLeaseProvider();
        using var first = new EcLogoDriverEntry(ec, provider);
        using var second = new EcLogoDriverEntry(ec, provider);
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
        using var third = new EcLogoDriverEntry(ec, provider);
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

    private static KeyboardLayout Layout() =>
        KeyboardLayout.CreateLinearZones("ec-logo-1", "Logo", 1);

    private sealed class FakeEc : IEcByteAccess
    {
        public Dictionary<int, byte> Registers { get; } = new();
        public List<(bool Write, int Address, byte Value)> Ops { get; } = [];
        public bool FailReads { get; set; }
        public bool FailWrites { get; set; }

        public bool TryReadByte(int address, out byte value)
        {
            if (FailReads)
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
