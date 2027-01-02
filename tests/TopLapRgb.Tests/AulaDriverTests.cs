using TopLapRgb.Core;
using TopLapRgb.Drivers.Aula;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class AulaDriverTests
{
    private const byte TestPid = 0x42;
    private const int SingleLedChunk = 1;
    // 真机只读回读：所有有灯格的方向掩码均为 DOWN=0x02，共 65 颗物理 LED（61 键 + Space 延伸 4 格）。
    private const byte RealMask = 0x02;
    private const int RealLedCount = 65;

    private static KeyboardLayout Layout() => KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("aula-win60se-split.json"));

    private static RgbColor OutputPwm(LinearRgba color)
    {
        RgbColor p = color.ToPwm();
        return new RgbColor(AulaProtocol.ApplyOutputGain(p.R), AulaProtocol.ApplyOutputGain(p.G), AulaProtocol.ApplyOutputGain(p.B));
    }

    private static int LedIndex(KeyboardLayout layout, string id) =>
        Array.FindIndex(layout.Leds, l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    private static AulaLightingDevice CreateDevice(FakeAulaChannel channel, out AulaLink link, out AulaHandshake handshake)
    {
        link = new AulaLink(channel, TestPid);
        Assert.True(link.TryHandshake(out handshake, out string error), error);
        return new AulaLightingDevice(new DeviceKey("hid:38A6:291A:FF00:2"), link, Layout(), handshake);
    }

    private static AulaLightingDevice CreateDevice(FakeAulaChannel channel, out AulaLink link)
        => CreateDevice(channel, out link, out _);

    private static ReadOnlySpan<byte> Payload(byte[] report) => report.AsSpan(1, 64);

    private static bool IsLightWrite(byte[] report) => report[2] == 6 && report[5] == 1;

    private static List<LedEntry> DecodeSingleLedEntries(byte[] report)
    {
        ReadOnlySpan<byte> payload = Payload(report);
        Assert.Equal(6, payload[1]);
        Assert.Equal(5, payload[2]);
        var entries = new List<LedEntry>();
        for (int offset = 5; offset + 6 <= payload.Length; offset += 6)
        {
            var entry = new LedEntry(payload[offset], payload[offset + 1], payload[offset + 2],
                payload[offset + 3], payload[offset + 4], payload[offset + 5]);
            // 单灯条目 position 非零；全零组为分块尾部填充。
            if (entry == default) continue;
            entries.Add(entry);
        }
        return entries;
    }

    [Fact]
    public void Layout_MapsAllSixtyFiveLedsToAllSixtyFiveMatrixCells()
    {
        var layout = Layout();
        var map = AulaKeyMap.ForLayout(layout);

        Assert.Equal(RealLedCount, layout.Leds.Length);
        Assert.Equal(RealLedCount, AulaKeyMap.KeyIds.Count);
        Assert.Equal(RealLedCount, map.Length);
        Assert.DoesNotContain(map, cell => cell.Row < 0 || cell.Column < 0);
        var seen = new HashSet<(int Row, int Col)>();
        int totalCells = 0;
        foreach (string id in AulaKeyMap.KeyIds)
        {
            Assert.True(AulaKeyMap.TryGetCells(id, out var cells), id);
            foreach (var (row, col) in cells)
            {
                Assert.InRange(row, 0, AulaKeyMap.Rows - 1);
                Assert.InRange(col, 0, AulaKeyMap.Columns - 1);
                Assert.True(seen.Add((row, col)), $"重复物理格 ({row},{col})");
                totalCells++;
            }
        }
        Assert.Equal(RealLedCount, totalCells);
        Assert.Equal((0, 0), map[LedIndex(layout, "Esc")]);
        Assert.Equal((0, 13), map[LedIndex(layout, "Backspace")]);
        Assert.Equal((2, 13), map[LedIndex(layout, "Enter")]);
        Assert.Equal((3, 0), map[LedIndex(layout, "ShiftL")]);
        Assert.Equal((3, 13), map[LedIndex(layout, "ShiftR")]);
        Assert.Equal((4, 0), map[LedIndex(layout, "CtrlL")]);
        Assert.Equal((4, 1), map[LedIndex(layout, "WinL")]);
        Assert.Equal((4, 2), map[LedIndex(layout, "AltL")]);
        Assert.Equal((4, 11), map[LedIndex(layout, "Menu")]);
        Assert.Equal((4, 13), map[LedIndex(layout, "Fn")]);

        // 真机键位表（cmd=3 sub=1 profile 0）：空格五格 (4,4)(4,5)(4,6)(4,7)(4,8) 拆成五个独立灯位。
        string[] spaceIds = ["SpaceL2", "SpaceL1", "Space", "SpaceR1", "SpaceR2"];
        for (int i = 0; i < spaceIds.Length; i++)
        {
            Assert.True(AulaKeyMap.TryGetCells(spaceIds[i], out var cells), spaceIds[i]);
            Assert.Equal([(4, 4 + i)], cells);
            Assert.Equal((4, 4 + i), map[LedIndex(layout, spaceIds[i])]);
        }
        Assert.Equal(5, layout.Leds.Count(l => string.Equals(l.Label, "Space", StringComparison.OrdinalIgnoreCase)));
        foreach (string id in AulaKeyMap.KeyIds)
        {
            Assert.True(AulaKeyMap.TryGetCells(id, out var cells));
            Assert.Single(cells);
        }
        Assert.False(AulaKeyMap.TryGetCells("NotAKey", out _));
        Assert.False(AulaKeyMap.TryGetCells(null, out _));
        Assert.False(AulaKeyMap.TryGetCells("  ", out _));

        // 标准 ANSI 60% 模板为 15u × 5u，归一化后画布高度为 5/15。
        Assert.Equal(1f / 3f, layout.Height, 5);
        Assert.Equal(RealLedCount, layout.Leds.Select(l => l.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(AulaKeyMap.KeyIds, layout.Leds.Select(l => l.Id).ToArray());
        Assert.All(AulaKeyMap.KeyIds, id => Assert.True(AulaKeyMap.TryGetCell(id, out _, out _)));
        Assert.False(AulaKeyMap.TryGetCell("NotAKey", out _, out _));
        Assert.False(AulaKeyMap.TryGetCell(null, out _, out _));
    }

    [Fact]
    public void Protocol_MatchesResponse_FollowsResponseKeysAndFiltersProactive()
    {
        static byte[] Response(params byte[] head)
        {
            var r = new byte[64];
            head.CopyTo(r, 0);
            return r;
        }

        Assert.True(AulaProtocol.MatchesResponse(Response(0x42, 1, 1, 9, 9), 0x42, 1, 1, 0, 0));
        Assert.True(AulaProtocol.MatchesResponse(Response(0x42, 5, 1, 0, 0), 0x42, 5, 1, 0, 0));
        Assert.True(AulaProtocol.MatchesResponse(Response(0x42, 5, 2, 0, 3), 0x42, 5, 2, 0, 3));
        Assert.True(AulaProtocol.MatchesResponse(Response(0x42, 6, 5, 0, 1), 0x42, 6, 5, 0, 0));
        Assert.True(AulaProtocol.MatchesResponse(Response(0x42, 3, 1, 0, 2), 0x42, 3, 1, 0, 2));

        Assert.False(AulaProtocol.MatchesResponse(Response(0x42, 1, 1), 0x43, 1, 1, 0, 0));
        Assert.False(AulaProtocol.MatchesResponse(Response(0xFF, 6, 1, 0, 0), 0x42, 6, 1, 0, 0));
        Assert.False(AulaProtocol.MatchesResponse(Response(0x42, 6, 5, 1, 1), 0x42, 6, 5, 0, 0));
        Assert.False(AulaProtocol.MatchesResponse(Response(0x42, 3, 1, 0, 1), 0x42, 3, 1, 0, 2));
        // 物理布局响应必须同时匹配灯区与行号，避免串行读到上一行的迟到响应。
        Assert.False(AulaProtocol.MatchesResponse(Response(0x42, 5, 2, 0, 2), 0x42, 5, 2, 0, 3));
        Assert.False(AulaProtocol.MatchesResponse(Response(0x42, 5, 2, 1, 3), 0x42, 5, 2, 0, 3));
        Assert.True(AulaProtocol.MatchesResponse(Response(0x42, 5, 1, 9, 9), 0x42, 5, 1, 0, 0));
        Assert.False(AulaProtocol.MatchesResponse(new byte[63], 0x42, 1, 1, 0, 0));
    }

    [Fact]
    public void Protocol_GlobalAndBaseLayerStates_RoundTripArgs()
    {
        var globalFrame = new byte[64];
        globalFrame[0] = 0x42;
        globalFrame[1] = 6;
        globalFrame[2] = 1;
        globalFrame[5] = 0x00;
        globalFrame[6] = 0x00;
        globalFrame[7] = 0x00;
        globalFrame[8] = 0x0C;
        globalFrame[9] = 0x00;
        globalFrame[10] = 0x1E;
        var global = AulaGlobalState.Parse(globalFrame);
        Assert.Equal(0x0Cu, global.Flags);
        Assert.Equal((ushort)30, global.SleepTime);
        Assert.False(global.PowerSwitch1);

        Span<byte> args = stackalloc byte[6];
        global.WriteArgs(args, powerSwitch1: true);
        Assert.Equal(new byte[] { 0, 0, 0, 0x0E, 0, 0x1E }, args.ToArray());
        global.WriteOriginalArgs(args);
        Assert.Equal(new byte[] { 0, 0, 0, 0x0C, 0, 0x1E }, args.ToArray());

        var baseFrame = new byte[64];
        baseFrame[1] = 6;
        baseFrame[2] = 2;
        baseFrame[5] = 1;
        baseFrame[6] = 7;
        baseFrame[7] = 1;
        baseFrame[8] = 60;
        baseFrame[9] = 40;
        var baseLayer = AulaBaseLayerState.Parse(baseFrame);
        Assert.Equal(new AulaBaseLayerState(1, 7, 1, 60, 40), baseLayer);
        Span<byte> baseArgs = stackalloc byte[5];
        baseLayer.WriteArgs(baseArgs);
        Assert.Equal(new byte[] { 1, 7, 1, 60, 40 }, baseArgs.ToArray());
    }

    [Fact]
    public void Handshake_OnlySendsReadsAndRecordsOriginalState()
    {
        var channel = new FakeAulaChannel();
        using var link = new AulaLink(channel, TestPid);

        Assert.True(link.TryHandshake(out AulaHandshake handshake, out string error), error);

        Assert.Equal("", error);
        Assert.Equal(9, channel.Writes.Count);
        foreach (byte[] report in channel.Writes)
        {
            Assert.Equal(65, report.Length);
            Assert.Equal(0, report[0]);
            Assert.Equal(TestPid, report[1]);
            Assert.False(IsLightWrite(report), "握手阶段不得写灯光状态");
        }
        Assert.Equal(new byte[] { 1, 5, 5, 5, 5, 5, 5, 6, 6 }, channel.Writes.Select(w => w[2]).ToArray());
        Assert.Equal(new byte[] { 1, 1, 2, 2, 2, 2, 2, 1, 2 }, channel.Writes.Select(w => w[3]).ToArray());
        Assert.Equal(new byte[] { 0, 0, 0, 1, 2, 3, 4, 0, 0 }, channel.Writes.Select(w => w[5]).ToArray());

        Assert.Equal(5, handshake.Rows);
        Assert.Equal(14, handshake.Columns);
        Assert.Equal(RealLedCount, handshake.TotalLeds);
        Assert.Equal(20, handshake.BaseEffectCount);
        Assert.Equal(0x0Cu, handshake.Global.Flags);
        Assert.Equal((ushort)30, handshake.Global.SleepTime);
        Assert.Equal(new AulaBaseLayerState(1, 7, 1, 60, 40), handshake.BaseLayer);
        Assert.Equal(RealMask, handshake.MaskAt(0, 0));
        Assert.Equal(RealMask, handshake.MaskAt(4, 13));
        Assert.Equal(0, handshake.MaskAt(2, 12));
        Assert.Equal(0, handshake.MaskAt(3, 1));
        // 真机物理布局：row4 仅 col3/col9 无灯，其余 12 格为 Space 延伸与底行键。
        byte[] expectedRow4 = [2, 2, 2, 0, 2, 2, 2, 2, 2, 0, 2, 2, 2, 2];
        for (int c = 0; c < 14; c++) Assert.Equal(expectedRow4[c], handshake.MaskAt(4, c));
        Assert.Equal(0, handshake.MaskAt(3, 12));
    }

    [Fact]
    public void Handshake_SkipsProactiveReportsWhileWaitingForResponse()
    {
        var channel = new FakeAulaChannel { ProactiveBeforeResponse = true };
        using var link = new AulaLink(channel, TestPid);

        Assert.True(link.TryHandshake(out AulaHandshake handshake, out string error), error);
        Assert.Equal(9, channel.Writes.Count);
        Assert.Equal(RealLedCount, handshake.TotalLeds);
    }

    [Fact]
    public void Handshake_RetriesThreeTimesWhenDeviceSilent()
    {
        var channel = new FakeAulaChannel { SilentWrites = true };
        using var link = new AulaLink(channel, TestPid);

        Assert.False(link.TryHandshake(out _, out string error));
        Assert.Contains("读取系统信息失败", error);
        Assert.Equal(3, channel.Writes.Count);
        Assert.All(channel.Writes, w => Assert.Equal(new byte[] { 0x00, TestPid, 1, 1, 0, 0 }, w.Take(6).ToArray()));
    }

    [Fact]
    public void Handshake_FailsWhenBootModeOrAreaOrLayoutInvalid()
    {
        using (var link = new AulaLink(new FakeAulaChannel { RunMode = 0 }, TestPid))
        {
            Assert.False(link.TryHandshake(out _, out string bootError));
            Assert.Contains("Boot", bootError);
        }
        using (var link = new AulaLink(new FakeAulaChannel { AreaCount = 0 }, TestPid))
        {
            Assert.False(link.TryHandshake(out _, out string areaError));
            Assert.Contains("灯区数量异常", areaError);
        }
        using (var link = new AulaLink(new FakeAulaChannel { AreaRows = 17 }, TestPid))
        {
            Assert.False(link.TryHandshake(out _, out string sizeError));
            Assert.Contains("布局尺寸异常", sizeError);
        }
        var empty = new FakeAulaChannel();
        empty.ClearMatrix();
        using (var link = new AulaLink(empty, TestPid))
        {
            Assert.False(link.TryHandshake(out _, out string layoutError));
            Assert.Contains("没有可用 LED", layoutError);
        }
    }

    [Fact]
    public void Handshake_FallsBackToDeviceInfoDimensionsWhenAreaOmitsThem()
    {
        var channel = new FakeAulaChannel { AreaRows = 0, AreaCols = 0, InfoRows = 5, InfoCols = 14 };
        using var link = new AulaLink(channel, TestPid);

        Assert.True(link.TryHandshake(out AulaHandshake handshake, out string error), error);
        Assert.Equal(5, handshake.Rows);
        Assert.Equal(14, handshake.Columns);
    }

    [Fact]
    public void Device_ExposesCapabilitiesAndDefaults()
    {
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);

        Assert.Equal("hid:38A6:291A:FF00:2", device.Key.Value);
        Assert.Equal(AulaLightingDevice.Id, device.DriverId);
        Assert.Equal(HwCapability.PerKey, device.Capabilities.Primary);
        Assert.Equal(DeviceFormFactor.Keyboard, device.Capabilities.FormFactor);
        Assert.False(device.Capabilities.IsBuiltIn);
        Assert.False(device.Capabilities.SupportsFirmwareRead);
        Assert.False(device.Capabilities.SupportsFirmwarePersist);
        Assert.False(device.Capabilities.SupportsCalibration);
        Assert.True(device.Capabilities.SupportsLayers);
        Assert.True(device.Capabilities.SupportsMask);
        Assert.Equal("AULA WIN 60 SE", device.Capabilities.DefaultName);
        Assert.Equal(RealLedCount, device.MappedLedCount);
        Assert.False(device.Faulted);
        Assert.False(device.SoftwareStreaming);
        Assert.Null(device.Firmware);
        Assert.False(device.SaveStaticFrame(ReadOnlySpan<LinearRgba>.Empty, true));

        var namedChannel = new FakeAulaChannel();
        var link = new AulaLink(namedChannel, TestPid);
        Assert.True(link.TryHandshake(out AulaHandshake handshake, out string error), error);
        using var named = new AulaLightingDevice(new DeviceKey("hid:38A6:291A:FF00:2"), link, Layout(), handshake, "WIN 60 SE");
        Assert.Equal("WIN 60 SE", named.Capabilities.DefaultName);
    }

    [Fact]
    public void Device_Begin_WritesGlobalOnStaticBaseAndClearsAllLeds()
    {
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _, out AulaHandshake handshake);
        channel.Writes.Clear();

        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.SoftwareStreaming);
        Assert.Equal(67, channel.Writes.Count); // GLOBAL + BASE_LAYER + 65 条清灯
        ReadOnlySpan<byte> global = Payload(channel.Writes[0]);
        Assert.Equal(new byte[] { TestPid, 6, 1, 0, 1, 0, 0, 0, 0x0E, 0, 0x1E }, global[..11].ToArray());
        Assert.All(global[11..].ToArray(), b => Assert.Equal((byte)0, b));
        ReadOnlySpan<byte> baseLayer = Payload(channel.Writes[1]);
        Assert.Equal(new byte[] { TestPid, 6, 2, 0, 1, 1, 0, 0, 100, 0 }, baseLayer[..10].ToArray());
        Assert.All(baseLayer[10..].ToArray(), b => Assert.Equal((byte)0, b));

        var cleared = new List<LedEntry>();
        foreach (byte[] report in channel.Writes.Skip(2))
        {
            Assert.True(IsLightWrite(report));
            Assert.Equal(65, report.Length);
            Assert.Equal(0, report[0]);
            var entries = DecodeSingleLedEntries(report);
            Assert.Single(entries);
            cleared.AddRange(entries);
        }
        Assert.Equal(RealLedCount, cleared.Count);
        const byte off = AulaProtocol.OffPwm;
        Assert.All(cleared, e => Assert.True(e.Pos == RealMask && e.R == off && e.G == off && e.B == off));
        // 清灯按物理矩阵行优先发送（与布局灯位顺序无关）。
        int k = 0;
        for (int row = 0; row < handshake.Rows; row++)
        {
            for (int col = 0; col < handshake.Columns; col++)
            {
                byte mask = handshake.MaskAt(row, col);
                for (int bit = 0; bit < 8; bit++)
                {
                    byte pos = (byte)(1 << bit);
                    if ((mask & pos) == 0) continue;
                    Assert.Equal(new LedEntry((byte)row, (byte)col, pos, off, off, off), cleared[k++]);
                }
            }
        }
        Assert.Equal(RealLedCount, k);
        Assert.Equal(new LedEntry(4, 4, RealMask, off, off, off), cleared[56]);
        Assert.Equal(new LedEntry(4, 5, RealMask, off, off, off), cleared[57]);
        Assert.Equal(new LedEntry(4, 6, RealMask, off, off, off), cleared[58]);
        Assert.Equal(new LedEntry(4, 7, RealMask, off, off, off), cleared[59]);
        Assert.Equal(new LedEntry(4, 8, RealMask, off, off, off), cleared[60]);
        Assert.Equal(new LedEntry(4, 13, RealMask, off, off, off), cleared[64]);
    }

    [Fact]
    public void Device_RequiresStreamingBeforeSubmitAndReusesEnteredMode()
    {
        var layout = Layout();
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        int handshakeWrites = channel.Writes.Count;
        var frame = new LinearRgba[layout.Leds.Length];

        Assert.False(device.SubmitFrame(frame));
        Assert.Equal(handshakeWrites, channel.Writes.Count);

        Assert.True(device.BeginSoftwareStreaming());
        int enteredWrites = channel.Writes.Count;
        Assert.Equal(handshakeWrites + 67, enteredWrites);

        device.StopSoftwareStreaming();
        Assert.False(device.SoftwareStreaming);
        Assert.False(device.SubmitFrame(frame));
        Assert.Equal(enteredWrites, channel.Writes.Count);

        Assert.True(device.ReenterSoftwareStreaming());
        Assert.True(device.SoftwareStreaming);
        Assert.Equal(enteredWrites, channel.Writes.Count); // 已进入模式，不重复切换
        Assert.True(device.SubmitFrame(frame));
        Assert.True(channel.Writes.Count > enteredWrites);
    }

    [Fact]
    public void Device_SubmitFrame_QuantizesPwmPerLedAndSendsOneEntryPerReport()
    {
        var layout = Layout();
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        Assert.True(device.BeginSoftwareStreaming());
        channel.Writes.Clear();

        int esc = LedIndex(layout, "Esc");
        int fn = LedIndex(layout, "Fn");
        int a = LedIndex(layout, "A");
        string[] spaceIds = ["SpaceL2", "SpaceL1", "Space", "SpaceR1", "SpaceR2"];
        float[] greenLevels = [0.08f, 0.06f, 0.04f, 0.03f, 0.02f];
        var frame = new LinearRgba[layout.Leds.Length];
        frame[esc] = new LinearRgba(1f, 0f, 0f, 1f);
        for (int i = 0; i < spaceIds.Length; i++)
            frame[LedIndex(layout, spaceIds[i])] = new LinearRgba(0f, greenLevels[i], 0f, 1f);
        frame[fn] = new LinearRgba(0f, 0f, 1f, 1f);
        RgbColor red = OutputPwm(frame[esc]);
        RgbColor blue = OutputPwm(frame[fn]);

        Assert.True(device.SubmitFrame(frame));

        Assert.Equal(RealLedCount, channel.Writes.Count); // 真机固件每条 SINGLE_LED 仅应用第一组，逐颗发送
        var entries = new List<LedEntry>();
        for (int i = 0; i < channel.Writes.Count; i++)
        {
            byte[] report = channel.Writes[i];
            Assert.Equal(65, report.Length);
            Assert.Equal(0, report[0]);
            ReadOnlySpan<byte> payload = Payload(report);
            Assert.Equal(new byte[] { TestPid, 6, 5, 0, 1 }, payload[..5].ToArray());
            Assert.All(payload[11..].ToArray(), b => Assert.Equal((byte)0, b));
            var chunk = DecodeSingleLedEntries(report);
            Assert.Single(chunk);
            entries.AddRange(chunk);
        }
        Assert.Equal(RealLedCount, entries.Count);
        Assert.Equal(new LedEntry(0, 0, RealMask, red.R, red.G, red.B), entries[esc]);
        // 空格五段各自独立上色，依次对应 (4,4)..(4,8)，颜色互不相同。
        var spaceColors = new List<RgbColor>();
        for (int i = 0; i < spaceIds.Length; i++)
        {
            int idx = LedIndex(layout, spaceIds[i]);
            RgbColor expected = OutputPwm(frame[idx]);
            spaceColors.Add(expected);
            Assert.Equal(new LedEntry(4, (byte)(4 + i), RealMask, expected.R, expected.G, expected.B), entries[idx]);
        }
        Assert.Equal(spaceIds.Length, spaceColors.Distinct().Count());
        Assert.Equal(new LedEntry(4, 13, RealMask, blue.R, blue.G, blue.B), entries[fn]);
        const byte off = AulaProtocol.OffPwm;
        Assert.Equal(new LedEntry(2, 1, RealMask, off, off, off), entries[a]);
        Assert.Equal(new LedEntry(0, 6, RealMask, off, off, off), entries[LedIndex(layout, "D6")]);
        Assert.Equal(1 + spaceIds.Length + 1, entries.Count(e => !(e.R == off && e.G == off && e.B == off)));
        Assert.Equal(1, entries.Count(e => e.R == red.R && e.G == 0 && e.B == 0));
        Assert.Equal(1, entries.Count(e => e.B == blue.B && e.R == 0 && e.G == 0));
    }

    [Fact]
    public void Device_SubmitFrame_ShortFrameTreatsMissingLedsAsBlack()
    {
        var layout = Layout();
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        Assert.True(device.BeginSoftwareStreaming());
        channel.Writes.Clear();

        var shortFrame = new LinearRgba[1];
        shortFrame[0] = new LinearRgba(1f, 0f, 0f, 1f);
        RgbColor red = OutputPwm(shortFrame[0]);

        Assert.True(device.SubmitFrame(shortFrame));

        var entries = channel.Writes.SelectMany(DecodeSingleLedEntries).ToList();
        Assert.Equal(RealLedCount, entries.Count);
        Assert.Equal(new LedEntry(0, 0, RealMask, red.R, red.G, red.B), entries[0]);
        Assert.All(entries.Skip(1), e => Assert.Equal((AulaProtocol.OffPwm, AulaProtocol.OffPwm, AulaProtocol.OffPwm), (e.R, e.G, e.B)));
        Assert.Single(entries, e => e.R != AulaProtocol.OffPwm);
    }

    [Fact]
    public void Device_MultiLedCell_FansOutColorToAllPositions()
    {
        var layout = Layout();
        var channel = new FakeAulaChannel();
        channel.SetMask(4, 6, 0x09); // Space 主格替换为 UP(1)+RIGHT(8) 两颗灯（其余格保持真机 DOWN=2）
        using var device = CreateDevice(channel, out _, out AulaHandshake handshake);
        Assert.Equal(66, handshake.TotalLeds); // 65 - 1 + 2
        Assert.Equal(66, device.MappedLedCount);

        channel.Writes.Clear();
        Assert.True(device.BeginSoftwareStreaming());
        Assert.Equal(68, channel.Writes.Count); // GLOBAL + BASE_LAYER + 66 条清灯
        var cleared = channel.Writes.Skip(2).SelectMany(DecodeSingleLedEntries).ToList();
        Assert.Equal(66, cleared.Count);
        var clearedSpace = cleared.Where(e => e.Row == 4 && e.Col is >= 4 and <= 8).ToArray();
        Assert.Equal(6, clearedSpace.Length); // (4,4)2 (4,5)2 (4,6)1 (4,6)8 (4,7)2 (4,8)2
        Assert.Equal(new byte[] { 2, 2, 1, 8, 2, 2 }, clearedSpace.Select(e => e.Pos).ToArray());
        Assert.Equal(new byte[] { 4, 5, 6, 6, 7, 8 }, clearedSpace.Select(e => e.Col).ToArray());
        channel.Writes.Clear();

        int space = LedIndex(layout, "Space");
        var frame = new LinearRgba[layout.Leds.Length];
        frame[space] = new LinearRgba(0f, 1f, 0f, 1f);
        RgbColor green = OutputPwm(frame[space]);

        Assert.True(device.SubmitFrame(frame));

        var entries = channel.Writes.SelectMany(DecodeSingleLedEntries).ToList();
        Assert.Equal(66, entries.Count);
        var centerEntries = entries.Where(e => e.Row == 4 && e.Col == 6).ToArray();
        Assert.Equal(2, centerEntries.Length);
        Assert.All(centerEntries, e => Assert.Equal((green.R, green.G, green.B), (e.R, e.G, e.B)));
        Assert.Equal(new LedEntry(4, 6, 1, green.R, green.G, green.B),
            entries.Single(e => e.Row == 4 && e.Col == 6 && e.Pos == 1));
        Assert.Equal(new LedEntry(4, 6, 8, green.R, green.G, green.B),
            entries.Single(e => e.Row == 4 && e.Col == 6 && e.Pos == 8));
        // 其余空格灯位是独立键位，保持黑色。
        Assert.All(entries.Where(e => e.Row == 4 && e.Col != 6 && e.Col is >= 4 and <= 8),
            e => Assert.Equal((AulaProtocol.OffPwm, AulaProtocol.OffPwm, AulaProtocol.OffPwm), (e.R, e.G, e.B)));
        Assert.Equal(entries.Count - 2, entries.Count(e => e.R == AulaProtocol.OffPwm && e.G == AulaProtocol.OffPwm && e.B == AulaProtocol.OffPwm));
    }

    [Fact]
    public void Device_WriteFailure_FailsClosedAndStopsAcceptingWork()
    {
        var layout = Layout();
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        Assert.True(device.BeginSoftwareStreaming());
        int before = channel.Writes.Count;
        channel.FailWrites = true;

        Assert.False(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));
        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(before + 1, channel.Writes.Count);

        int writes = channel.Writes.Count;
        channel.FailWrites = false;
        Assert.False(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));
        Assert.False(device.BeginSoftwareStreaming());
        Assert.Equal(writes, channel.Writes.Count);
    }

    [Fact]
    public void Device_SilentResponse_RetriesChunkThreeTimesThenFaults()
    {
        var layout = Layout();
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        Assert.True(device.BeginSoftwareStreaming());
        int before = channel.Writes.Count;
        channel.SilentWrites = true;

        Assert.False(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));

        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(before + AulaProtocol.MaxAttempts, channel.Writes.Count);
    }

    [Fact]
    public void Device_HandBack_RestoresOriginalBaseLayerAndGlobalState()
    {
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        channel.Writes.Clear();

        Assert.True(device.HandBackToFirmware()); // 尚未改动硬件：不写入
        Assert.Empty(channel.Writes);

        Assert.True(device.BeginSoftwareStreaming());
        channel.Writes.Clear();

        Assert.True(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(67, channel.Writes.Count); // 65 条清逐键覆盖 (0,0,0) + GLOBAL + BASE_LAYER
        var cleared = new List<LedEntry>();
        for (int i = 0; i < RealLedCount; i++)
        {
            byte[] report = channel.Writes[i];
            Assert.Equal(65, report.Length);
            Assert.Equal(0, report[0]);
            ReadOnlySpan<byte> payload = Payload(report);
            Assert.Equal(new byte[] { TestPid, 6, 5, 0, 1 }, payload[..5].ToArray());
            var entries = DecodeSingleLedEntries(report);
            Assert.Single(entries);
            cleared.Add(entries[0]);
        }
        Assert.All(cleared, e => Assert.True(e.Pos == RealMask && e.R == 0 && e.G == 0 && e.B == 0));
        Assert.Equal(new LedEntry(0, 0, RealMask, 0, 0, 0), cleared[0]);
        Assert.Equal(new LedEntry(4, 13, RealMask, 0, 0, 0), cleared[^1]);
        ReadOnlySpan<byte> global = Payload(channel.Writes[65]);
        Assert.Equal(new byte[] { TestPid, 6, 1, 0, 1, 0, 0, 0, 0x0C, 0, 0x1E }, global[..11].ToArray());
        ReadOnlySpan<byte> baseLayer = Payload(channel.Writes[66]);
        Assert.Equal(new byte[] { TestPid, 6, 2, 0, 1, 1, 7, 1, 60, 40 }, baseLayer[..10].ToArray());

        Assert.True(device.HandBackToFirmware()); // 已恢复后不再重复写
        Assert.Equal(67, channel.Writes.Count);

        channel.Writes.Clear();
        Assert.True(device.BeginSoftwareStreaming()); // 再次进入需重新写 GLOBAL/BASE_LAYER/清灯
        Assert.Equal(67, channel.Writes.Count);
        channel.Writes.Clear();
        Assert.True(device.HandBackBestEffort());
        Assert.Equal(67, channel.Writes.Count);
    }

    [Fact]
    public void Device_HandBackFailure_FaultsForFirmwareHandBackAndCanBeRetried()
    {
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        Assert.True(device.BeginSoftwareStreaming());
        channel.Writes.Clear();
        channel.FailWrites = true;

        Assert.False(device.HandBackToFirmware());
        Assert.True(device.Faulted);
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(3, channel.Writes.Count); // 清逐键首条失败 + GLOBAL + BASE_LAYER 各尝试一次

        channel.FailWrites = false;
        Assert.True(device.HandBackToFirmware());
        Assert.Equal(70, channel.Writes.Count);
    }

    [Fact]
    public void Device_HandBackBestEffortFailure_DoesNotFaultAndLeavesRetryPossible()
    {
        var channel = new FakeAulaChannel();
        using var device = CreateDevice(channel, out _);
        Assert.True(device.BeginSoftwareStreaming());
        channel.Writes.Clear();
        channel.FailWrites = true;

        Assert.False(device.HandBackBestEffort());
        Assert.False(device.Faulted);
        Assert.False(device.SoftwareStreaming);
        Assert.Equal(3, channel.Writes.Count);

        channel.FailWrites = false;
        Assert.True(device.HandBackToFirmware());
        Assert.Equal(70, channel.Writes.Count);
    }

    [Fact]
    public void Device_DisposeClosesChannelAndRejectsFurtherUse()
    {
        var channel = new FakeAulaChannel();
        var device = CreateDevice(channel, out _);
        Assert.True(device.BeginSoftwareStreaming());
        int writes = channel.Writes.Count;

        device.Dispose();

        Assert.True(channel.Disposed);
        Assert.False(channel.IsOpen);
        Assert.False(device.BeginSoftwareStreaming());
        Assert.False(device.SubmitFrame(new[] { new LinearRgba(1f, 1f, 1f, 1f) }));
        Assert.False(device.HandBackToFirmware());
        Assert.False(device.HandBackBestEffort());
        Assert.Equal(writes, channel.Writes.Count);
        device.Dispose();
    }

    [Fact]
    public void Device_LayoutMismatch_FaultsWithoutWriting()
    {
        var matrix = new byte[5 * 14];
        matrix[4 * 14 + 3] = 1; // 仅有布局未覆盖的格，布局键一个都映射不到
        var handshake = new AulaHandshake(5, 14, matrix, 1, 20,
            new AulaGlobalState(0x0C, 30), new AulaBaseLayerState(1, 7, 1, 60, 40));
        var channel = new FakeAulaChannel();
        var link = new AulaLink(channel, TestPid);
        var device = new AulaLightingDevice(new DeviceKey("hid:38A6:291A:FF00:2"), link, Layout(), handshake);

        Assert.Equal(0, device.MappedLedCount);
        Assert.True(device.Faulted);
        Assert.False(device.BeginSoftwareStreaming());
        Assert.False(device.SubmitFrame(new LinearRgba[61]));
        Assert.Empty(channel.Writes);
        device.Dispose();
        Assert.True(channel.Disposed);
    }

    [Fact]
    public void DriverEntry_OpensMatchingDescriptorsOnlyAndFiltersPaths()
    {
        var layout = Layout();
        var match = new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF00, 0x0001, 2, 65, 0,
            @"\\?\hid#vid_38a6&pid_291a&mi_02#a", 0, "WIN 60 SE");
        var wrongUsage = new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF00, 0x0002, 2, 65, 0,
            @"\\?\hid#vid_38a6&pid_291a&mi_02#b", 0);
        var wrongPage = new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF01, 0x0001, 2, 65, 0,
            @"\\?\hid#vid_38a6&pid_291a&mi_02#c", 0);
        var wrongPid = new HidDeviceDescriptor(0x38A6, 0x291B, 0xFF00, 0x0001, 2, 65, 0,
            @"\\?\hid#vid_38a6&pid_291b&mi_02#d", 0);
        var other = new HidDeviceDescriptor(0x046D, 0xC900, 0x0059, 0x0001, 0, 65, 0,
            @"\\?\hid#vid_046d&pid_c900&mi_00#e", 0);
        var opened = new List<HidDeviceDescriptor>();
        KeyboardLayout? passedLayout = null;
        using var entry = new AulaDriverEntry(
            () => [wrongUsage, match, wrongPage, other, wrongPid],
            (descriptor, deviceLayout) =>
            {
                opened.Add(descriptor);
                passedLayout = deviceLayout;
                var key = new DeviceKey($"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}");
                return (new FakeLightingDevice(key: key.Value), "WIN 60 SE 测试打开");
            },
            new FakeDeviceLeaseProvider());
        var devices = new List<ILightingDevice>();

        bool ok = entry.TryOpen(layout, devices, out string detail);

        Assert.True(ok);
        Assert.Equal(new[] { match }, opened);
        Assert.Same(layout, passedLayout);
        Assert.Single(devices);
        Assert.Contains("WIN 60 SE 测试打开", detail);
        Assert.Equal(AulaLightingDevice.Id, entry.DriverId);
        Assert.Equal("aula-win60se-split", entry.DefaultLayoutId);
        Assert.True(entry.InterfacePathFilter(match.Path));
        Assert.False(entry.InterfacePathFilter(other.Path));
        Assert.False(entry.InterfacePathFilter(""));
    }

    [Fact]
    public void DriverEntry_DeclaresFixedAulaLayoutForHostSelection()
    {
        var entry = new AulaDriverEntry(() => [], (_, _) => (null, ""));

        Assert.True(entry.UsesFixedLayout);
        Assert.Equal("aula-win60se-split", entry.DefaultLayoutId);

        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile(entry.DefaultLayoutId + ".json"));
        Assert.Equal("aula-win60se-split", layout.Id);
        Assert.Equal(RealLedCount, layout.Leds.Length);
        Assert.Equal(AulaKeyMap.KeyIds, layout.Leds.Select(l => l.Id).ToArray());
    }

    [Fact]
    public void Link_PollsThroughTransportTimeoutsAndIgnoresProactiveReports()
    {
        var channel = new FakeAulaChannel();
        using var link = new AulaLink(channel, TestPid);
        Span<byte> response = stackalloc byte[AulaProtocol.PayloadSize];

        channel.PendingTimeouts = 2;
        Assert.True(link.Request(AulaProtocol.CmdSystem, AulaProtocol.SubSystemInfo, 0, 0,
            ReadOnlySpan<byte>.Empty, response));

        Assert.Equal(0, channel.PendingTimeouts);
        Assert.Single(channel.Writes);
        Assert.Equal(TestPid, response[0]);
        Assert.Equal(1, response[1]);
        Assert.Equal(1, response[2]);
    }

    [Fact]
    public void Link_FailsImmediatelyWhenChannelIsAbandoned()
    {
        var channel = new FakeAulaChannel { IsAbandoned = true };
        using var link = new AulaLink(channel, TestPid);

        Assert.False(link.TryHandshake(out _, out string error));
        Assert.Contains("读取系统信息失败", error);
        Assert.Empty(channel.Writes);
    }

    [Fact]
    public void DriverEntry_ReportsFailureDetailWhenNothingOpened()
    {
        var layout = Layout();
        var match = new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF00, 0x0001, 2, 65, 0,
            @"\\?\hid#vid_38a6&pid_291a&mi_02#a", 0);
        using var entry = new AulaDriverEntry(() => [match], (_, _) => (null, "WIN 60 SE 打开失败"), new FakeDeviceLeaseProvider());
        var devices = new List<ILightingDevice>();

        bool ok = entry.TryOpen(layout, devices, out string detail);

        Assert.False(ok);
        Assert.Empty(devices);
        Assert.Equal("WIN 60 SE 打开失败", detail);

        var none = new AulaDriverEntry(() => [], (_, _) => throw new InvalidOperationException("不应调用"));
        Assert.False(none.TryOpen(layout, devices, out string emptyDetail));
        Assert.Equal("", emptyDetail);
    }

    [Fact]
    public void Ids_RequireVendorProductPageAndUsage()
    {
        Assert.True(AulaIds.Matches(new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF00, 0x0001, 2, 65, 0, "p")));
        Assert.False(AulaIds.Matches(new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF00, 0x0002, 2, 65, 0, "p")));
        Assert.False(AulaIds.Matches(new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF01, 0x0001, 2, 65, 0, "p")));
        Assert.False(AulaIds.Matches(new HidDeviceDescriptor(0x046D, 0x291A, 0xFF00, 0x0001, 2, 65, 0, "p")));
    }

    private readonly record struct LedEntry(byte Row, byte Col, byte Pos, byte R, byte G, byte B);

    private sealed class FakeAulaChannel : IHidChannel, IHidChannelHealth
    {
        private readonly Queue<byte[]> _responses = new();
        private readonly byte[,] _matrix = new byte[5, 14];

        public FakeAulaChannel()
        {
            Descriptor = new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF00, 0x0001, 2, 65, 0,
                @"\\?\hid#vid_38a6&pid_291a&mi_02#test", 0, "WIN 60 SE");
            ResetMatrixToDefault();
        }

        public HidDeviceDescriptor Descriptor { get; }
        public bool IsOpen { get; private set; } = true;
        public int LastError { get; private set; }
        public bool IsAbandoned { get; set; }
        public bool Disposed { get; private set; }
        public List<byte[]> Writes { get; } = [];
        public int PendingTimeouts { get; set; }

        public bool FailWrites { get; set; }
        public bool SilentWrites { get; set; }
        public bool ProactiveBeforeResponse { get; set; }
        public byte RunMode { get; set; } = 1;
        public int AreaCount { get; set; } = 1;
        public byte AreaRows { get; set; } = 5;
        public byte AreaCols { get; set; } = 14;
        public byte BaseEffectCount { get; set; } = 20;
        public byte InfoRows { get; set; } = 5;
        public byte InfoCols { get; set; } = 14;
        public uint GlobalFlags { get; set; } = 0x0000000C;
        public ushort SleepTime { get; set; } = 30;
        public byte BaseLightSwitch { get; set; } = 1;
        public byte BaseMode { get; set; } = 7;
        public byte BaseDirection { get; set; } = 1;
        public byte BaseBrightness { get; set; } = 60;
        public byte BaseSpeed { get; set; } = 40;

        public void ResetMatrixToDefault()
        {
            Array.Clear(_matrix, 0, _matrix.Length);
            foreach (string id in AulaKeyMap.KeyIds)
            {
                if (!AulaKeyMap.TryGetCells(id, out var cells)) continue;
                foreach (var (row, col) in cells) _matrix[row, col] = RealMask;
            }
        }

        public void ClearMatrix() => Array.Clear(_matrix, 0, _matrix.Length);

        public void SetMask(int row, int col, byte mask) => _matrix[row, col] = mask;

        public bool Open()
        {
            IsOpen = true;
            return true;
        }

        public bool SetFeature(byte[] report) => false;

        public bool GetFeature(byte[] report) => false;

        public bool Write(byte[] report)
        {
            if (Disposed || !IsOpen || IsAbandoned) return false;
            Writes.Add((byte[])report.Clone());
            if (FailWrites) return false;
            if (SilentWrites) return true;
            if (ProactiveBeforeResponse)
            {
                var proactive = new byte[64];
                proactive[0] = 0xFF;
                proactive[1] = 6;
                proactive[2] = 1;
                _responses.Enqueue(proactive);
            }
            _responses.Enqueue(BuildResponse(report));
            return true;
        }

        public bool Read(byte[] report)
        {
            if (IsAbandoned)
            {
                LastError = 0;
                return false;
            }
            if (PendingTimeouts > 0)
            {
                PendingTimeouts--;
                LastError = 1460;
                return false;
            }
            while (_responses.Count > 0)
            {
                byte[] next = _responses.Dequeue();
                if (next.Length != AulaProtocol.PayloadSize || report.Length != AulaProtocol.ReportSize) continue;
                Array.Clear(report, 0, report.Length);
                next.CopyTo(report, 1);
                LastError = 0;
                return true;
            }
            LastError = 0;
            return false;
        }

        public void Dispose()
        {
            Disposed = true;
            IsOpen = false;
        }

        private byte[] BuildResponse(byte[] report)
        {
            ReadOnlySpan<byte> p = report.AsSpan(1, 64);
            byte pid = p[0], cmd = p[1], sub = p[2], p3 = p[3], p4 = p[4];
            var r = new byte[64];
            r[0] = pid;
            r[1] = cmd;
            r[2] = sub;
            switch (cmd)
            {
                case 1:
                    r[43] = RunMode;
                    r[44] = 1;
                    r[49] = InfoRows;
                    r[50] = InfoCols;
                    r[51] = 1;
                    r[52] = 1;
                    r[53] = 1;
                    break;
                case 5:
                    if (sub == 1)
                    {
                        r[3] = (byte)AreaCount;
                        if (AreaCount > 0)
                        {
                            r[4] = 0;
                            r[5] = 61;
                            r[6] = AreaRows;
                            r[7] = AreaCols;
                            r[8] = BaseEffectCount;
                            r[9] = 1;
                        }
                    }
                    else if (sub == 2)
                    {
                        r[3] = p3;
                        r[4] = p4;
                        int row = p4;
                        for (int col = 0; col < 14; col++)
                            r[5 + col] = row >= 0 && row < 5 ? _matrix[row, col] : (byte)0;
                    }
                    break;
                case 6:
                    r[3] = p3;
                    r[4] = p4;
                    if (p3 == 0 && p4 == 0)
                    {
                        if (sub == 1)
                        {
                            r[5] = (byte)(GlobalFlags >> 24);
                            r[6] = (byte)(GlobalFlags >> 16);
                            r[7] = (byte)(GlobalFlags >> 8);
                            r[8] = (byte)GlobalFlags;
                            r[9] = (byte)(SleepTime >> 8);
                            r[10] = (byte)SleepTime;
                        }
                        else if (sub == 2)
                        {
                            r[5] = BaseLightSwitch;
                            r[6] = BaseMode;
                            r[7] = BaseDirection;
                            r[8] = BaseBrightness;
                            r[9] = BaseSpeed;
                        }
                    }
                    break;
            }
            return r;
        }
    }
}
