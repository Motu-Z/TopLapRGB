using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;
using TopLapRgb.Platform.Windows.LampArray;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class LampArrayDriverTests
{
    private const byte AttributesId = 0x0A;
    private const byte MultiUpdateId = 0x0B;
    private const byte ControlId = 0x0C;

    private static readonly byte[] CustomDescriptor =
    [
        0x05, 0x59, 0x09, 0x01, 0xA1, 0x01,
        0x85, AttributesId, 0x09, 0x02, 0xA1, 0x02,
        0x75, 0x10, 0x95, 0x01, 0xB1, 0x03,
        0x75, 0x20, 0x95, 0x05, 0xB1, 0x03,
        0xC0,
        0x85, MultiUpdateId, 0x09, 0x50, 0xA1, 0x02,
        0x75, 0x08, 0x95, 0x01, 0xB1, 0x02,
        0x75, 0x08, 0x95, 0x01, 0xB1, 0x02,
        0x75, 0x10, 0x95, 0x08, 0xB1, 0x02,
        0x75, 0x08, 0x95, 0x20, 0xB1, 0x02,
        0xC0,
        0x85, ControlId, 0x09, 0x70, 0xA1, 0x02,
        0x75, 0x08, 0x95, 0x01, 0xB1, 0x02,
        0xC0,
        0xC0,
    ];

    private static HidDeviceDescriptor Descriptor() =>
        new(0x046D, 0xC900, 0x0059, 0x0001, 0, 0, 64, @"\\?\hid#vid_046d&pid_c900&mi_00#test", 0);

    private static LampArrayReportMap Map() => new(AttributesId, MultiUpdateId, ControlId, 23, 51, 2, 8);

    private static HidLampArrayDevice CreateDevice(FakeLampArrayChannel channel, int lampCount = 10) =>
        new(HidLampArrayDevice.FormatKey(Descriptor()), channel, Map(), new LampArrayAttributes(lampCount, 0, 0, 0, 1, 5000));

    [Fact]
    public void DescriptorParser_ResolvesCustomReportIdsLengthsAndSlots()
    {
        bool ok = LampArrayProtocol.TryParseDescriptor(CustomDescriptor, out LampArrayReportMap? map, out string error);

        Assert.True(ok, error);
        Assert.NotNull(map);
        Assert.Equal(AttributesId, map!.AttributesId);
        Assert.Equal(MultiUpdateId, map.MultiUpdateId);
        Assert.Equal(ControlId, map.ControlId);
        Assert.Equal(23, map.AttributesLength);
        Assert.Equal(51, map.MultiUpdateLength);
        Assert.Equal(2, map.ControlLength);
        Assert.Equal(8, map.MultiUpdateSlots);
    }

    [Fact]
    public void DescriptorParser_RejectsDescriptorWithoutControlReport()
    {
        byte[] incomplete = CustomDescriptor[..^10];
        bool ok = LampArrayProtocol.TryParseDescriptor(incomplete, out LampArrayReportMap? map, out string error);

        Assert.False(ok);
        Assert.Null(map);
        Assert.Contains("LampArrayControlReport", error);
    }

    [Fact]
    public void Device_ExposesStandardKeyAndCapabilities()
    {
        var channel = new FakeLampArrayChannel();
        using var device = CreateDevice(channel);

        Assert.Equal("hid:046D:C900:0059:0", device.Key.Value);
        Assert.Equal(HidLampArrayDevice.Id, device.DriverId);
        Assert.Equal(HwCapability.None, device.Capabilities.Primary);
        Assert.Equal(10, device.Capabilities.ZoneCount);
        Assert.Equal(DeviceFormFactor.LampArray, device.Capabilities.FormFactor);
        Assert.False(device.Capabilities.IsBuiltIn);
        Assert.False(device.Capabilities.SupportsMask);
        Assert.Equal("LampArray (10)", device.Capabilities.DefaultName);
        Assert.False(device.Capabilities.SupportsCalibration);
        Assert.False(device.Capabilities.SupportsFirmwareRead);
        Assert.False(device.Capabilities.SupportsFirmwarePersist);
        Assert.Null(device.Firmware);
        Assert.False(device.SaveStaticFrame(ReadOnlySpan<LinearRgba>.Empty, true));
    }

    [Fact]
    public void Device_StreamingLifecycleAndChunkedMultiUpdateReports()
    {
        var channel = new FakeLampArrayChannel();
        using var device = CreateDevice(channel);
        Assert.True(device.Capabilities.ZoneCount == 10);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.Single(channel.SetReports);
        Assert.Equal(new byte[] { ControlId, 0x00 }, channel.SetReports[0]);

        var frame = new LinearRgba[10];
        for (int i = 0; i < frame.Length; i++)
            if (i != 2) frame[i] = new LinearRgba(0.5f, 0.25f, 0.75f, 1f);
        Assert.True(device.SubmitFrame(frame));

        Assert.Equal(3, channel.SetReports.Count);
        byte[] first = channel.SetReports[1];
        Assert.Equal((byte)MultiUpdateId, first[0]);
        Assert.Equal((byte)8, first[1]);
        Assert.Equal((byte)0, first[2]);
        for (int j = 0; j < 8; j++)
        {
            Assert.Equal((byte)j, first[3 + 2 * j]);
            Assert.Equal((byte)0, first[3 + 2 * j + 1]);
        }
        var expected = new LinearRgba(0.5f, 0.25f, 0.75f, 1f).ToPwm();
        int colorBase = 3 + 2 * 8;
        for (int j = 0; j < 8; j++)
        {
            LinearRgba lampColor = j == 2 ? default : new LinearRgba(0.5f, 0.25f, 0.75f, 1f);
            RgbColor pwm = lampColor.ToPwm();
            Assert.Equal(pwm.R, first[colorBase + 4 * j]);
            Assert.Equal(pwm.G, first[colorBase + 4 * j + 1]);
            Assert.Equal(pwm.B, first[colorBase + 4 * j + 2]);
            Assert.Equal((byte)0xFF, first[colorBase + 4 * j + 3]);
        }

        byte[] second = channel.SetReports[2];
        Assert.Equal((byte)MultiUpdateId, second[0]);
        Assert.Equal((byte)2, second[1]);
        Assert.Equal((byte)0x01, second[2]);
        Assert.Equal((byte)8, second[3]);
        Assert.Equal((byte)0, second[4]);
        Assert.Equal((byte)9, second[5]);
        Assert.Equal((byte)0, second[6]);
        Assert.Equal((byte)0, second[3 + 2 * 2]);
        Assert.Equal(expected.R, second[colorBase]);
        Assert.Equal(expected.G, second[colorBase + 1]);
        Assert.Equal(expected.B, second[colorBase + 2]);
        Assert.Equal((byte)0xFF, second[colorBase + 3]);
        Assert.Equal(expected.R, second[colorBase + 4]);
        Assert.Equal(expected.G, second[colorBase + 5]);
        Assert.Equal(expected.B, second[colorBase + 6]);

        Assert.True(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(new byte[] { ControlId, 0x01 }, channel.SetReports[3]);
    }

    [Fact]
    public void Device_FailsClosedWhenFeatureReportFails()
    {
        var channel = new FakeLampArrayChannel();
        using var device = CreateDevice(channel);
        channel.FailSet = true;

        Assert.False(device.BeginSoftwareStreaming());
        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);
        channel.FailSet = false;
        Assert.False(device.BeginSoftwareStreaming());
        Assert.Single(channel.SetReports);

        var secondChannel = new FakeLampArrayChannel();
        using var second = CreateDevice(secondChannel);
        Assert.True(second.BeginSoftwareStreaming());
        secondChannel.FailSet = true;
        Assert.False(second.SubmitFrame(new[] { new LinearRgba(1f, 0f, 0f, 1f) }));
        Assert.True(second.Faulted);
        int reports = secondChannel.SetReports.Count;
        secondChannel.FailSet = false;
        Assert.False(second.SubmitFrame(new[] { new LinearRgba(1f, 0f, 0f, 1f) }));
        Assert.Equal(reports, secondChannel.SetReports.Count);
    }

    [Fact]
    public void Device_DisposeClosesChannelAndRejectsFurtherUse()
    {
        var channel = new FakeLampArrayChannel();
        var device = CreateDevice(channel);

        device.Dispose();

        Assert.True(channel.Disposed);
        Assert.False(device.BeginSoftwareStreaming());
        Assert.False(device.SubmitFrame(new[] { new LinearRgba(1f, 1f, 1f, 1f) }));
        Assert.Empty(channel.SetReports);
    }

    [Fact]
    public void DriverEntry_OpensOnlyLampArrayDescriptorsAndFiltersPaths()
    {
        var lampDescriptor = Descriptor();
        var keyboardDescriptor = new HidDeviceDescriptor(0x046D, 0xC900, 0x0006, 0x0001, 0, 0, 64, @"\\?\hid#vid_046d&pid_c900&mi_01#kbd", 0);
        var openedDescriptors = new List<HidDeviceDescriptor>();
        var entry = new LampArrayDriverEntry(
            () => [keyboardDescriptor, lampDescriptor],
            descriptor =>
            {
                openedDescriptors.Add(descriptor);
                return (new FakeLightingDevice(key: "hid:046D:C900:0059:0"), "LampArray 测试打开");
            });
        var devices = new List<ILightingDevice>();

        bool ok = entry.TryOpen(KeyboardLayout.CreateLinearZones("test", "Test", 1), devices, out string detail);

        Assert.True(ok);
        Assert.Single(devices);
        Assert.Single(openedDescriptors);
        Assert.Equal(lampDescriptor.Path, openedDescriptors[0].Path);
        Assert.Contains("LampArray 测试打开", detail);
        Assert.Equal(HidLampArrayDevice.Id, entry.DriverId);
        Assert.True(entry.InterfacePathFilter(@"\\?\hid#vid_046d&pid_c900&mi_00#other"));
        Assert.False(entry.InterfacePathFilter(@"\\?\hid#vid_1234&pid_5678&mi_00#other"));
    }

    [Fact]
    public void DriverEntry_ReportsFailureDetailWhenNothingOpened()
    {
        var entry = new LampArrayDriverEntry(
            () => [Descriptor()],
            _ => (null, "LampArray 打开失败"));
        var devices = new List<ILightingDevice>();

        bool ok = entry.TryOpen(KeyboardLayout.CreateLinearZones("test", "Test", 1), devices, out string detail);

        Assert.False(ok);
        Assert.Empty(devices);
        Assert.Equal("LampArray 打开失败", detail);
    }

    [Fact]
    public void LinearZoneLayout_AssignsOneZonePerLamp()
    {
        KeyboardLayout layout = KeyboardLayout.CreateLinearZones("lamp-array-4", "LampArray (4)", 4);

        Assert.Equal(4, layout.Leds.Length);
        Assert.Equal(4, layout.Zones.Length);
        Assert.Equal(4f, layout.Width);
        Assert.Equal(1f, layout.Height);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(i, layout.Leds[i].Index);
            Assert.Equal(i, layout.Leds[i].Zone);
            Assert.Equal($"L{i}", layout.Leds[i].Id);
            Assert.Equal(0, layout.Leds[i].Row);
            Assert.Equal(i, layout.Leds[i].Col);
            Assert.Equal(1, layout.Leds[i].Rows);
            Assert.Equal(4, layout.Leds[i].RowLen);
            Assert.Equal(i, layout.Zones[i].Id);
        }
    }

    private sealed class FakeLampArrayChannel : IHidChannel
    {
        public FakeLampArrayChannel()
        {
            var descriptor = Descriptor();
            Descriptor = descriptor;
        }

        public HidDeviceDescriptor Descriptor { get; }
        public bool IsOpen { get; private set; } = true;
        public int LastError => 0;
        public bool FailSet { get; set; }
        public bool Disposed { get; private set; }
        public List<byte[]> SetReports { get; } = [];

        public bool Open()
        {
            IsOpen = true;
            return true;
        }

        public bool SetFeature(byte[] report)
        {
            SetReports.Add((byte[])report.Clone());
            return !FailSet;
        }

        public bool GetFeature(byte[] report) => false;

        public bool Write(byte[] report) => true;

        public bool Read(byte[] report) => false;

        public void Dispose() => Disposed = true;
    }
}
