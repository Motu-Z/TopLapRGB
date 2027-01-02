using TopLapRgb.Core;
using TopLapRgb.Drivers.Langtu;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class LangtuDriverTests
{
    private static KeyboardLayout Layout() => KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("langtu-t98.json"));

    private static KeyOverrideStore NewOverrideStore() =>
        new(Path.Combine(Path.GetTempPath(), "toplaprgb-langtu-tests", Guid.NewGuid().ToString("N")));

    private static LangtuLightingDevice CreateDevice(FakeLangtuChannel channel, KeyboardLayout layout) =>
        new(new DeviceKey("hid:1A2C:8FFF:FF02:0"), channel, layout, 65, null, NewOverrideStore());

    private static int LedPosition(KeyboardLayout layout, string id) =>
        Array.FindIndex(layout.Leds, l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Layout_MapsAllKeysToProtocolIndices()
    {
        var layout = Layout();
        int[] map = LangtuKeyMap.ForLayout(layout);

        Assert.Equal(102, layout.Leds.Length);
        Assert.Equal(102, map.Length);
        Assert.DoesNotContain(map, i => i < 0);
        int[] expected = Enumerable.Range(0, 104).Where(i => i != 31 && i != 96).ToArray();
        Assert.Equal(expected, map.OrderBy(i => i).ToArray());
        Assert.Equal(15, map[LedPosition(layout, "Esc")]);
        Assert.Equal(94, map[LedPosition(layout, "Space")]);
        Assert.Equal(97, map[LedPosition(layout, "Fn")]);
        Assert.Equal(103, map[LedPosition(layout, "NumDot")]);
        Assert.Equal(0, map[LedPosition(layout, "Pause")]);
    }

    [Fact]
    public void Device_ExposesCapabilities()
    {
        using var device = CreateDevice(new FakeLangtuChannel(), Layout());

        Assert.Equal("hid:1A2C:8FFF:FF02:0", device.Key.Value);
        Assert.Equal(LangtuLightingDevice.Id, device.DriverId);
        Assert.Equal(HwCapability.PerKey, device.Capabilities.Primary);
        Assert.Equal(DeviceFormFactor.Keyboard, device.Capabilities.FormFactor);
        Assert.False(device.Capabilities.IsBuiltIn);
        Assert.False(device.Capabilities.SupportsFirmwareRead);
        Assert.False(device.Capabilities.SupportsFirmwarePersist);
        Assert.True(device.Capabilities.SupportsCalibration);
        Assert.True(device.Capabilities.SupportsMask);
        Assert.Equal("LANGTU Keyboard", device.Capabilities.DefaultName);
        var raw = Assert.IsAssignableFrom<IRawSlotTestable>(device);
        Assert.Equal(312, raw.RawFrameSize);
        Assert.Equal(3, raw.RawSlotStride);
        Assert.Equal(0, raw.RawFirstSlotOffset);
        var refMap = raw.GetReferenceKeyMap();
        Assert.Equal(102, refMap.Count);
        Assert.Equal(45, refMap["Esc"]);
        Assert.Equal(282, refMap["Space"]);
        Assert.Empty(raw.GetReferenceMirrorOffsets());
        using var named = new LangtuLightingDevice(new DeviceKey("hid:1A2C:8FFF:FF02:0"), new FakeLangtuChannel(), Layout(), 64, "T98 Keyboard", NewOverrideStore());
        Assert.Equal("T98 Keyboard", named.Capabilities.DefaultName);
        Assert.Null(device.Firmware);
        Assert.False(device.SaveStaticFrame(ReadOnlySpan<LinearRgba>.Empty, true));
    }

    [Fact]
    public void Device_TryWriteRawSlotFrame_WritesRawBlocksAndPadsTail()
    {
        var layout = Layout();
        var channel = new FakeLangtuChannel();
        using var device = CreateDevice(channel, layout);
        var raw = (IRawSlotTestable)device;
        var frame = new byte[raw.RawFrameSize];
        frame[0] = 10;
        frame[1] = 20;
        frame[2] = 30;
        frame[282] = 200;
        frame[283] = 100;
        frame[284] = 50;
        frame[309] = 1;
        frame[310] = 2;
        frame[311] = 3;

        Assert.True(device.TryWriteRawSlotFrame(frame));

        Assert.Equal(9, channel.Writes.Count);
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x55, 0xCC, 0x33, 0x07, 23, 0, 0, 0, 0 }, channel.Writes[0].Take(11).ToArray());
        Assert.Equal(0x0B, channel.Writes[1][5]);
        Assert.Equal(0x09, channel.Writes[2][5]);
        for (int block = 0; block < 6; block++)
        {
            byte[] report = channel.Writes[3 + block];
            Assert.Equal(65, report.Length);
            Assert.Equal((byte)(0xF0 + block), report[5]);
        }
        byte[] block0 = channel.Writes[3];
        Assert.Equal(10, block0[6]);
        Assert.Equal(20, block0[7]);
        Assert.Equal(30, block0[8]);
        Assert.All(block0.Skip(9).Take(54 - 3), b => Assert.Equal((byte)0, b));
        byte[] block5 = channel.Writes[8];
        Assert.Equal(200, block5[6 + 12]);
        Assert.Equal(100, block5[6 + 13]);
        Assert.Equal(50, block5[6 + 14]);
        Assert.Equal(1, block5[6 + 39]);
        Assert.Equal(2, block5[6 + 40]);
        Assert.Equal(3, block5[6 + 41]);
        Assert.All(block5.Skip(6 + 42), b => Assert.Equal((byte)0, b));

        Assert.False(device.SoftwareStreaming);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.Equal(9, channel.Writes.Count);

        Assert.False(device.TryWriteRawSlotFrame(new byte[raw.RawFrameSize - 1]));
        Assert.False(device.TryWriteRawSlotFrame(new byte[324]));
        Assert.Equal(9, channel.Writes.Count);
    }

    [Fact]
    public void Device_CalibrationSession_SweepsStrideThreeSlotsAndExports()
    {
        var layout = Layout();
        var channel = new FakeLangtuChannel();
        using var device = CreateDevice(channel, layout);
        var raw = (IRawSlotTestable)device;
        var session = new KeyCalibrationSession();

        var started = session.Start(KeyCalibrationMode.Check, raw, layout);
        Assert.Equal(KeyCalibrationPhase.ColorCheck, started.Phase);
        var sweep = session.TransitionToSweep(KeyCalibrationMode.Layout);
        Assert.Equal(KeyCalibrationPhase.Sweep, sweep.Phase);
        Assert.Equal(layout.Leds.Length, sweep.Total);
        Assert.Equal(45, sweep.CurrentOffset);
        Assert.Equal("Esc", sweep.CurrentKeyId);

        byte[] frame = session.BuildCurrentRawSweepFrame();
        Assert.Equal(312, frame.Length);
        Assert.Equal(255, frame[45]);
        Assert.Equal(0, frame[46]);
        Assert.Equal(0, frame[47]);
        Assert.Equal(255, frame.Sum(b => (int)b));
        Assert.True(device.TryWriteRawSlotFrame(frame));
        Assert.Equal(9, channel.Writes.Count);
        byte[] block0 = channel.Writes[3];
        Assert.Equal((byte)0xF0, block0[5]);
        Assert.Equal((byte)255, block0[6 + 45]);
        Assert.Equal((byte)0, block0[6 + 46]);

        var confirmed = session.ConfirmLayoutKey();
        Assert.Equal(45, confirmed.KeyOverrides!["Esc"]);
        var exported = session.ExportReportDetailed(new CalibrationDeviceContext("TestBoard", null, null, "1A2C:8FFF", "FF02", null), null);
        Assert.Contains("Esc = 45", exported.Markdown);
        Assert.Contains("\"layout_id\": \"langtu-t98\"", exported.LayoutPatchJson);
    }

    [Fact]
    public void Device_StreamingLifecycle_WritesModeSwitchAndSixBlocks()
    {
        var layout = Layout();
        var channel = new FakeLangtuChannel();
        using var device = CreateDevice(channel, layout);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.Equal(2, channel.Writes.Count);
        byte[] enter = channel.Writes[0];
        Assert.Equal(65, enter.Length);
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x55, 0xCC, 0x33, 0x07, 23, 0, 0, 0, 0 }, enter.Take(11).ToArray());
        Assert.All(enter.Skip(11), b => Assert.Equal((byte)0, b));
        byte[] confirm = channel.Writes[1];
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x55, 0xCC, 0x33, 0x0B, 0, 0 }, confirm.Take(8).ToArray());

        var frame = new LinearRgba[layout.Leds.Length];
        frame[LedPosition(layout, "Esc")] = new LinearRgba(1f, 0f, 0f, 1f);
        frame[LedPosition(layout, "NumDot")] = new LinearRgba(0f, 1f, 0f, 1f);
        Assert.True(device.SubmitFrame(frame));

        Assert.Equal(9, channel.Writes.Count);
        byte[] marker = channel.Writes[2];
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x55, 0xCC, 0x33, 0x09, 0x01 }, marker.Take(7).ToArray());
        for (int block = 0; block < 6; block++)
        {
            byte[] report = channel.Writes[3 + block];
            Assert.Equal(65, report.Length);
            Assert.Equal(0x00, report[0]);
            Assert.Equal(0xAA, report[1]);
            Assert.Equal(0x55, report[2]);
            Assert.Equal(0xCC, report[3]);
            Assert.Equal(0x33, report[4]);
            Assert.Equal((byte)(0xF0 + block), report[5]);
        }

        RgbColor red = new LinearRgba(1f, 0f, 0f, 1f).ToPwm();
        byte[] block0 = channel.Writes[3];
        Assert.Equal(red.R, block0[6 + 15 * 3]);
        Assert.Equal(red.G, block0[6 + 15 * 3 + 1]);
        Assert.Equal(red.B, block0[6 + 15 * 3 + 2]);
        Assert.Equal((byte)0, block0[6 + 15 * 3 - 1]);
        RgbColor green = new LinearRgba(0f, 1f, 0f, 1f).ToPwm();
        byte[] block5 = channel.Writes[8];
        Assert.Equal((byte)0, block5[6 + 13 * 3 - 1]);
        Assert.Equal(green.R, block5[6 + 13 * 3]);
        Assert.Equal(green.G, block5[6 + 13 * 3 + 1]);
        Assert.Equal(green.B, block5[6 + 13 * 3 + 2]);
    }

    [Fact]
    public void Device_RequiresStreamingBeforeSubmit()
    {
        var layout = Layout();
        var channel = new FakeLangtuChannel();
        using var device = CreateDevice(channel, layout);

        Assert.False(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));
        Assert.Empty(channel.Writes);

        Assert.True(device.BeginSoftwareStreaming());
        device.StopSoftwareStreaming();
        Assert.False(device.SoftwareStreaming);
        Assert.False(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));
    }

    [Fact]
    public void Device_FailsClosedWhenWriteFails()
    {
        var layout = Layout();
        var channel = new FakeLangtuChannel();
        using var device = CreateDevice(channel, layout);
        Assert.True(device.BeginSoftwareStreaming());
        channel.FailWrite = true;

        Assert.False(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));
        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);

        int writes = channel.Writes.Count;
        channel.FailWrite = false;
        Assert.False(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));
        Assert.False(device.BeginSoftwareStreaming());
        Assert.Equal(writes, channel.Writes.Count);
    }

    [Fact]
    public void Device_HandBackReloadsLightAndAllowsReenter()
    {
        var channel = new FakeLangtuChannel();
        using var device = CreateDevice(channel, Layout());
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(3, channel.Writes.Count);
        byte[] reload = channel.Writes[2];
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x55, 0xCC, 0x33, 0x08 }, reload.Take(6).ToArray());
        Assert.All(reload.Skip(6), b => Assert.Equal((byte)0, b));

        Assert.True(device.BeginSoftwareStreaming());
        Assert.Equal(5, channel.Writes.Count);
        Assert.Equal((byte)0x07, channel.Writes[3][5]);
        Assert.Equal((byte)0x0B, channel.Writes[4][5]);
    }

    [Fact]
    public void Device_HandBackFailsClosedWhenWriteFails()
    {
        var channel = new FakeLangtuChannel();
        using var device = CreateDevice(channel, Layout());
        Assert.True(device.BeginSoftwareStreaming());
        channel.FailWrite = true;

        Assert.False(device.HandBackToFirmware());
        Assert.True(device.Faulted);
        Assert.False(device.HandBackBestEffort());
    }

    [Fact]
    public void Device_DisposeClosesChannelAndRejectsFurtherUse()
    {
        var channel = new FakeLangtuChannel();
        var device = CreateDevice(channel, Layout());

        device.Dispose();

        Assert.True(channel.Disposed);
        Assert.False(device.BeginSoftwareStreaming());
        Assert.False(device.SubmitFrame(new[] { new LinearRgba(1f, 1f, 1f, 1f) }));
        Assert.Empty(channel.Writes);
    }

    [Fact]
    public void DriverEntry_OpensMatchingDescriptorsOnlyAndFiltersPaths()
    {
        var layout = Layout();
        var receiver = new HidDeviceDescriptor(0x1A2C, 0x8FFF, 0xFF02, 0x0002, 0, 65, 0, @"\\?\hid#vid_1a2c&pid_8fff&mi_00#a", 0);
        var wired = new HidDeviceDescriptor(0x1A2C, 0xA047, 0xFF02, 0x0002, 0, 65, 0, @"\\?\hid#vid_1a2c&pid_a047&mi_00#b", 0);
        var discovery = new HidDeviceDescriptor(0x1A2C, 0x8FFF, 0xFF01, 0xFF01, 3, 0, 3, @"\\?\hid#vid_1a2c&pid_8fff&mi_03#c", 0);
        var other = new HidDeviceDescriptor(0x046D, 0xC900, 0x0059, 0x0001, 0, 65, 0, @"\\?\hid#vid_046d&pid_c900&mi_00#d", 0);
        var opened = new List<HidDeviceDescriptor>();
        var lease = new FakeDeviceLeaseProvider();
        var entry = new LangtuDriverEntry(
            () => [discovery, receiver, other, wired],
            (descriptor, _) =>
            {
                opened.Add(descriptor);
                var key = new DeviceKey($"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}");
                return (new FakeLightingDevice(key: key.Value), "T98 测试打开");
            },
            lease);
        var devices = new List<ILightingDevice>();

        bool ok = entry.TryOpen(layout, devices, out string detail);

        Assert.True(ok);
        Assert.Equal([receiver, wired], opened);
        Assert.Equal(2, devices.Count);
        Assert.Contains("T98 测试打开", detail);
        Assert.Equal(LangtuLightingDevice.Id, entry.DriverId);
        Assert.Equal("langtu-t98", entry.DefaultLayoutId);
        Assert.True(entry.InterfacePathFilter(receiver.Path));
        Assert.True(entry.InterfacePathFilter(wired.Path));
        Assert.False(entry.InterfacePathFilter(other.Path));
        Assert.Equal(2, lease.AcquireCalls);
        Assert.Contains("hid:1A2C:8FFF:FF02:0", lease.AcquiredKeys);
        Assert.Contains("hid:1A2C:A047:FF02:0", lease.AcquiredKeys);
    }

    [Fact]
    public void DriverEntry_ReportsFailureDetailWhenNothingOpened()
    {
        var layout = Layout();
        var receiver = new HidDeviceDescriptor(0x1A2C, 0x8FFF, 0xFF02, 0x0002, 0, 65, 0, @"\\?\hid#vid_1a2c&pid_8fff&mi_00#a", 0);
        var entry = new LangtuDriverEntry(() => [receiver], (_, _) => (null, "T98 打开失败"), new FakeDeviceLeaseProvider());
        var devices = new List<ILightingDevice>();

        bool ok = entry.TryOpen(layout, devices, out string detail);

        Assert.False(ok);
        Assert.Empty(devices);
        Assert.Equal("T98 打开失败", detail);
    }

    [Fact]
    public void DriverEntry_LeaseBusy_FailsClosedWithoutOpening()
    {
        var receiver = new HidDeviceDescriptor(0x1A2C, 0x8FFF, 0xFF02, 0x0002, 0, 65, 0, @"\\?\hid#vid_1a2c&pid_8fff&mi_00#a", 0);
        var lease = new FakeDeviceLeaseProvider { Busy = true };
        int opened = 0;
        var entry = new LangtuDriverEntry(() => [receiver], (_, _) => { opened++; return (null, "打开"); }, lease);
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Equal(0, opened);
        Assert.Empty(devices);
        Assert.Contains("租约", detail);
    }

    [Fact]
    public void DriverEntry_LeaseReusedOnReopenAndReleasedOnDispose()
    {
        var receiver = new HidDeviceDescriptor(0x1A2C, 0x8FFF, 0xFF02, 0x0002, 0, 65, 0, @"\\?\hid#vid_1a2c&pid_8fff&mi_00#a", 0);
        var lease = new FakeDeviceLeaseProvider();
        var entry = new LangtuDriverEntry(
            () => [receiver],
            (descriptor, _) => (new FakeLightingDevice(key: $"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}"), "打开"),
            lease);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out _));
        Assert.True(entry.TryOpen(Layout(), devices, out _));
        Assert.Equal(2, devices.Count);
        Assert.Equal(1, lease.AcquireCalls);

        entry.Dispose();
        Assert.Equal(1, lease.Releases);
    }

    private sealed class FakeLangtuChannel : IHidChannel
    {
        public HidDeviceDescriptor Descriptor { get; } = new(
            0x1A2C, 0x8FFF, 0xFF02, 0x0002, 0, 65, 0, @"\\?\hid#vid_1a2c&pid_8fff&mi_00#test", 0);
        public bool IsOpen { get; private set; } = true;
        public int LastError => 0;
        public bool FailWrite { get; set; }
        public bool Disposed { get; private set; }
        public List<byte[]> Writes { get; } = [];

        public bool Open()
        {
            IsOpen = true;
            return true;
        }

        public bool SetFeature(byte[] report) => false;

        public bool GetFeature(byte[] report) => false;

        public bool Write(byte[] report)
        {
            Writes.Add((byte[])report.Clone());
            return !FailWrite;
        }

        public bool Read(byte[] report) => false;

        public void Dispose()
        {
            Disposed = true;
            IsOpen = false;
        }
    }
}
