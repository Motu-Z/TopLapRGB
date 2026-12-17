using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Drivers.Tongfang.Hid;
using Xunit;

namespace TopLapRgb.Tests;

internal sealed class FakeHidChannel : IHidChannel
{
    private readonly object _writesLock = new();

    public FakeHidChannel(HidDeviceDescriptor? descriptor = null) => Descriptor = descriptor ?? TongfangTestData.Descriptor();

    public HidDeviceDescriptor Descriptor { get; }
    public bool IsOpen { get; private set; }
    public int LastError { get; private set; }
    public Queue<byte[]> FeatureResponses { get; } = new();
    public List<byte[]> FeatureWrites { get; } = new();
    public List<byte[]> OutputWrites { get; } = new();
    public bool FailWrites { get; set; }
    public bool FailFeatures { get; set; }
    public int FailFeatureOnCall { get; set; } = -1;
    private int _featureCalls;

    public byte[][] SnapshotFeatureWrites()
    {
        lock (_writesLock) return [.. FeatureWrites];
    }

    public byte[][] SnapshotOutputWrites()
    {
        lock (_writesLock) return [.. OutputWrites];
    }

    public bool Open()
    {
        IsOpen = true;
        return true;
    }

    public bool SetFeature(byte[] report)
    {
        _featureCalls++;
        if (!IsOpen || FailFeatures || (FailFeatureOnCall > 0 && _featureCalls >= FailFeatureOnCall)) return false;
        lock (_writesLock) FeatureWrites.Add(report.ToArray());
        return true;
    }

    public bool GetFeature(byte[] report)
    {
        if (!IsOpen || FeatureResponses.Count == 0) return false;
        Array.Clear(report);
        FeatureResponses.Dequeue().CopyTo(report, 0);
        return true;
    }

    public bool Write(byte[] report)
    {
        if (!IsOpen || FailWrites) return false;
        lock (_writesLock) OutputWrites.Add(report.ToArray());
        return true;
    }

    public void Dispose() => IsOpen = false;
}

internal static class TongfangTestData
{
    public const ushort Vid = 0x048D;

    public static HidDeviceDescriptor Descriptor(ushort pid = 0x6001, ushort usagePage = 0xFF03, ushort usage = 1, int iface = 1, ushort outLen = 65, ushort featureLen = 9) =>
        new(Vid, pid, usagePage, usage, iface, outLen, featureLen, $"\\\\?\\hid#vid_048d&pid_{pid:x4}&mi_{iface:x2}");

    public static FakeHidChannel Channel(byte firmware = 0x14, byte effect = 3, byte speedByte = 5, byte brightnessByte = 25, byte direction = 2, byte mode = 2)
    {
        var channel = new FakeHidChannel();
        channel.FeatureResponses.Enqueue([0, 0x80, firmware, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue(mode == 1
            ? [0, 0x88, 1, 0, 0, 0, 0, 0, 0]
            : [0, 0x88, mode, effect, speedByte, brightnessByte, 8, direction, 0]);
        return channel;
    }

    public static TongfangChannels Channels(params HidDeviceDescriptor[] devices) =>
        TongfangChannelInspector.Inspect(devices.Length == 0 ? [Descriptor()] : devices);

    public static byte[] Frame(int seed = 0)
    {
        var frame = new byte[TongfangIds.FrameSize];
        for (int i = 0; i < frame.Length; i++) frame[i] = (byte)(i * 7 + 3 + seed);
        return frame;
    }
}

public class TongfangProtocolTests
{
    [Fact]
    public void CustomFrame512_SplitsIntoEightChunksAndHonorsPersist()
    {
        var frame = TongfangTestData.Frame();
        var writes = FirmwareCodec.BuildCustomFrameWrites(frame, 100, persist: true);
        Assert.Equal(12, writes.Count);
        Assert.False(writes[0].Output);
        Assert.Equal(new byte[] { 0, 0x12, 0, 3, 0, 0, 0, 0, 0 }, writes[0].Data);
        Assert.True(writes[1].Output);
        Assert.Equal(new byte[65], writes[1].Data);
        Assert.False(writes[2].Output);
        Assert.Equal(new byte[] { 0, 8, 2, 51, 0, 50, 0, 0, 1 }, writes[2].Data);
        Assert.False(writes[3].Output);
        Assert.Equal(new byte[] { 0, 0x12, 0, 0, 8, 0, 0, 0, 0 }, writes[3].Data);
        for (int chunk = 0; chunk < 8; chunk++)
        {
            var write = writes[4 + chunk];
            Assert.True(write.Output);
            Assert.Equal(65, write.Data.Length);
            Assert.Equal(0, write.Data[0]);
            Assert.Equal(frame.AsSpan(chunk * 64, 64).ToArray(), write.Data[1..]);
        }

        var temporary = FirmwareCodec.BuildCustomFrameWrites(frame, 100, persist: false);
        Assert.Equal(0, temporary[2].Data[8]);
        Assert.Throws<ArgumentException>(() => FirmwareCodec.BuildCustomFrameWrites(new byte[511], 100, false));
    }
}

public class TongfangDeviceTests
{
    [Fact]
    public void FrameEncoder_MapsLayoutByIdToOffsetsAndMirrors()
    {
        var layout = TestLayouts.Generic();
        var encoder = new TongfangFrameEncoder(layout);
        Assert.Equal(99, encoder.MappedKeyCount);

        var pixels = new RgbColor[layout.Leds.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new RgbColor((byte)i, (byte)(i + 1), (byte)(i + 2), 255);
        var frame = new byte[TongfangIds.FrameSize];
        Array.Fill(frame, (byte)0xEE);
        int mapped = encoder.EncodePerKey(pixels, frame);
        Assert.Equal(99, mapped);

        int IndexOf(string id) => Array.FindIndex(layout.Leds, l => l.Id == id);
        void Expect(string id, int offset)
        {
            var c = pixels[IndexOf(id)];
            Assert.Equal(new[] { c.R, c.G, c.B }, frame[offset..(offset + 3)]);
        }
        Expect("Esc", 21);
        Expect("A", 57);
        Expect("Space", 169);
        Expect("Enter", 349);
        Expect("ShiftL", 5);
        Expect("ArrowRight", 361);
        var enter = pixels[IndexOf("Enter")];
        Assert.Equal(new[] { enter.R, enter.G, enter.B }, frame[345..348]);
        var shift = pixels[IndexOf("ShiftL")];
        Assert.Equal(new[] { shift.R, shift.G, shift.B }, frame[29..32]);
        Assert.Throws<ArgumentException>(() => encoder.EncodePerKey(pixels, new byte[511]));
    }

    [Fact]
    public void OutputPipeline_DownsamplesForFourZoneAndOneZone()
    {
        var layout = TestLayouts.Generic();
        var pixels = new RgbColor[layout.Leds.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new RgbColor((byte)(i * 2), (byte)(255 - i), (byte)(i * 3 % 255), 255);

        var four = new RecordingZoneSink();
        var fourPipeline = new TongfangOutputPipeline(layout, HwCapability.FourZone, null, four);
        Assert.True(fourPipeline.Submit(pixels));
        Assert.Equal(HwCapability.FourZone, four.Capability);
        var expectedFour = new RgbColor[4];
        ZoneDownsampler.Downsample(pixels, layout, 4, expectedFour);
        Assert.Equal(expectedFour, four.LastZones);

        var one = new RecordingZoneSink();
        var onePipeline = new TongfangOutputPipeline(layout, HwCapability.OneZone, null, one);
        Assert.True(onePipeline.Submit(pixels));
        Assert.Equal(HwCapability.OneZone, one.Capability);
        var expectedOne = new RgbColor[1];
        ZoneDownsampler.Downsample(pixels, layout, 1, expectedOne);
        Assert.Equal(expectedOne, one.LastZones);
        Assert.Single(one.LastZones);
        Assert.False(onePipeline.Submit(pixels.AsSpan(0, 10)));
    }

    [Fact]
    public void Probe_ThreeStepPerKey_ReportsCapabilitiesAndFirmware()
    {
        var channel = TongfangTestData.Channel(firmware: 0x16, effect: 9, speedByte: 5, brightnessByte: 34, direction: 3);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, "IDX", _ => channel);

        Assert.True(result.Found);
        Assert.Equal(HwCapability.PerKey, result.LedCapability);
        Assert.NotNull(result.Keyboard);
        Assert.Null(result.Failure);
        Assert.True(result.Capabilities.FirmwareSupported);
        Assert.True(result.Capabilities.CanReadCurrent);
        Assert.True(result.Capabilities.CanWritePersist);
        Assert.Equal("fw-9", result.Firmware.ActivePreset);
        Assert.Equal(12, result.Firmware.Presets.Count);
        Assert.Contains(result.Firmware.Presets, p => p.Id == "fw-51");
    }

    [Fact]
    public void Probe_ClassifiesFourZoneOneZoneAndNone()
    {
        var fakeEc = new FakeEc(0x04);
        var fourChannels = TongfangTestData.Channels(TongfangTestData.Descriptor(0xCE00, 0xFF12, 1, 0, 0, 0));
        var four = TongfangProbe.Probe(fourChannels, fakeEc);
        Assert.True(four.Found);
        Assert.Equal(HwCapability.FourZone, four.LedCapability);
        Assert.False(four.Capabilities.FirmwareSupported);
        Assert.Null(four.Keyboard);

        var empty = TongfangChannelInspector.Inspect(Array.Empty<HidDeviceDescriptor>());
        var one = TongfangProbe.Probe(empty, new FakeEc(0x04));
        Assert.True(one.Found);
        Assert.Equal(HwCapability.OneZone, one.LedCapability);
        Assert.False(one.Capabilities.FirmwareSupported);

        var none = TongfangProbe.Probe(empty, new FakeEc(0xFB));
        Assert.False(none.Found);
    }

    [Fact]
    public void Layout101_AllKeysMapToDistinctHardwareOffsets()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-ansi-101.json"));
        Assert.Equal("tongfang-ansi-101", layout.Id);
        Assert.Equal(101, layout.Leds.Length);
        var encoder = new TongfangFrameEncoder(layout);
        Assert.Equal(101, encoder.MappedKeyCount);

        var offsets = new HashSet<int>();
        foreach (var led in layout.Leds)
        {
            Assert.True(TongfangKeyMap.TryGetOffset(led.Id, out int offset), led.Id);
            Assert.True(offsets.Add(offset), led.Id);
        }
        Assert.True(TongfangKeyMap.TryGetOffset("ScreenCapture", out int cam));
        Assert.Equal(333, cam);
        Assert.True(TongfangKeyMap.TryGetOffset("Copilot", out int copilot));
        Assert.Equal(289, copilot);
        Assert.True(TongfangKeyMap.TryGetOffset("AltR", out int altR));
        Assert.Equal(241, altR);
        Assert.True(TongfangKeyMap.TryGetOffset("WinL", out int win));
        Assert.Equal(73, win);
        Assert.True(TongfangKeyMap.TryGetOffset("NumDot", out int dot));
        Assert.Equal(409, dot);
        Assert.True(TongfangKeyMap.TryGetOffset("D1", out int d1));
        Assert.Equal(41, d1);
        Assert.True(TongfangKeyMap.TryGetOffset("Equal", out int eq));
        Assert.Equal(305, eq);
    }

    [Fact]
    public void Keyboard_HandBack_RestoresPreservedNativePresetInsteadOfCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        var beforeStreaming = new byte[] { 0, 0x88, 2, 9, 5, 25, 8, 2, 0 };
        var afterHandBack = new byte[] { 0, 0x88, 2, 9, 5, 25, 8, 2, 0 };
        channel.FeatureResponses.Enqueue(beforeStreaming);
        channel.FeatureResponses.Enqueue(afterHandBack);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;

        Assert.True(keyboard.BeginSoftwareStreaming());
        Assert.Contains(channel.FeatureWrites, w => IsEffectFrame(w, 51));
        int mark = channel.FeatureWrites.Count;

        Assert.True(keyboard.HandBackToFirmware());
        var handback = channel.FeatureWrites.Skip(mark).ToList();
        Assert.Contains(handback, w => IsEffectFrame(w, 9) && w[4] == 5 && w[5] == 25 && w[7] == 2);
        Assert.DoesNotContain(handback, w => IsEffectFrame(w, 51) || IsEffectFrame(w, 0));
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Equal("fw-9", keyboard.State.ActivePreset);
    }

    [Fact]
    public void Keyboard_HandBack_WhenStuckInCustomFrameMode_RestoresNativeFallback()
    {
        var channel = TongfangTestData.Channel(firmware: 0x22, mode: 1);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 2, 5, 25, 8, 1, 0 });
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.InitialLighting.Valid);
        Assert.False(keyboard.InitialLighting.HasNativePreset);

        Assert.True(keyboard.HandBackToFirmware());
        Assert.Contains(channel.FeatureWrites, w => IsEffectFrame(w, 2) && w[4] == 5 && w[5] == 50 && w[8] == 0);
        Assert.DoesNotContain(channel.FeatureWrites, w => IsEffectFrame(w, 51));
        Assert.Equal("fw-2", keyboard.State.ActivePreset);
    }

    [Fact]
    public void Keyboard_HandBack_WhenBaselineIsPersistedCustomFrame_RestoresNativeFallback()
    {
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 51, mode: 2);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 2, 5, 25, 8, 1, 0 });
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.InitialLighting.Valid);
        Assert.False(keyboard.InitialLighting.HasNativePreset);

        Assert.True(keyboard.HandBackToFirmware());
        Assert.Contains(channel.FeatureWrites, w => IsEffectFrame(w, 2) && w[8] == 0);
        Assert.DoesNotContain(channel.FeatureWrites, w => IsEffectFrame(w, 51));
        Assert.Equal("fw-2", keyboard.State.ActivePreset);
    }

    private static bool IsEffectFrame(byte[] report, int code) =>
        report.Length >= 9 && report[1] == 8 && report[2] == 2 && report[3] == code;

    [Fact]
    public void Keyboard_FaultsOnFrameWriteFailure_AndStopsWriting()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 });
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());
        Assert.True(keyboard.WriteSoftwareFrame(TongfangTestData.Frame()));

        channel.FailWrites = true;
        Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame(1)));
        Assert.True(keyboard.Faulted);
        Assert.False(keyboard.SoftwareStreaming);

        int features = channel.FeatureWrites.Count;
        int outputs = channel.OutputWrites.Count;
        for (int i = 0; i < 20; i++) Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame(i)));
        Assert.False(keyboard.HandBackToFirmware());
        Assert.Equal(features, channel.FeatureWrites.Count);
        Assert.Equal(outputs, channel.OutputWrites.Count);

        channel.FailWrites = false;
        Assert.True(keyboard.HandBackBestEffort());
        Assert.Contains(channel.FeatureWrites, w => IsEffectFrame(w, 3));
    }

    [Fact]
    public void WriteSoftwareFrame_CommitsWithEnableFeatureAfterEightChunks()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 });
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());
        channel.FeatureWrites.Clear();
        channel.OutputWrites.Clear();

        Assert.True(keyboard.WriteSoftwareFrame(TongfangTestData.Frame()));

        Assert.Equal(8, channel.OutputWrites.Count);
        var features = channel.FeatureWrites.ToArray();
        Assert.Equal(2, features.Length);
        Assert.Equal(new byte[] { 0, 0x12, 0, 0, 8, 0, 0, 0, 0 }, features[0]);
        Assert.True(IsEffectFrame(features[1], 51));
        Assert.Equal(50, features[1][5]);
    }

    private static HidDeviceDescriptor UniqueDescriptor(ushort pid = 0x6001) =>
        new(TongfangTestData.Vid, pid, TongfangIds.PerKeyUsagePage, 1, 1,
            TongfangIds.OutputReportLength, TongfangIds.FeatureReportLength,
            $"\\\\?\\hid#vid_048d&pid_{pid:x4}&mi_01#{Guid.NewGuid():N}");

    private static TongfangKeyboard StartStreaming(HidDeviceDescriptor descriptor, FakeHidChannel channel)
    {
        var lighting = new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 };
        channel.FeatureResponses.Enqueue([0, 0x80, 0x22, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue(lighting);
        channel.FeatureResponses.Enqueue(lighting);
        var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());
        return keyboard;
    }

    [Fact]
    public void ModeMarker_SnapshotUsesLightingAtStreamEntry()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = new FakeHidChannel(descriptor);
        channel.FeatureResponses.Enqueue([0, 0x80, 0x22, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 9, 5, 25, 8, 2, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;

        Assert.True(keyboard.BeginSoftwareStreaming());
        var snapshot = TongfangModeMarker.ReadSnapshot();
        Assert.NotNull(snapshot);
        Assert.Equal(9, snapshot!.EffectCode);

        var recovered = new FakeHidChannel(descriptor);
        TongfangModeMarker.TrySelfHeal(null, _ => recovered, () => [descriptor]);
        Assert.Contains(recovered.FeatureWrites, w => IsEffectFrame(w, 9) && w[5] == 25);
        Assert.DoesNotContain(recovered.FeatureWrites, w => IsEffectFrame(w, 51) || IsEffectFrame(w, 3));
    }

    [Fact]
    public void BeginSoftwareStreaming_WhenRefreshInvalid_FailsClosed()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = new FakeHidChannel(descriptor);
        channel.FeatureResponses.Enqueue([0, 0x80, 0x22, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        channel.FeatureResponses.Enqueue([0, 0x88, 9, 0, 0, 0, 0, 0, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        channel.FeatureWrites.Clear();

        Assert.False(keyboard.BeginSoftwareStreaming());
        Assert.False(keyboard.SoftwareStreaming);
        Assert.False(TongfangModeMarker.Exists);
        Assert.DoesNotContain(channel.FeatureWrites, w => w.Length >= 4 && w[1] == 0x12 && w[3] == 3);
    }

    [Fact]
    public void BeginSoftwareStreaming_WhenFirstEnterWriteFails_ClearsMarker()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        channel.FailFeatureOnCall = 4;

        Assert.False(keyboard.BeginSoftwareStreaming());
        Assert.True(keyboard.Faulted);
        Assert.False(TongfangModeMarker.Exists);
    }

    [Fact]
    public void BeginSoftwareStreaming_WhenLaterEnterWriteFails_KeepsMarker()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        channel.FailFeatureOnCall = 5;

        Assert.False(keyboard.BeginSoftwareStreaming());
        Assert.True(keyboard.Faulted);
        Assert.True(TongfangModeMarker.Exists);
    }

    [Fact]
    public void UnsupportedFirmware_DoesNotTreatCatalogCodeAsNativePreset()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x99, effect: 3);
        var readback = new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 };
        for (int i = 0; i < 4; i++) channel.FeatureResponses.Enqueue(readback.ToArray());
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = probe.Keyboard!;

        Assert.Null(keyboard.State.ActivePreset);
        Assert.True(keyboard.RefreshFirmwareLighting());
        Assert.Null(keyboard.State.ActivePreset);
        int mark = channel.FeatureWrites.Count;
        keyboard.HandBackToFirmware();
        var handback = channel.FeatureWrites.Skip(mark).ToArray();
        Assert.Contains(handback, w => IsEffectFrame(w, 2));
        Assert.DoesNotContain(handback, w => IsEffectFrame(w, 3));
    }

    [Fact]
    public void ModeMarker_ClearWhenUnreadable_KeepsFileAndReportsFalse()
    {
        using var marker = new TempMarkerScope();
        Directory.CreateDirectory(marker.StoreDirectory);
        File.WriteAllText(Path.Combine(marker.StoreDirectory, TongfangModeMarker.FileName), "{not-json");

        Assert.False(TongfangModeMarker.Clear());
        Assert.True(TongfangModeMarker.Exists);
    }

    [Fact]
    public void TempMarkerScope_WritesStayOutOfProductionDirectory()
    {
        string production = TempMarkerScope.ProductionMarkerPath;
        bool before = File.Exists(production);
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        StartStreaming(descriptor, new FakeHidChannel(descriptor));
        Assert.True(TongfangModeMarker.Exists);
        Assert.Equal(before, File.Exists(production));
    }

    [Fact]
    public void ModeMarker_StrongKillThenNewInstanceSelfHeals()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var killedChannel = new FakeHidChannel(descriptor);
        StartStreaming(descriptor, killedChannel);
        Assert.True(TongfangModeMarker.Exists);
        int writesBeforeKill = killedChannel.FeatureWrites.Count;
        Assert.Contains(killedChannel.FeatureWrites, w => IsEffectFrame(w, 51));

        // 不 Dispose 旧实例，模拟强杀；新实例凭标记自愈。
        var recoveredChannel = new FakeHidChannel(descriptor);
        var logs = new List<string>();
        TongfangModeMarker.TrySelfHeal(logs.Add, _ => recoveredChannel, () => [descriptor]);

        Assert.Contains(recoveredChannel.FeatureWrites, w => IsEffectFrame(w, 3) && w[5] == 25);
        Assert.DoesNotContain(recoveredChannel.FeatureWrites, w => IsEffectFrame(w, 51));
        Assert.Equal(writesBeforeKill, killedChannel.FeatureWrites.Count);
        Assert.False(TongfangModeMarker.Exists);
        Assert.Contains(logs, m => m.Contains("清除标记"));

        // 标记已清除，后续启动不再补写。
        var secondChannel = new FakeHidChannel(descriptor);
        TongfangModeMarker.TrySelfHeal(null, _ => secondChannel, () => [descriptor]);
        Assert.Empty(secondChannel.FeatureWrites);
    }

    [Fact]
    public void ModeMarker_ConcurrentStartup_WritesOnlyOnceUnderLease()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        StartStreaming(descriptor, new FakeHidChannel(descriptor));
        Assert.True(TongfangModeMarker.Exists);

        var channelA = new FakeHidChannel(descriptor);
        var channelB = new FakeHidChannel(descriptor);
        string leaseName = "TopLapRgb.Test.Marker." + Guid.NewGuid().ToString("N");
        using var gate = new ManualResetEventSlim(false);
        int countA = 0, countB = 0;

        void Recover(FakeHidChannel channel, ref int count)
        {
            if (!TongfangDeviceLease.TryAcquire(leaseName, TimeSpan.FromMilliseconds(300), out var lease, out _)) return;
            try
            {
                TongfangModeMarker.TrySelfHeal(null, _ => channel, () => [descriptor]);
                count = channel.FeatureWrites.Count;
            }
            finally
            {
                lease?.Dispose();
            }
        }

        var threadA = new Thread(() => { gate.Wait(); Recover(channelA, ref countA); });
        var threadB = new Thread(() => { gate.Wait(); Recover(channelB, ref countB); });
        threadA.Start();
        threadB.Start();
        gate.Set();
        Assert.True(threadA.Join(TimeSpan.FromSeconds(10)));
        Assert.True(threadB.Join(TimeSpan.FromSeconds(10)));

        Assert.Equal(1, (countA > 0 ? 1 : 0) + (countB > 0 ? 1 : 0));
        Assert.False(TongfangModeMarker.Exists);
    }

    [Fact]
    public void ModeMarker_EnumerationFailureOrIdentityMismatch_KeepsMarker()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        StartStreaming(descriptor, new FakeHidChannel(descriptor));
        var logs = new List<string>();

        var emptyChannel = new FakeHidChannel(descriptor);
        TongfangModeMarker.TrySelfHeal(logs.Add, _ => emptyChannel, () => Array.Empty<HidDeviceDescriptor>());
        Assert.Empty(emptyChannel.FeatureWrites);
        Assert.True(TongfangModeMarker.Exists);
        Assert.Contains(logs, m => m.Contains("未枚举到"));

        var other = UniqueDescriptor(0x6002);
        var otherChannel = new FakeHidChannel(other);
        TongfangModeMarker.TrySelfHeal(logs.Add, _ => otherChannel, () => [other]);
        Assert.Empty(otherChannel.FeatureWrites);
        Assert.True(TongfangModeMarker.Exists);
        Assert.Contains(logs, m => m.Contains("不匹配"));
    }

    [Fact]
    public void DeviceLease_BlocksSecondAcquireOnSameThread()
    {
        string name = "TopLapRgb.Test." + Guid.NewGuid().ToString("N");
        Assert.True(TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(50), out var first, out _));
        Assert.False(TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(30), out var second, out _));
        second?.Dispose();
        first!.Dispose();
        Assert.True(TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(50), out var third, out _));
        third!.Dispose();
    }

    [Fact]
    public void DeviceLease_BlocksSecondHolderUntilReleased()
    {
        string name = "TopLapRgb.Test." + Guid.NewGuid().ToString("N");
        Assert.True(TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(50), out var first, out _));

        bool secondOnOtherThread = true;
        var thread = new Thread(() =>
        {
            secondOnOtherThread = TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(60), out var second, out _);
            second?.Dispose();
        });
        thread.Start();
        thread.Join();
        Assert.False(secondOnOtherThread);

        first!.Dispose();
        Assert.True(TongfangDeviceLease.TryAcquire(name, TimeSpan.FromMilliseconds(50), out var third, out _));
        third!.Dispose();
    }

    [Fact]
    public void SharedDirectory_EnsureExists_GrantsUsersWriteAcl()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-acl-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.True(TongfangSharedDirectory.TryEnsureExists(dir, out string? error));
            Assert.Null(error);
            Assert.True(TongfangSharedDirectory.GrantsUsersFileWrite(dir));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DeviceLease_WhenSharedDirectoryUnavailable_ReportsDirectoryErrorNotBusy()
    {
        string filePath = Path.Combine(Path.GetTempPath(), "toplaprgb-not-dir-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(filePath, "x");
        try
        {
            bool acquired = TongfangDeviceLease.TryAcquire("TopLapRgb.Test." + Guid.NewGuid().ToString("N"),
                TimeSpan.FromMilliseconds(30), filePath, out var lease, out string message);
            lease?.Dispose();
            Assert.False(acquired);
            Assert.Contains("共享目录", message);
            Assert.DoesNotContain("另一个 TopLapRGB 实例", message);
        }
        finally
        {
            try { File.Delete(filePath); } catch { }
        }
    }
}

internal sealed class FakeEc(byte value) : IEcByteReader
{
    public int LastAddress { get; private set; } = -1;
    public bool TryReadByte(int address, out byte result)
    {
        LastAddress = address;
        result = value;
        return true;
    }
}

internal sealed class RecordingZoneSink : ITongfangZoneSink
{
    public HwCapability Capability { get; private set; }
    public RgbColor[] LastZones { get; private set; } = Array.Empty<RgbColor>();

    public void Write(ReadOnlySpan<RgbColor> zones, HwCapability capability)
    {
        Capability = capability;
        LastZones = zones.ToArray();
    }
}

public class TongfangHardwareTests
{
    [Fact]
    [Trait("Category", "Hardware")]
    public void RealDevice_ProbeIsSelfConsistent()
    {
        if (Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1") return;
        using var result = TongfangProbe.Probe(ec: new AcpiDriverEcReader());
        if (!result.Found)
        {
            Assert.False(result.Capabilities.FirmwareSupported);
            return;
        }
        Assert.Equal(result.LedCapability, result.Capabilities.Led);
        if (result.Keyboard != null)
        {
            Assert.True(result.Capabilities.FirmwareSupported);
            Assert.Equal(result.Keyboard.State.Presets.Count, result.Firmware.Presets.Count);
            Assert.True(result.Keyboard.BeginSoftwareStreaming());
            Assert.True(result.Keyboard.WriteSoftwareFrame(new byte[TongfangIds.FrameSize]));
            Assert.True(result.Keyboard.HandBackToFirmware());
        }
        else
        {
            Assert.False(result.Capabilities.FirmwareSupported);
        }
    }
}
