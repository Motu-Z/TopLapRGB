using TopLapRgb.Core;
using TopLapRgb.Drivers.Rk;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class RkDriverTests
{
    private const int ReportSize = 0x208;
    private const int HeaderSize = 8;
    private const int PlaneSize = 126;

    private static KeyboardLayout Layout() => KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("rk-r98-ansi.json"));

    private static RkLightingDevice CreateDevice(FakeRkChannel channel, KeyboardLayout layout) =>
        new(new DeviceKey("hid:258A:0143:FF00:0"), channel, layout, ReportSize, overrideStore: NewOverrideStore());

    private static KeyOverrideStore NewOverrideStore() =>
        new(Path.Combine(Path.GetTempPath(), "toplaprgb-rk-tests", Guid.NewGuid().ToString("N")));

    private static int LedPosition(KeyboardLayout layout, string id) =>
        Array.FindIndex(layout.Leds, l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Layout_MapsEveryKeyToUniqueLedSlot()
    {
        var layout = Layout();
        int[] map = RkKeyMap.ForLayout(layout);

        Assert.Equal(99, layout.Leds.Length);
        Assert.Equal(99, RkKeyMap.KeyIds.Count);
        Assert.Equal(99, map.Length);
        Assert.DoesNotContain(map, slot => slot < 0);
        Assert.Equal(99, map.Distinct().Count());
        Assert.All(map, slot => Assert.InRange(slot, 0, 112));
        Assert.Equal(0, map[LedPosition(layout, "Esc")]);
        Assert.Equal(1, map[LedPosition(layout, "Tilde")]);
        Assert.Equal(35, map[LedPosition(layout, "Space")]);
        Assert.Equal(59, map[LedPosition(layout, "Fn")]);
        Assert.Equal(78, map[LedPosition(layout, "Del")]);
        Assert.Equal(88, map[LedPosition(layout, "Up")]);
        Assert.Equal(102, map[LedPosition(layout, "PgUp")]);
        Assert.Equal(108, map[LedPosition(layout, "PgDn")]);
        Assert.Equal(109, map[LedPosition(layout, "NumMinus")]);
        Assert.Equal(110, map[LedPosition(layout, "NumPlus")]);
        Assert.Equal(112, map[LedPosition(layout, "NumEnter")]);
        Assert.Equal(83, map[LedPosition(layout, "Left")]);
        Assert.Equal(89, map[LedPosition(layout, "Down")]);
        Assert.Equal(95, map[LedPosition(layout, "Right")]);
    }

    [Fact]
    public void Layout_PreviewGeometryStaysInBounds()
    {
        var layout = Layout();
        Assert.Equal("rk-r98-ansi", layout.Id);
        Assert.True(layout.Height > 0.3f);
        foreach (var led in layout.Leds)
        {
            Assert.True(led.X - led.Width / 2f >= -0.000001f, $"{led.Id} 超出左边界");
            Assert.True(led.X + led.Width / 2f <= 1.000001f, $"{led.Id} 超出右边界");
            Assert.True(led.Y - led.Height / 2f >= -0.000001f, $"{led.Id} 超出上边界");
            Assert.True(led.Y + led.Height / 2f <= 1.000001f, $"{led.Id} 超出下边界");
        }
    }

    [Fact]
    public void Firmware_PresetIdsMatchBuiltInOrder()
    {
        var presets = RkBuiltInEffects.Presets;
        Assert.Equal(17, presets.Count);
        Assert.Equal("rk-1", presets[0].Id);
        Assert.Equal("常亮模式", presets[0].Name);
        Assert.Equal("雨中漫步", presets[4].Name);
        Assert.Equal("关闭", presets[^1].Name);
        Assert.True(RkBuiltInEffects.TryGetMode("rk-5", out byte mode));
        Assert.Equal(5, mode);
        Assert.Equal("rk-5", RkBuiltInEffects.PresetIdForMode(5));
        Assert.False(RkBuiltInEffects.TryGetMode("rk-17", out _));
    }

    [Fact]
    public void Firmware_SwitchPreset_WritesBuiltInModeAndUpdatesActivePreset()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        var firmware = device.Firmware!;

        Assert.Null(firmware.State.ActivePreset);
        Assert.True(firmware.SwitchPreset("rk-5", false));

        byte[] profile = channel.SetFeatures[^1].AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray();
        Assert.Equal(0x04, channel.SetFeatures[^1][1]);
        Assert.Equal(0, profile[RkProtocol.ProfileGaoshouOffset]);
        Assert.Equal(5, profile[RkProtocol.ProfileModeOffset]);
        Assert.Equal("rk-5", firmware.State.ActivePreset);
        Assert.False(firmware.SwitchPreset("rk-5", true));
        Assert.False(firmware.SwitchPreset("rk-999", false));
    }

    [Fact]
    public void Firmware_BeginSoftwareStreamingClearsBuiltInPreset()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        Assert.Null(device.Firmware!.State.ActivePreset);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.Null(device.Firmware.State.ActivePreset);
        Assert.True(device.HandBackToFirmware());
        Assert.Equal("rk-3", device.Firmware.State.ActivePreset);
    }

    [Fact]
    public void Firmware_StateReadDoesNotTouchHardware()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        var firmware = device.Firmware!;

        Assert.Null(firmware.State.CurrentParams);
        Assert.Empty(channel.SetFeatures);
        Assert.True(firmware.SwitchPreset("rk-3", false));
        int writes = channel.SetFeatures.Count;
        var state = firmware.State;
        Assert.Equal(100, state.CurrentParams!.Brightness);
        Assert.Equal(10, state.CurrentParams!.Speed);
        Assert.Equal(writes, channel.SetFeatures.Count);
    }

    [Fact]
    public void Firmware_Params_ReadsAndWritesBrightnessAndSpeed()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        var firmware = device.Firmware!;
        Assert.True(firmware.SwitchPreset("rk-3", false));

        var current = Assert.IsType<FirmwareEffectParams>(firmware.State.CurrentParams);
        Assert.Equal(100, current.Brightness);
        Assert.Equal(10, current.Speed);
        Assert.Null(current.Colors);

        Assert.True(firmware.ApplyPreset("rk-3", new FirmwareEffectParams(Brightness: 25), false));
        Assert.Equal(0x04, channel.SetFeatures[^1][1]);
        byte[] brightnessProfile = channel.SetFeatures[^1].AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray();
        Assert.Equal(1, brightnessProfile[RkProtocol.ModeBrightnessOffset(3)]);
        Assert.Equal(0x24, brightnessProfile[0x0B]);
        Assert.Equal(25, firmware.State.CurrentParams!.Brightness);

        Assert.True(firmware.ApplyPreset("rk-3", new FirmwareEffectParams(Speed: 8), false));
        byte[] speedProfile = channel.SetFeatures[^1].AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray();
        int speedOffset = RkProtocol.ModeSpeedOffset(3);
        Assert.Equal(3, speedProfile[speedOffset] >> 4);
        Assert.Equal(7, speedProfile[speedOffset] & 0x0F);
        Assert.Equal(8, firmware.State.CurrentParams!.Speed);
    }

    [Fact]
    public void Firmware_Params_RespectsPerModeCapabilities()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        var firmware = device.Firmware!;

        Assert.True(firmware.SwitchPreset("rk-1", false));
        var alwaysOn = Assert.IsType<FirmwareEffectParams>(firmware.State.CurrentParams);
        Assert.NotNull(alwaysOn.Brightness);
        Assert.Null(alwaysOn.Speed);
        Assert.NotNull(alwaysOn.Colors);
        Assert.False(alwaysOn.Mix);

        Assert.True(firmware.SwitchPreset("rk-3", false));
        var rainbow = Assert.IsType<FirmwareEffectParams>(firmware.State.CurrentParams);
        Assert.Null(rainbow.Colors);
        Assert.Null(rainbow.Mix);
        int tableWrites = channel.SetFeatures.Count(r => r[1] == RkProtocol.CmdSetLedRgbTab);
        Assert.True(firmware.ApplyPreset("rk-3", new FirmwareEffectParams(Colors: [new RgbColor(255, 255, 255)], Mix: true), false));
        Assert.Equal(tableWrites, channel.SetFeatures.Count(r => r[1] == RkProtocol.CmdSetLedRgbTab));

        Assert.True(firmware.SwitchPreset("rk-18", false));
        Assert.Null(firmware.State.CurrentParams);
    }

    [Fact]
    public void Firmware_Params_WritesColorTableAndMixFlag()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        var firmware = device.Firmware!;
        Assert.True(firmware.SwitchPreset("rk-5", false));

        var current = Assert.IsType<FirmwareEffectParams>(firmware.State.CurrentParams);
        Assert.NotNull(current.Colors);
        Assert.Equal(7, current.Colors!.Count);
        Assert.Equal(new RgbColor(255, 0, 0), current.Colors[0]);
        Assert.False(current.Mix);

        Assert.True(firmware.ApplyPreset("rk-5", new FirmwareEffectParams(Mix: true), false));
        byte[] mixProfile = channel.SetFeatures[^1].AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray();
        Assert.Equal(7, mixProfile[RkProtocol.ModeSpeedOffset(5)] & 0x0F);
        Assert.True(firmware.State.CurrentParams!.Mix);

        Assert.True(firmware.ApplyPreset("rk-5", new FirmwareEffectParams(Colors: [new RgbColor(0, 255, 0)]), false));
        Assert.False(firmware.State.CurrentParams!.Mix);
        byte[] colorProfile = channel.SetFeatures.Last(r => r[1] == RkProtocol.CmdSetLedProfile)
            .AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray();
        Assert.Equal(0, colorProfile[RkProtocol.ModeSpeedOffset(5)] & 0x0F);

        var tablePackets = channel.SetFeatures.Where(r => r[1] == RkProtocol.CmdSetLedRgbTab).ToArray();
        Assert.NotEmpty(tablePackets);
        byte[] firstTable = tablePackets[0].AsSpan(HeaderSize, RkProtocol.ReportSize - HeaderSize).ToArray();
        Assert.Equal(2, tablePackets[0][4]);
        int mode1Entry = RkProtocol.ColorTableEntryBytes;
        Assert.Equal(0xFF, firstTable[mode1Entry + 1]);
        int mode5Entry = 5 * RkProtocol.ColorTableEntryBytes;
        Assert.Equal(0xFF, firstTable[mode5Entry]);
        Assert.Equal(0x00, firstTable[mode5Entry + 1]);
        Assert.Equal(0x00, firstTable[mode5Entry + 2]);
    }

    [Fact]
    public void Device_ExposesCapabilities()
    {
        using var device = CreateDevice(new FakeRkChannel(), Layout());

        Assert.Equal("hid:258A:0143:FF00:0", device.Key.Value);
        Assert.Equal(RkLightingDevice.Id, device.DriverId);
        Assert.Equal(HwCapability.PerKey, device.Capabilities.Primary);
        Assert.Equal(DeviceFormFactor.Keyboard, device.Capabilities.FormFactor);
        Assert.False(device.Capabilities.IsBuiltIn);
        Assert.False(device.Capabilities.SupportsFirmwareRead);
        Assert.False(device.Capabilities.SupportsFirmwarePersist);
        Assert.True(device.Capabilities.SupportsCalibration);
        Assert.True(device.Capabilities.SupportsMask);
        Assert.Null(device.Capabilities.MaxFps);
        Assert.Equal("RK R98 Keyboard", device.Capabilities.DefaultName);
        using var named = new RkLightingDevice(new DeviceKey("hid:258A:0143:FF00:0"), new FakeRkChannel(), Layout(), ReportSize, "R98 RGB Keyboard");
        Assert.Equal("R98 RGB Keyboard", named.Capabilities.DefaultName);
        Assert.NotNull(device.Firmware);
        Assert.True(device.Firmware!.State.Supported);
        Assert.Equal(RkBuiltInEffects.Presets.Count, device.Firmware.State.Presets.Count);
        Assert.False(device.Firmware.State.CanWritePersist);
        Assert.False(device.SaveStaticFrame(ReadOnlySpan<LinearRgba>.Empty, true));
    }

    [Fact]
    public void Device_StreamingLifecycle_ProbesReportIdSwitchesModeAndWritesColors()
    {
        var layout = Layout();
        var channel = new FakeRkChannel { ReportId = 0x05 };
        using var device = CreateDevice(channel, layout);

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);

        // 0x00..0x05 依次探测 GetLED，后接一次 SetLED 切换自定义逐键模式。
        Assert.Equal(7, channel.SetFeatures.Count);
        for (int i = 0; i < 6; i++)
        {
            byte[] probe = channel.SetFeatures[i];
            Assert.Equal(ReportSize, probe.Length);
            Assert.Equal((byte)i, probe[0]);
            Assert.Equal(0x84, probe[1]);
            Assert.Equal(0, probe[2]);
            Assert.Equal(1, probe[4]);
            Assert.Equal(0x80, probe[6]);
            Assert.Equal(0, probe[7]);
        }

        byte[] modeReport = channel.SetFeatures[6];
        Assert.Equal(0x05, modeReport[0]);
        Assert.Equal(0x04, modeReport[1]);
        Assert.Equal(0, modeReport[2]);
        Assert.Equal(1, modeReport[4]);
        Assert.Equal(0x80, modeReport[6]);
        Assert.Equal(0, modeReport[7]);
        byte[] writtenProfile = modeReport.AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray();
        Assert.Equal(1, writtenProfile[RkProtocol.ProfileGaoshouOffset]);
        Assert.Equal(RkProtocol.GaoshouModeCode, writtenProfile[RkProtocol.ProfileModeOffset]);
        Assert.Equal(0x5A, writtenProfile[0x7E]);
        Assert.Equal(0xA5, writtenProfile[0x7F]);

        var frame = new LinearRgba[layout.Leds.Length];
        frame[LedPosition(layout, "Esc")] = new LinearRgba(1f, 0f, 0f, 1f);
        frame[LedPosition(layout, "NumDot")] = new LinearRgba(0f, 1f, 0f, 1f);
        Assert.True(device.SubmitFrame(frame));

        Assert.Equal(8, channel.SetFeatures.Count);
        byte[] frameReport = channel.SetFeatures[7];
        Assert.Equal(0x05, frameReport[0]);
        Assert.Equal(0x06, frameReport[1]);
        Assert.Equal(0, frameReport[2]);
        Assert.Equal(1, frameReport[4]);
        Assert.Equal(0, frameReport[5]);
        Assert.Equal(0x7A, frameReport[6]);
        Assert.Equal(0x01, frameReport[7]);

        byte[] payload = frameReport.AsSpan(HeaderSize, RkProtocol.GameColorPayloadSize).ToArray();
        RgbColor red = new LinearRgba(1f, 0f, 0f, 1f).ToPwm();
        RgbColor green = new LinearRgba(0f, 1f, 0f, 1f).ToPwm();
        int redPlane = RkProtocol.ColorPlaneRed * PlaneSize;
        int greenPlane = RkProtocol.ColorPlaneGreen * PlaneSize;
        int bluePlane = RkProtocol.ColorPlaneBlue * PlaneSize;
        Assert.Equal(red.R, payload[redPlane + 0]);
        Assert.Equal(0, payload[greenPlane + 0]);
        Assert.Equal(green.G, payload[greenPlane + 107]);
        Assert.Equal(0, payload[redPlane + 107]);
        Assert.Equal(0, payload[bluePlane + 0]);
        Assert.Equal(0, payload[bluePlane + 107]);
    }

    [Fact]
    public void Device_HandBackRestoresProfileSnapshot()
    {
        var channel = new FakeRkChannel();
        byte[] original = channel.Profile.ToArray();
        using var device = CreateDevice(channel, Layout());

        Assert.True(device.BeginSoftwareStreaming());
        Assert.NotEqual(original, channel.SetFeatures[^1].AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray());
        Assert.True(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);

        byte[] restore = channel.SetFeatures.Last(r => r[1] == 0x04);
        Assert.Equal(0x04, restore[1]);
        Assert.Equal(original, restore.AsSpan(HeaderSize, RkProtocol.LedProfileSize).ToArray());
        // 交还后按 0x84 回读配置块校验。
        Assert.Contains(channel.SetFeatures, r => r[1] == 0x84);
        Assert.False(device.SubmitFrame(new LinearRgba[0]));
        Assert.True(device.HandBackToFirmware());
    }

    [Fact]
    public void Device_HandBackFailsClosedWhenReadbackDiffers()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        Assert.True(device.BeginSoftwareStreaming());
        // 交还后回读到与快照不同的配置块：fail-closed 报错，保持可重试状态。
        channel.Profile[10] = 9;
        Assert.False(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);
        Assert.False(device.Faulted);

        channel.Profile[10] = 3;
        Assert.True(device.HandBackToFirmware());
    }

    [Fact]
    public void Device_InvalidProfileSignature_SkipsModeWrite()
    {
        var channel = new FakeRkChannel();
        channel.Profile[0x7E] = 0x00;
        channel.Profile[0x7F] = 0x00;
        using var device = CreateDevice(channel, Layout());

        Assert.True(device.BeginSoftwareStreaming());
        Assert.All(channel.SetFeatures, report => Assert.Equal(0x84, report[1]));
        Assert.True(device.HandBackToFirmware());
        Assert.All(channel.SetFeatures, report => Assert.Equal(0x84, report[1]));
    }

    [Fact]
    public void Device_HandshakeFailure_MarksFaulted()
    {
        var channel = new FakeRkChannel { ReportId = 0x7E };
        using var device = CreateDevice(channel, Layout());

        Assert.False(device.BeginSoftwareStreaming());
        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);
        Assert.False(device.SubmitFrame(new LinearRgba[0]));
    }

    [Fact]
    public void Device_WriteFailure_MarksFaulted()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        Assert.True(device.BeginSoftwareStreaming());
        channel.FailSetFeature = true;

        Assert.False(device.SubmitFrame(new LinearRgba[0]));
        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);
    }

    [Fact]
    public void DriverEntry_SelectsControlInterfaceAndFiltersPath()
    {
        var matched = new HidDeviceDescriptor(0x258A, 0x0143, 0xFF00, 0x0001, 0, 0, ReportSize, "p1");
        var wrongLength = new HidDeviceDescriptor(0x258A, 0x0143, 0xFF00, 0x0001, 0, 0, 64, "p2");
        var wrongPid = new HidDeviceDescriptor(0x258A, 0x0144, 0xFF00, 0x0001, 0, 0, ReportSize, "p3");
        Assert.True(RkIds.Matches(matched));
        Assert.False(RkIds.Matches(wrongLength));
        Assert.False(RkIds.Matches(wrongPid));

        int opened = 0;
        var entry = new RkDriverEntry(() => [matched, wrongLength, wrongPid], (descriptor, layout) =>
        {
            opened++;
            return (null, $"opened:{descriptor.Path}");
        }, new FakeDeviceLeaseProvider());
        Assert.Equal(RkDriverEntry.LayoutId, entry.DefaultLayoutId);
        Assert.Equal(RkLightingDevice.Id, entry.DriverId);
        var devices = new List<ILightingDevice>();
        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Equal(1, opened);
        Assert.Equal("opened:p1", detail);
        Assert.Empty(devices);

        Assert.True(entry.InterfacePathFilter(@"\\?\hid#vid_258a&pid_0143&mi_01#7&abc"));
        Assert.False(entry.InterfacePathFilter(@"\\?\hid#vid_258a&pid_9999#7&abc"));
        Assert.False(entry.InterfacePathFilter(""));
    }

    [Fact]
    public void WirelessProtocol_BuildsRequestAndDataFrames()
    {
        byte[] frame = new byte[RkWirelessProtocol.PacketSize];
        RkWirelessProtocol.FillRequest(frame, RkWirelessProtocol.CmdGetPsd, RkWirelessProtocol.PsdRequestLength);
        Assert.Equal([0x13, 0x05, 0x01, 0x00, 0x06], frame[..5]);
        Assert.Equal(0x1F, frame[RkWirelessProtocol.ChecksumOffset]);
        RkWirelessProtocol.FillRequest(frame, RkWirelessProtocol.CmdGetLedProfile, RkWirelessProtocol.LedProfileRequestLength);
        Assert.Equal([0x13, 0x44, 0x01, 0x00, 0x00], frame[..5]);
        Assert.Equal(0x58, frame[RkWirelessProtocol.ChecksumOffset]);

        byte[] payload = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14];
        RkWirelessProtocol.FillDataPacket(frame, RkWirelessProtocol.CmdSetGameColors, 0, 27, 3, payload);
        Assert.Equal(RkWirelessProtocol.FrameStart, frame[0]);
        Assert.Equal(RkWirelessProtocol.CmdSetGameColors, frame[1]);
        Assert.Equal(27, frame[2]);
        Assert.Equal(3, frame[3]);
        Assert.Equal(14, frame[4]);
        Assert.Equal(payload, frame.AsSpan(RkWirelessProtocol.HeaderSize, 14).ToArray());
        Assert.Equal(RkWirelessProtocol.Checksum(frame), frame[RkWirelessProtocol.ChecksumOffset]);
    }

    [Fact]
    public void WirelessDevice_BeginSwitchesCustomModeAndSubmitWritesColors()
    {
        var layout = Layout();
        var channel = new FakeRkWirelessChannel();
        using var device = RkLightingDevice.CreateWireless(new DeviceKey("hid:3554:FA09:FF02:1"), channel, layout, "RK R98 Wireless");

        Assert.Equal(4, device.Capabilities.MaxFps);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.Equal(RkWirelessProtocol.CmdGetPsd, channel.Writes[0][1]);
        Assert.Equal(RkWirelessProtocol.CmdGetLedProfile, channel.Writes[1][1]);

        byte[][] ledFrames = channel.Writes.Where(f => f[1] == RkWirelessProtocol.CmdSetLedProfile).ToArray();
        Assert.Equal(10, ledFrames.Length);
        Assert.All(ledFrames, frame =>
        {
            Assert.Equal(RkWirelessProtocol.FrameStart, frame[0]);
            Assert.Equal(10, frame[2]);
            Assert.Equal(RkWirelessProtocol.Checksum(frame), frame[RkWirelessProtocol.ChecksumOffset]);
        });
        byte[] written = CollectPayload(channel.Writes, RkWirelessProtocol.CmdSetLedProfile);
        Assert.Equal(RkProtocol.LedProfileSize, written.Length);
        Assert.Equal(1, written[RkProtocol.ProfileGaoshouOffset]);
        Assert.Equal(0, written[RkProtocol.ProfileModeOffset]);
        Assert.Equal(0x5A, written[0x7E]);
        Assert.Equal(0xA5, written[0x7F]);

        var frame = new LinearRgba[layout.Leds.Length];
        frame[LedPosition(layout, "Esc")] = new LinearRgba(1f, 0f, 0f, 1f);
        frame[LedPosition(layout, "NumDot")] = new LinearRgba(0f, 1f, 0f, 1f);
        Assert.True(device.SubmitFrame(frame));

        byte[][] gameFrames = channel.Writes.Where(f => f[1] == RkWirelessProtocol.CmdSetGameColors).ToArray();
        Assert.Equal(27, gameFrames.Length);
        Assert.All(gameFrames, f => Assert.Equal(0, f[4] & 0xF0));
        byte[] payload = CollectPayload(channel.Writes, RkWirelessProtocol.CmdSetGameColors);
        Assert.Equal(RkProtocol.GameColorPayloadSize, payload.Length);
        RgbColor red = new LinearRgba(1f, 0f, 0f, 1f).ToPwm();
        RgbColor green = new LinearRgba(0f, 1f, 0f, 1f).ToPwm();
        int redPlane = RkProtocol.ColorPlaneRed * PlaneSize;
        int greenPlane = RkProtocol.ColorPlaneGreen * PlaneSize;
        int bluePlane = RkProtocol.ColorPlaneBlue * PlaneSize;
        Assert.Equal(red.R, payload[redPlane + 0]);
        Assert.Equal(0, payload[greenPlane + 0]);
        Assert.Equal(green.G, payload[greenPlane + 107]);
        Assert.Equal(0, payload[redPlane + 107]);
        Assert.Equal(0, payload[bluePlane + 0]);
        Assert.Equal(0, payload[bluePlane + 107]);
    }

    [Fact]
    public void WirelessDevice_HandBackRestoresProfileSnapshot()
    {
        var channel = new FakeRkWirelessChannel();
        byte[] original = channel.Profile.ToArray();
        using var device = RkLightingDevice.CreateWireless(new DeviceKey("hid:3554:FA09:FF02:1"), channel, Layout());

        Assert.True(device.BeginSoftwareStreaming());
        byte[] modified = CollectPayload(channel.Writes, RkWirelessProtocol.CmdSetLedProfile);
        Assert.NotEqual(original, modified);
        Assert.True(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);

        byte[][] restoreFrames = channel.Writes.Where(f => f[1] == RkWirelessProtocol.CmdSetLedProfile).Skip(10).ToArray();
        Assert.Equal(10, restoreFrames.Length);
        Assert.Equal(original, CollectPayload(restoreFrames));
        // 交还后回读配置块：初始化一次 + 校验一次。
        Assert.Equal(2, channel.Writes.Count(f => f[1] == RkWirelessProtocol.CmdGetLedProfile));
        Assert.False(device.SubmitFrame(new LinearRgba[0]));
        Assert.True(device.HandBackToFirmware());
    }

    [Fact]
    public void WirelessDevice_HandBackFailsClosedWhenReadbackDiffers()
    {
        var channel = new FakeRkWirelessChannel();
        using var device = RkLightingDevice.CreateWireless(new DeviceKey("hid:3554:FA09:FF02:1"), channel, Layout());
        Assert.True(device.BeginSoftwareStreaming());

        channel.Profile[10] = 9;
        Assert.False(device.HandBackToFirmware());
        Assert.False(device.Faulted);

        channel.Profile[10] = 3;
        Assert.True(device.HandBackToFirmware());
    }

    [Fact]
    public void WirelessDevice_DroppedAckRetriesPacketAndRecovers()
    {
        var layout = Layout();
        var channel = new FakeRkWirelessChannel();
        channel.DropAckOnce.Add((RkWirelessProtocol.CmdSetGameColors, 3));
        using var device = RkLightingDevice.CreateWireless(new DeviceKey("hid:3554:FA09:FF02:1"), channel, layout);

        Assert.True(device.BeginSoftwareStreaming());
        var frame = new LinearRgba[layout.Leds.Length];
        frame[LedPosition(layout, "Esc")] = new LinearRgba(1f, 0f, 0f, 1f);
        Assert.True(device.SubmitFrame(frame));

        byte[][] gameFrames = channel.Writes.Where(f => f[1] == RkWirelessProtocol.CmdSetGameColors).ToArray();
        Assert.Equal(28, gameFrames.Length);
        Assert.Equal(2, gameFrames.Count(f => f[3] == 3));
        Assert.Equal(RkProtocol.GameColorPayloadSize, CollectPayload(channel.Writes, RkWirelessProtocol.CmdSetGameColors).Length);
    }

    [Fact]
    public void WirelessDevice_RejectsNonR98Psd()
    {
        var channel = new FakeRkWirelessChannel { Psd = [0x03, 0x00, 0x00, 0x00, 0x00, 0x54] };
        using var device = RkLightingDevice.CreateWireless(new DeviceKey("hid:3554:FA09:FF02:1"), channel, Layout());

        Assert.False(device.BeginSoftwareStreaming());
        Assert.True(device.Faulted);
        Assert.Single(channel.Writes);
        Assert.Equal(RkWirelessProtocol.CmdGetPsd, channel.Writes[0][1]);
    }

    [Fact]
    public void WirelessDevice_RejectedAck_MarksFaulted()
    {
        var channel = new FakeRkWirelessChannel { RejectWrites = true };
        using var device = RkLightingDevice.CreateWireless(new DeviceKey("hid:3554:FA09:FF02:1"), channel, Layout());

        Assert.False(device.BeginSoftwareStreaming());
        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);
    }

    [Fact]
    public void DriverEntry_OpenWirelessUsesProductionLimits()
    {
        var channel = new FakeRkWirelessChannel();
        var (device, detail) = RkDriverEntry.OpenWireless(channel.Descriptor, Layout(), _ => channel);

        Assert.NotNull(device);
        using var owned = device!;
        Assert.Equal(4, owned.Capabilities.MaxFps);
        Assert.Contains("RK R98 无线", detail);
    }

    [Fact]
    public void DriverEntry_MatchesWirelessInterfaceAndFiltersPath()
    {
        var wireless = new HidDeviceDescriptor(0x3554, 0xFA09, 0xFF02, 0x0002, 1, 20, 0, "p-wireless");
        var wrongUsage = new HidDeviceDescriptor(0x3554, 0xFA09, 0xFF02, 0x0001, 1, 20, 0, "p-usage");
        var wrongLength = new HidDeviceDescriptor(0x3554, 0xFA09, 0xFF02, 0x0002, 1, 16, 0, "p-length");
        var wrongPage = new HidDeviceDescriptor(0x3554, 0xFA09, 0xFF04, 0x0002, 1, 20, 0, "p-page");
        Assert.True(RkIds.MatchesWireless(wireless));
        Assert.False(RkIds.MatchesWireless(wrongUsage));
        Assert.False(RkIds.MatchesWireless(wrongLength));
        Assert.False(RkIds.MatchesWireless(wrongPage));

        var matched = new HidDeviceDescriptor(0x258A, 0x0143, 0xFF00, 0x0001, 0, 0, ReportSize, "p1");
        int opened = 0;
        var entry = new RkDriverEntry(() => [matched, wireless], (descriptor, layout) =>
        {
            opened++;
            return (null, $"opened:{descriptor.Path}");
        }, new FakeDeviceLeaseProvider());
        var devices = new List<ILightingDevice>();
        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Equal(2, opened);
        Assert.Equal("opened:p1；opened:p-wireless", detail);
        Assert.True(entry.InterfacePathFilter(@"\\?\hid#vid_3554&pid_fa09&mi_01&col01#7&abc"));
        Assert.False(entry.InterfacePathFilter(@"\\?\hid#vid_3554&pid_fa09&mi_01&col01#7&abc".Replace("fa09", "9999")));
    }

    [Fact]
    public void Device_TryWriteRawSlotFrame_TranslatesToColorPlanes()
    {
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, Layout());
        var raw = (IRawSlotTestable)device;
        Assert.Equal(RkProtocol.GameColorPayloadSize, raw.RawFrameSize);
        Assert.Equal(3, raw.RawSlotStride);
        Assert.Equal(0, raw.RawFirstSlotOffset);
        Assert.Empty(raw.GetReferenceMirrorOffsets());
        Assert.Equal(0, raw.GetReferenceKeyMap()["Esc"]);

        byte[] frame = new byte[raw.RawFrameSize];
        frame[0] = 10;
        frame[1] = 20;
        frame[2] = 30;
        frame[112 * 3] = 200;
        frame[112 * 3 + 1] = 100;
        frame[112 * 3 + 2] = 50;
        Assert.True(raw.TryWriteRawSlotFrame(frame));

        byte[] payload = channel.SetFeatures[^1].AsSpan(HeaderSize, RkProtocol.GameColorPayloadSize).ToArray();
        Assert.Equal(0x06, channel.SetFeatures[^1][1]);
        Assert.Equal(10, payload[RkProtocol.ColorPlaneRed * PlaneSize + 0]);
        Assert.Equal(20, payload[RkProtocol.ColorPlaneGreen * PlaneSize + 0]);
        Assert.Equal(30, payload[RkProtocol.ColorPlaneBlue * PlaneSize + 0]);
        Assert.Equal(200, payload[RkProtocol.ColorPlaneRed * PlaneSize + 112]);
        Assert.Equal(100, payload[RkProtocol.ColorPlaneGreen * PlaneSize + 112]);
        Assert.Equal(50, payload[RkProtocol.ColorPlaneBlue * PlaneSize + 112]);

        int writes = channel.SetFeatures.Count;
        Assert.False(raw.TryWriteRawSlotFrame(new byte[raw.RawFrameSize - 1]));
        Assert.False(raw.TryWriteRawSlotFrame(new byte[raw.RawFrameSize + 3]));
        Assert.Equal(writes, channel.SetFeatures.Count);
    }

    [Fact]
    public void WirelessDevice_TryWriteRawSlotFrame_SendsAckedColorPackets()
    {
        var channel = new FakeRkWirelessChannel();
        using var device = RkLightingDevice.CreateWireless(new DeviceKey("hid:3554:FA09:FF02:1"), channel, Layout());
        var raw = (IRawSlotTestable)device;

        byte[] frame = new byte[raw.RawFrameSize];
        frame[0] = 1;
        frame[1] = 2;
        frame[2] = 3;
        Assert.True(raw.TryWriteRawSlotFrame(frame));
        Assert.Equal(RkProtocol.GameColorPayloadSize, CollectPayload(channel.Writes, RkWirelessProtocol.CmdSetGameColors).Length);
    }

    [Fact]
    public void Device_ApplyKeyOverrides_FiltersInvalidOffsetsAndRetargetsFrames()
    {
        var layout = Layout();
        var channel = new FakeRkChannel();
        using var device = CreateDevice(channel, layout);
        Assert.Equal(0, device.GetKeyMapForLayout(layout)["Esc"]);
        Assert.Equal(3, device.GetKeyMapForLayout(layout)["Tilde"]);

        device.ApplyKeyOverrides(new Dictionary<string, int>
        {
            ["Esc"] = 125 * 3,
            ["Tilde"] = 125 * 3 + 1,
            ["Space"] = 378,
            ["Fn"] = -3,
        });
        var map = device.GetKeyMapForLayout(layout);
        Assert.Equal(375, map["Esc"]);
        Assert.Equal(3, map["Tilde"]);
        Assert.Equal(35 * 3, map["Space"]);
        Assert.Equal(59 * 3, map["Fn"]);
        Assert.Equal(0, ((IRawSlotTestable)device).GetReferenceKeyMap()["Esc"]);

        var frame = new LinearRgba[layout.Leds.Length];
        frame[LedPosition(layout, "Esc")] = new LinearRgba(1f, 0f, 0f, 1f);
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.SubmitFrame(frame));
        byte[] payload = channel.SetFeatures[^1].AsSpan(HeaderSize, RkProtocol.GameColorPayloadSize).ToArray();
        RgbColor red = new LinearRgba(1f, 0f, 0f, 1f).ToPwm();
        Assert.Equal(red.R, payload[RkProtocol.ColorPlaneRed * PlaneSize + 125]);
        Assert.Equal(0, payload[RkProtocol.ColorPlaneRed * PlaneSize + 0]);
    }

    [Fact]
    public void DriverEntry_LeaseBusy_FailsClosedWithoutOpening()
    {
        var matched = new HidDeviceDescriptor(0x258A, 0x0143, 0xFF00, 0x0001, 0, 0, ReportSize, "p1");
        var lease = new FakeDeviceLeaseProvider { Busy = true };
        int opened = 0;
        var entry = new RkDriverEntry(() => [matched], (_, _) => { opened++; return (null, "opened"); }, lease);

        Assert.False(entry.TryOpen(Layout(), new List<ILightingDevice>(), out string detail));
        Assert.Equal(0, opened);
        Assert.Contains("租约", detail);
    }

    [Fact]
    public void DriverEntry_LeaseAcquiredPerDeviceAndReusedOnReopen()
    {
        var matched = new HidDeviceDescriptor(0x258A, 0x0143, 0xFF00, 0x0001, 0, 0, ReportSize, "p1");
        var wireless = new HidDeviceDescriptor(0x3554, 0xFA09, 0xFF02, 0x0002, 1, 20, 0, "p-wireless");
        var lease = new FakeDeviceLeaseProvider();
        var entry = new RkDriverEntry(() => [matched, wireless], (descriptor, _) =>
        {
            string key = $"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}";
            return (new FakeLightingDevice(key: key), "打开");
        }, lease);
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out _));
        Assert.Equal(2, devices.Count);
        Assert.Equal(2, lease.AcquireCalls);
        Assert.Contains("hid:258A:0143:FF00:0", lease.AcquiredKeys);
        Assert.Contains("hid:3554:FA09:FF02:1", lease.AcquiredKeys);

        Assert.True(entry.TryOpen(Layout(), devices, out _));
        Assert.Equal(4, devices.Count);
        Assert.Equal(2, lease.AcquireCalls);

        entry.Dispose();
        Assert.Equal(2, lease.Releases);
    }

    private static byte[] CollectPayload(IEnumerable<byte[]> frames, byte command) =>
        CollectPayload(frames.Where(f => f[1] == command));

    private static byte[] CollectPayload(IEnumerable<byte[]> frames)
    {
        byte[][] list = frames.ToArray();
        Assert.NotEmpty(list);
        int total = list[0][2];
        int length = (total - 1) * RkWirelessProtocol.PayloadPerPacket + (list[^1][4] & 0x0F);
        var result = new byte[length];
        foreach (byte[] frame in list)
        {
            int index = frame[3];
            int count = frame[4] & 0x0F;
            Array.Copy(frame, RkWirelessProtocol.HeaderSize, result, index * RkWirelessProtocol.PayloadPerPacket, count);
        }
        return result;
    }
    private sealed class FakeRkChannel : IHidChannel
    {
        public FakeRkChannel()
        {
            Profile = CreateProfile();
        }

        public HidDeviceDescriptor Descriptor { get; } = new(0x258A, 0x0143, 0xFF00, 0x0001, 0, 0, ReportSize, "fake-r98");
        public byte ReportId { get; set; } = 0x05;
        public byte[] Profile { get; }
        public bool FailSetFeature { get; set; }
        public bool IsOpen { get; private set; } = true;
        public int LastError { get; private set; }
        public List<byte[]> SetFeatures { get; } = [];

        private byte[]? _pendingResponse;

        private static byte[] CreateProfile()
        {
            var profile = new byte[RkProtocol.LedProfileSize];
            profile[3] = 7;
            profile[9] = 0;
            profile[10] = 3;
            profile[11] = 0x24;
            profile[RkProtocol.ModeBrightnessOffset(3)] = 4;
            profile[RkProtocol.ModeSpeedOffset(3)] = 0x47;
            profile[0x7E] = 0x5A;
            profile[0x7F] = 0xA5;
            return profile;
        }

        public bool Open()
        {
            IsOpen = true;
            return true;
        }

        public bool SetFeature(byte[] report)
        {
            if (!IsOpen) return false;
            SetFeatures.Add(report.ToArray());
            if (FailSetFeature)
            {
                LastError = 1;
                return false;
            }
            if (report[1] == 0x84 && report[0] == ReportId)
            {
                var response = new byte[ReportSize];
                response[0] = ReportId;
                response[1] = 0x84;
                Array.Copy(Profile, 0, response, HeaderSize, Profile.Length);
                _pendingResponse = response;
            }
            else
            {
                _pendingResponse = null;
            }
            return true;
        }

        public bool GetFeature(byte[] report)
        {
            if (!IsOpen) return false;
            if (_pendingResponse != null)
                Array.Copy(_pendingResponse, report, Math.Min(report.Length, _pendingResponse.Length));
            else
                Array.Clear(report);
            return true;
        }

        public bool Write(byte[] report) => false;

        public bool Read(byte[] report) => false;

        public void Dispose() => IsOpen = false;
    }

    private sealed class FakeRkWirelessChannel : IHidChannel
    {
        private readonly Queue<byte[]> _responses = new();

        public FakeRkWirelessChannel()
        {
            Profile = CreateProfile();
            Psd = [0x03, 0x00, 0x00, 0x00, 0x00, 0x53];
        }

        public HidDeviceDescriptor Descriptor { get; } = new(0x3554, 0xFA09, 0xFF02, 0x0002, 1, 20, 0, "fake-r98-wireless");
        public byte[] Psd { get; set; }
        public byte[] Profile { get; }
        public bool IsOpen { get; private set; } = true;
        public int LastError { get; private set; }
        public bool RejectWrites { get; set; }
        public HashSet<(byte Command, int Index)> DropAckOnce { get; } = [];
        public List<byte[]> Writes { get; } = [];

        private static byte[] CreateProfile()
        {
            var profile = new byte[RkProtocol.LedProfileSize];
            profile[3] = 7;
            profile[9] = 0;
            profile[10] = 3;
            profile[11] = 0x24;
            profile[0x7E] = 0x5A;
            profile[0x7F] = 0xA5;
            return profile;
        }

        public bool Open()
        {
            IsOpen = true;
            return true;
        }

        public bool SetFeature(byte[] report) => false;

        public bool GetFeature(byte[] report) => false;

        public bool Write(byte[] report)
        {
            if (!IsOpen) return false;
            Writes.Add(report.ToArray());
            byte command = (byte)(report[1] & 0x7F);
            switch (command)
            {
                case RkWirelessProtocol.CmdGetPsd:
                    EnqueueData(0x05, 1, 0, [Psd[0], Psd[1], Psd[2], Psd[3], Psd[4], Psd[5], 0, 0, 0x10, 0]);
                    break;
                case RkWirelessProtocol.CmdGetLedProfile:
                    int total = (Profile.Length + RkWirelessProtocol.PayloadPerPacket - 1) / RkWirelessProtocol.PayloadPerPacket;
                    for (int index = 0; index < total; index++)
                    {
                        int offset = index * RkWirelessProtocol.PayloadPerPacket;
                        int length = Math.Min(RkWirelessProtocol.PayloadPerPacket, Profile.Length - offset);
                        EnqueueData(0x44, total, index, Profile.AsSpan(offset, length).ToArray());
                    }
                    break;
                case RkWirelessProtocol.CmdSetLedProfile:
                case RkWirelessProtocol.CmdSetGameColors:
                    if (DropAckOnce.Remove((command, report[3]))) break;
                    EnqueueAck(report[1], report[2], report[3], RejectWrites);
                    break;
            }
            return true;
        }

        public bool Read(byte[] report)
        {
            if (!IsOpen || _responses.Count == 0) return false;
            byte[] next = _responses.Dequeue();
            Array.Copy(next, report, Math.Min(next.Length, report.Length));
            return true;
        }

        public void Dispose() => IsOpen = false;

        private void EnqueueData(byte command, int total, int index, byte[] payload)
        {
            var frame = new byte[RkWirelessProtocol.PacketSize];
            RkWirelessProtocol.FillDataPacket(frame, command, 0, total, index, payload);
            _responses.Enqueue(frame);
        }

        private void EnqueueAck(byte command, int total, int index, bool reject)
        {
            var frame = new byte[RkWirelessProtocol.PacketSize];
            frame[0] = RkWirelessProtocol.FrameStart;
            frame[1] = reject ? (byte)(command | 0x80) : command;
            frame[2] = (byte)total;
            frame[3] = (byte)index;
            frame[RkWirelessProtocol.ChecksumOffset] = RkWirelessProtocol.Checksum(frame);
            _responses.Enqueue(frame);
        }
    }
}
