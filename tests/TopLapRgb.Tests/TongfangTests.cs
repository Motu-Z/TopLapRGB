using TopLapRgb.Core;
using TopLapRgb.Drivers;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

internal sealed class FakeHidChannel : IHidChannel, IHidChannelHealth
{
    private readonly object _writesLock = new();
    private int _writeCalls;

    public FakeHidChannel(HidDeviceDescriptor? descriptor = null) => Descriptor = descriptor ?? TongfangTestData.Descriptor();

    public HidDeviceDescriptor Descriptor { get; }
    public bool IsOpen { get; private set; }
    public int LastError { get; private set; }
    public bool IsAbandoned { get; set; }
    public int OpenCalls { get; private set; }
    public int WriteCalls => Volatile.Read(ref _writeCalls);
    public int FeatureCalls => Volatile.Read(ref _featureCalls);
    public Queue<byte[]> FeatureResponses { get; } = new();
    public List<byte[]> FeatureWrites { get; } = new();
    public List<byte[]> OutputWrites { get; } = new();
    public List<int> FeatureReadLengths { get; } = new();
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
        OpenCalls++;
        if (IsAbandoned) return false;
        IsOpen = true;
        return true;
    }

    public bool SetFeature(byte[] report)
    {
        Interlocked.Increment(ref _featureCalls);
        if (!IsOpen || IsAbandoned || FailFeatures || (FailFeatureOnCall > 0 && _featureCalls >= FailFeatureOnCall)) return false;
        lock (_writesLock) FeatureWrites.Add(report.ToArray());
        return true;
    }

    public bool GetFeature(byte[] report)
    {
        FeatureReadLengths.Add(report.Length);
        if (!IsOpen || IsAbandoned || FeatureResponses.Count == 0) return false;
        Array.Clear(report);
        FeatureResponses.Dequeue().CopyTo(report, 0);
        return true;
    }

    public bool Write(byte[] report)
    {
        Interlocked.Increment(ref _writeCalls);
        if (!IsOpen || IsAbandoned || FailWrites) return false;
        lock (_writesLock) OutputWrites.Add(report.ToArray());
        return true;
    }

    public bool Read(byte[] report) => false;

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
    public void SupportedFirmwareVersions_Includes0x15AndReturns12Presets()
    {
        Assert.Contains((byte)0x15, FirmwareCodec.SupportedFirmwareVersions);
        var allowed = FirmwareCodec.AllowedEffects(0x15, hasPerKeyHid: true).ToList();
        Assert.Equal(12, allowed.Count);
    }

    [Fact]
    public void Catalog_UsesVendorPresetNamesAndKeepsCustomFrame51PresetIdentity()
    {
        Assert.Equal(
            ["单色", "呼吸", "波浪", "单点", "彩虹", "涟漪", "跑马", "雨滴", "极光", "烟火", "游戏", "自定义"],
            FirmwareCodec.Catalog.Select(e => e.Name).ToArray());
        var custom = Assert.Single(FirmwareCodec.AllowedEffects(0x22, hasPerKeyHid: true), e => e.Code == 51);
        Assert.True(custom.RequiresPerKeyHid);
        Assert.False(new FirmwareLightingReadback(true, 2, 51, 0, 100, 0).HasNativePreset);
        Assert.True(new FirmwareLightingReadback(true, 2, 6, 0, 100, 0).HasNativePreset);
    }

    [Fact]
    public void ChannelInspector_When6005AndCe00Present_DoesNotSelect6005AsPerKey()
    {
        var keyboard = TongfangTestData.Descriptor(pid: 0x6005, usagePage: 0xFF03, usage: 1, iface: 1, outLen: 65, featureLen: 9);
        var lightbar = TongfangTestData.Descriptor(pid: 0xCE00, usagePage: 0xFF12, usage: 1, iface: 0, outLen: 65, featureLen: 9);
        var channels = TongfangChannelInspector.Inspect([lightbar, keyboard]);

        Assert.True(channels.FourZone);
        Assert.Empty(channels.PerKeyCandidates);
    }

    [Theory]
    [InlineData((ushort)0x6005)]
    [InlineData((ushort)0x6008)]
    [InlineData((ushort)0x6010)]
    public void HidScoring_ExcludesAuxiliaryPidsFromPerKeyCandidates(ushort pid)
    {
        var descriptor = TongfangTestData.Descriptor(pid: pid, usagePage: 0xFF03, usage: 1, iface: 1, outLen: 65, featureLen: 9);

        Assert.False(HidKeyboardScoring.IsPerKeyKeyboard(pid));
        Assert.Equal(0, HidKeyboardScoring.Score(descriptor));
        Assert.False(HidKeyboardScoring.IsPerKeyCandidate(descriptor));
        Assert.NotNull(HidKeyboardScoring.ExclusionReason(descriptor.VendorId, pid, 0xFF03, 1, 9));

        var channels = TongfangChannelInspector.Inspect([descriptor]);
        Assert.False(channels.FourZone);
        Assert.Empty(channels.PerKeyCandidates);
    }

    [Fact]
    public void HidScoring_PrioritizesPerKeyOverAuxiliaryAndNonKeyboardInterfaces()
    {
        var primary = TongfangTestData.Descriptor(pid: 0x600B, usagePage: 0xFF03, usage: 1, iface: 1, outLen: 65, featureLen: 9);
        var ce00 = TongfangTestData.Descriptor(pid: 0xCE00, usagePage: 0xFF12, usage: 1, iface: 0, outLen: 65, featureLen: 9);
        var lightbar = TongfangTestData.Descriptor(pid: 0x7001, usagePage: 0xFF01, usage: 2, iface: 0, outLen: 65, featureLen: 9);
        var lampArray = TongfangTestData.Descriptor(pid: 0xC193, usagePage: 0x0059, usage: 1, iface: 1, outLen: 65, featureLen: 9);
        var spectrum = TongfangTestData.Descriptor(pid: 0xC197, usagePage: 0xFF89, usage: 7, iface: 1, outLen: 65, featureLen: 9);

        Assert.True(HidKeyboardScoring.IsPerKeyCandidate(primary));
        Assert.False(HidKeyboardScoring.IsPerKeyCandidate(ce00));
        Assert.False(HidKeyboardScoring.IsPerKeyCandidate(lightbar));
        Assert.False(HidKeyboardScoring.IsPerKeyCandidate(lampArray));
        Assert.False(HidKeyboardScoring.IsPerKeyCandidate(spectrum));
        Assert.Equal(0, HidKeyboardScoring.Score(lampArray));
        Assert.Equal(0, HidKeyboardScoring.Score(spectrum));
        Assert.Equal(0, HidKeyboardScoring.Score(ce00));

        Assert.True(HidKeyboardScoring.InterfacePriority(primary)
            > HidKeyboardScoring.InterfacePriority(ce00));
        Assert.True(HidKeyboardScoring.InterfacePriority(ce00)
            > HidKeyboardScoring.InterfacePriority(lightbar));
        Assert.True(HidKeyboardScoring.InterfacePriority(lightbar)
            > HidKeyboardScoring.InterfacePriority(lampArray));
        Assert.True(HidKeyboardScoring.InterfacePriority(lampArray)
            > HidKeyboardScoring.InterfacePriority(spectrum));

        var channels = TongfangChannelInspector.Inspect([spectrum, lampArray, lightbar, ce00, primary]);
        var selected = Assert.Single(channels.PerKeyCandidates);
        Assert.Equal(0x600B, selected.ProductId);
        Assert.True(channels.FourZone);
        Assert.True(channels.LightbarAux);
    }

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

public class TongfangCompatibilityTests
{
    [Fact]
    public void TryParseHandshake_BaselineShortFirstIndexAndWideResponses_Succeed()
    {
        Assert.True(FirmwareCodec.TryParseHandshake([0, 0x80, 0x22, 0, 0, 0, 0, 0, 0], out byte baseline));
        Assert.Equal(0x22, baseline);

        Assert.True(FirmwareCodec.TryParseHandshake([0, 0x80, 0x14, 0, 0, 0, 0, 0], out byte shortPayload));
        Assert.Equal(0x14, shortPayload);

        Assert.True(FirmwareCodec.TryParseHandshake([0x80, 0x16, 0, 0, 0, 0, 0, 0], out byte firstIndex));
        Assert.Equal(0x16, firstIndex);

        Assert.True(FirmwareCodec.TryParseHandshake([1, 0x80, 0x20, 0, 0, 0, 0, 0, 0], out byte echoedId));
        Assert.Equal(0x20, echoedId);

        var wide = new byte[16];
        wide[1] = 0x80;
        wide[2] = 0x12;
        Assert.True(FirmwareCodec.TryParseHandshake(wide, out byte wideVersion));
        Assert.Equal(0x12, wideVersion);
    }

    [Fact]
    public void TryParseHandshake_RejectsMissingCommandInvalidVersionAndShortInput()
    {
        Assert.False(FirmwareCodec.TryParseHandshake([0, 0x81, 0x22, 0, 0, 0, 0, 0, 0], out _));
        Assert.False(FirmwareCodec.TryParseHandshake([0, 0x80, 0, 0, 0, 0, 0, 0, 0], out _));
        Assert.False(FirmwareCodec.TryParseHandshake([0, 0x80, 0xFF, 0, 0, 0, 0, 0, 0], out _));
        Assert.False(FirmwareCodec.TryParseHandshake([0, 0x80], out _));
        Assert.False(FirmwareCodec.TryParseHandshake([0x80], out _));
        Assert.False(FirmwareCodec.TryParseHandshake([0, 0, 0x80, 0x22, 0, 0, 0, 0, 0], out _));
    }

    [Fact]
    public void ParseLighting_BaselineFieldsUnchanged()
    {
        var lighting = FirmwareCodec.ParseLighting([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        Assert.True(lighting.Valid);
        Assert.Equal(2, lighting.ModeKind);
        Assert.Equal(3, lighting.EffectCode);
        Assert.Equal(5, lighting.Speed);
        Assert.Equal(50, lighting.Brightness);
        Assert.Equal(2, lighting.DirectionByte);
        Assert.Equal(5, lighting.RawSpeedByte);
        Assert.Equal(25, lighting.RawBrightnessByte);
    }

    [Fact]
    public void ParseLighting_AcceptsFirstIndexEchoedReportIdAndWideBuffer()
    {
        var firstIndex = FirmwareCodec.ParseLighting([0x88, 2, 3, 5, 25, 8, 2]);
        Assert.True(firstIndex.Valid);
        Assert.Equal(3, firstIndex.EffectCode);
        Assert.Equal(50, firstIndex.Brightness);

        var echoedId = FirmwareCodec.ParseLighting([1, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        Assert.True(echoedId.Valid);
        Assert.Equal(3, echoedId.EffectCode);
        Assert.Equal(2, echoedId.DirectionByte);

        var wide = new byte[16];
        wide[0] = 1;
        wide[1] = 0x88;
        wide[2] = 2;
        wide[3] = 3;
        wide[4] = 5;
        wide[5] = 25;
        wide[6] = 8;
        wide[7] = 2;
        var wideLighting = FirmwareCodec.ParseLighting(wide);
        Assert.True(wideLighting.Valid);
        Assert.Equal(3, wideLighting.EffectCode);
    }

    [Fact]
    public void ParseLighting_ModeOneAndInvalidInputs()
    {
        var modeOne = FirmwareCodec.ParseLighting([1, 0x88, 1, 0, 0, 0, 0, 0, 0]);
        Assert.True(modeOne.Valid);
        Assert.Equal(1, modeOne.ModeKind);

        Assert.False(FirmwareCodec.ParseLighting([0, 0x89, 2, 3, 5, 25, 8, 2, 0]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 2, 3, 5, 25, 8]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 2, 0, 5, 25, 8, 2, 0]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 2, 255, 5, 25, 8, 2, 0]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 2, 3, 11, 25, 8, 2, 0]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 2, 3, 5, 101, 8, 2, 0]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 2, 3, 5, 25, 10, 2, 0]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 2, 2, 5, 25, 8, 5, 0]).Valid);
        Assert.False(FirmwareCodec.ParseLighting([0, 0x88, 3, 3, 5, 25, 8, 2, 0]).Valid);
    }

    [Fact]
    public void FeatureRequests_UseRequestedLengthAndKeepBaselineBytes()
    {
        Assert.Equal(new byte[] { 0, 0x80, 0, 0, 0, 0, 0, 0, 0 }, FirmwareCodec.HandshakeRequest());
        Assert.Equal(new byte[] { 0, 0x88, 0, 0, 0, 0, 0, 0, 0 }, FirmwareCodec.ReadLightingRequest());

        foreach (int length in new[] { 8, 9, 16 })
        {
            var handshake = FirmwareCodec.HandshakeRequest(length);
            Assert.Equal(length, handshake.Length);
            Assert.Equal(0, handshake[0]);
            Assert.Equal(0x80, handshake[1]);
            Assert.All(handshake[2..], b => Assert.Equal(0, b));

            var lighting = FirmwareCodec.ReadLightingRequest(length);
            Assert.Equal(length, lighting.Length);
            Assert.Equal(0, lighting[0]);
            Assert.Equal(0x88, lighting[1]);
            Assert.All(lighting[2..], b => Assert.Equal(0, b));
        }

        var custom = FirmwareCodec.FeatureRequest(0x12, 8);
        Assert.Equal(8, custom.Length);
        Assert.Equal(0, custom[0]);
        Assert.Equal(0x12, custom[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCodec.FeatureRequest(0x12, 1));
    }

    [Fact]
    public void Enumeration_AcceptsBoundedFeatureReportLengthAndPrefersNineBytes()
    {
        var nine = TongfangTestData.Descriptor(featureLen: 9);
        var sixteen = TongfangTestData.Descriptor(featureLen: 16);
        var narrow = TongfangTestData.Descriptor(featureLen: 4);

        Assert.Null(HidKeyboardScoring.ExclusionReason(nine.VendorId, nine.ProductId, nine.UsagePage, nine.Usage, nine.FeatureReportLength));
        Assert.Null(HidKeyboardScoring.ExclusionReason(sixteen.VendorId, sixteen.ProductId, sixteen.UsagePage, sixteen.Usage, sixteen.FeatureReportLength));
        Assert.NotNull(HidKeyboardScoring.ExclusionReason(narrow.VendorId, narrow.ProductId, narrow.UsagePage, narrow.Usage, narrow.FeatureReportLength));

        Assert.True(HidKeyboardScoring.IsPerKeyCandidate(sixteen));
        Assert.False(HidKeyboardScoring.IsPerKeyCandidate(narrow));
        Assert.True(HidKeyboardScoring.Score(nine.ProductId, nine.UsagePage, nine.InterfaceNumber, nine.OutputReportLength, nine.FeatureReportLength)
            > HidKeyboardScoring.Score(sixteen.ProductId, sixteen.UsagePage, sixteen.InterfaceNumber, sixteen.OutputReportLength, sixteen.FeatureReportLength));

        var channels = TongfangTestData.Channels(nine, sixteen);
        Assert.Equal(2, channels.PerKeyCandidates.Count);
        Assert.Equal(9, channels.PerKeyCandidates[0].FeatureReportLength);
        Assert.Equal(16, channels.PerKeyCandidates[1].FeatureReportLength);
    }

    [Fact]
    public void Keyboard_WithSixteenByteFeatureReport_UsesDescriptorLengthAndEchoedReportId()
    {
        using var marker = new TempMarkerScope();
        var descriptor = TongfangTestData.Descriptor(featureLen: 16);
        var channel = new FakeHidChannel(descriptor);

        var handshake = new byte[16];
        handshake[0] = 1;
        handshake[1] = 0x80;
        handshake[2] = 0x22;
        channel.FeatureResponses.Enqueue(handshake);

        var lighting = new byte[16];
        lighting[0] = 1;
        lighting[1] = 0x88;
        lighting[2] = 2;
        lighting[3] = 3;
        lighting[4] = 5;
        lighting[5] = 25;
        lighting[6] = 8;
        lighting[7] = 2;
        channel.FeatureResponses.Enqueue(lighting);

        Assert.True(TongfangKeyboard.TryCreate(channel, TongfangTestData.Channels(descriptor), out var keyboard, out string failure), failure);
        using var disposable = keyboard!;
        Assert.Equal(0x22, keyboard!.FirmwareVersion);
        Assert.True(keyboard.InitialLighting.Valid);
        Assert.Equal(3, keyboard.InitialLighting.EffectCode);
        Assert.Equal(50, keyboard.InitialLighting.Brightness);

        var writes = channel.SnapshotFeatureWrites();
        Assert.Equal(16, writes[0].Length);
        Assert.Equal(0x80, writes[0][1]);
        Assert.Equal(16, writes[1].Length);
        Assert.Equal(0x88, writes[1][1]);
        Assert.Equal(new[] { 16, 16 }, channel.FeatureReadLengths);

        channel.FeatureResponses.Enqueue(lighting);
        Assert.True(keyboard.RefreshFirmwareLighting());
        Assert.Equal(16, channel.FeatureReadLengths[2]);
    }

    [Fact]
    public void Keyboard_WithEightByteFeatureReportAndCommandAtIndexZero_Succeeds()
    {
        var descriptor = TongfangTestData.Descriptor(featureLen: 8);
        var channel = new FakeHidChannel(descriptor);
        channel.FeatureResponses.Enqueue([0x80, 0x14, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue([0x88, 2, 3, 5, 25, 8, 2, 0]);

        Assert.True(TongfangKeyboard.TryCreate(channel, TongfangTestData.Channels(descriptor), out var keyboard, out string failure), failure);
        using var disposable = keyboard!;
        Assert.Equal(0x14, keyboard!.FirmwareVersion);
        Assert.True(keyboard.InitialLighting.Valid);
        Assert.Equal(3, keyboard.InitialLighting.EffectCode);
        Assert.Equal(new[] { 8, 8 }, channel.FeatureReadLengths);

        var writes = channel.SnapshotFeatureWrites();
        Assert.Equal(8, writes[0].Length);
        Assert.Equal(0x80, writes[0][1]);
        Assert.Equal(8, writes[1].Length);
        Assert.Equal(0x88, writes[1][1]);
    }

    [Fact]
    public void Keyboard_WithOutOfRangeFeatureReportLength_FailsWithExplicitReason()
    {
        var descriptor = TongfangTestData.Descriptor(featureLen: 4);
        var channel = new FakeHidChannel(descriptor);

        Assert.False(TongfangKeyboard.TryCreate(channel, TongfangTestData.Channels(descriptor), out var keyboard, out string failure));
        Assert.Null(keyboard);
        Assert.Contains("Feature 报告长度", failure);
        Assert.Empty(channel.FeatureWrites);
        Assert.Empty(channel.FeatureReadLengths);
    }

    [Fact]
    public void Keyboard_WithInvalidOutputReportLength_FailsWithExplicitReason()
    {
        var descriptor = TongfangTestData.Descriptor(outLen: 1);
        var channel = new FakeHidChannel(descriptor);

        Assert.False(TongfangKeyboard.TryCreate(channel, TongfangTestData.Channels(descriptor), out var keyboard, out string failure));
        Assert.Null(keyboard);
        Assert.Contains("Output 报告长度", failure);
        Assert.Empty(channel.FeatureWrites);
        Assert.Empty(channel.FeatureReadLengths);
    }

    [Fact]
    public void FeatureWrites_UseRequestedLengthAndKeepBaselineBytes()
    {
        Assert.Equal(new byte[] { 0, 0x12, 0, 3, 0, 0, 0, 0, 0 }, FirmwareCodec.InitFeature());
        Assert.Equal(new byte[] { 0, 0x12, 0, 0, 8, 0, 0, 0, 0 }, FirmwareCodec.FrameFeature());

        foreach (int length in new[] { 8, 9, 16 })
        {
            var init = FirmwareCodec.InitFeature(length);
            Assert.Equal(length, init.Length);
            Assert.Equal(0, init[0]);
            Assert.Equal(0x12, init[1]);
            Assert.Equal(0, init[2]);
            Assert.Equal(3, init[3]);
            Assert.All(init[4..], b => Assert.Equal(0, b));

            var frame = FirmwareCodec.FrameFeature(length);
            Assert.Equal(length, frame.Length);
            Assert.Equal(0, frame[0]);
            Assert.Equal(0x12, frame[1]);
            Assert.Equal(8, frame[4]);
            Assert.All(frame[5..], b => Assert.Equal(0, b));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCodec.InitFeature(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCodec.FrameFeature(4));
    }

    [Fact]
    public void EffectWrites_UseRequestedFeatureAndOutputLengths()
    {
        var lighting = new FirmwareLightingReadback(true, 2, 3, 5, 50, 2, 5, 25);
        foreach (int featureLength in new[] { 8, 9, 16 })
        {
            var effect = FirmwareCodec.BuildEffectWrites(3, 50, 5, 1, null, persist: true, firmwareVersion: 0x22,
                featureReportLength: featureLength, outputReportLength: 33);
            Assert.Equal(10, effect.Count);
            Assert.All(effect, w => Assert.Equal(w.Output ? 33 : featureLength, w.Data.Length));
            Assert.Equal(1, effect.Count(w => w.Output));
            Assert.All(effect[1].Data, b => Assert.Equal(0, b));
            Assert.Equal(0x12, effect[0].Data[1]);
            Assert.Equal(0x14, effect[2].Data[1]);
            Assert.Equal(8, effect[^1].Data[1]);
            Assert.Equal(3, effect[^1].Data[3]);
            if (featureLength >= 9) Assert.Equal(1, effect[^1].Data[8]);

            var preserved = FirmwareCodec.BuildPreservedWrites(lighting, null, persist: false, firmwareVersion: 0x22,
                featureReportLength: featureLength, outputReportLength: 33);
            Assert.Equal(10, preserved.Count);
            Assert.All(preserved, w => Assert.Equal(w.Output ? 33 : featureLength, w.Data.Length));
            Assert.Equal(8, preserved[^1].Data[1]);
            Assert.Equal(3, preserved[^1].Data[3]);
        }

        var custom = FirmwareCodec.BuildCustomFrameWrites(TongfangTestData.Frame(), 100, persist: true,
            featureReportLength: 16, outputReportLength: 33);
        Assert.Equal(20, custom.Count);
        Assert.Equal(17, custom.Count(w => w.Output));
        Assert.All(custom, w => Assert.Equal(w.Output ? 33 : 16, w.Data.Length));
        Assert.Equal(0x12, custom[3].Data[1]);
        Assert.Equal(8, custom[3].Data[4]);
    }

    [Fact]
    public void SplitChunk_DerivesChunkCountFromOutputReportLength()
    {
        Assert.Equal(8, TongfangFrameTransmit.GetChunkCount(65));
        Assert.Equal(64, TongfangFrameTransmit.GetChunkCount(9));
        Assert.Equal(32, TongfangFrameTransmit.GetChunkCount(17));
        Assert.Equal(16, TongfangFrameTransmit.GetChunkCount(33));
        Assert.Equal(16, TongfangFrameTransmit.GetChunkCount(34));
        Assert.Equal(1, TongfangFrameTransmit.GetChunkCount(513));
        Assert.Throws<ArgumentOutOfRangeException>(() => TongfangFrameTransmit.GetChunkCount(1));

        var frame = TongfangTestData.Frame();
        int outputLength = 34;
        int chunkCount = TongfangFrameTransmit.GetChunkCount(outputLength);
        var report = new byte[outputLength];
        for (int chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            TongfangFrameTransmit.SplitChunk(frame, chunkIndex, report, outputLength);
            int offset = chunkIndex * (outputLength - 1);
            int take = Math.Min(outputLength - 1, TongfangIds.FrameSize - offset);
            Assert.Equal(0, report[0]);
            Assert.Equal(frame.AsSpan(offset, take).ToArray(), report[1..(1 + take)]);
            Assert.All(report[(1 + take)..], b => Assert.Equal(0, b));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => TongfangFrameTransmit.SplitChunk(frame, chunkCount, report, outputLength));
        Assert.Throws<ArgumentException>(() => TongfangFrameTransmit.SplitChunk(frame, 0, new byte[33], outputLength));

        var legacyReport = new byte[65];
        for (int chunkIndex = 0; chunkIndex < 8; chunkIndex++)
        {
            TongfangFrameTransmit.SplitChunk(frame, chunkIndex, legacyReport);
            Assert.Equal(0, legacyReport[0]);
            Assert.Equal(frame.AsSpan(chunkIndex * 64, 64).ToArray(), legacyReport[1..]);
        }
    }

    [Fact]
    public void BaselineWriteBuilders_MatchExplicitBaselineLengths()
    {
        var frame = TongfangTestData.Frame();
        var lighting = new FirmwareLightingReadback(true, 2, 3, 5, 50, 2, 5, 25);

        AssertSameWrites(FirmwareCodec.BuildEnterSoftwareModeWrites(),
            FirmwareCodec.BuildEnterSoftwareModeWrites(TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength));
        AssertSameWrites(FirmwareCodec.BuildCustomFrameWrites(frame, 100, true),
            FirmwareCodec.BuildCustomFrameWrites(frame, 100, true, TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength));
        AssertSameWrites(FirmwareCodec.BuildEffectWrites(3, 50, 5, 1, null, true, 0x22),
            FirmwareCodec.BuildEffectWrites(3, 50, 5, 1, null, true, 0x22, TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength));
        AssertSameWrites(FirmwareCodec.BuildPreservedWrites(lighting, null, false, 0x22),
            FirmwareCodec.BuildPreservedWrites(lighting, null, false, 0x22, TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength));

        var enter = FirmwareCodec.BuildEnterSoftwareModeWrites();
        Assert.Equal(3, enter.Count);
        Assert.All(enter, w => Assert.Equal(w.Output ? 65 : 9, w.Data.Length));
        var custom = FirmwareCodec.BuildCustomFrameWrites(frame, 100, true);
        Assert.Equal(12, custom.Count);
        Assert.All(custom, w => Assert.Equal(w.Output ? 65 : 9, w.Data.Length));
        Assert.Equal(new byte[] { 0, 0x12, 0, 3, 0, 0, 0, 0, 0 }, custom[0].Data);
        Assert.Equal(new byte[] { 0, 0x12, 0, 0, 8, 0, 0, 0, 0 }, custom[3].Data);
        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCodec.BuildEnterSoftwareModeWrites(9, 1));
    }

    [Fact]
    public void Keyboard_WithSixteenByteFeatureAndThirtyThreeByteOutput_UsesDescriptorLengthsForWrites()
    {
        using var marker = new TempMarkerScope();
        var descriptor = TongfangTestData.Descriptor(featureLen: 16, outLen: 33);
        var channel = new FakeHidChannel(descriptor);
        var handshake = new byte[16];
        handshake[1] = 0x80;
        handshake[2] = 0x22;
        var lighting = new byte[16];
        lighting[1] = 0x88;
        lighting[2] = 2;
        lighting[3] = 3;
        lighting[4] = 5;
        lighting[5] = 25;
        lighting[6] = 8;
        lighting[7] = 2;
        channel.FeatureResponses.Enqueue(handshake);
        channel.FeatureResponses.Enqueue(lighting);
        channel.FeatureResponses.Enqueue(lighting);

        Assert.True(TongfangKeyboard.TryCreate(channel, TongfangTestData.Channels(descriptor), out var keyboard, out string failure), failure);
        using var disposable = keyboard!;
        Assert.True(keyboard!.BeginSoftwareStreaming());
        Assert.All(channel.SnapshotFeatureWrites(), w => Assert.Equal(16, w.Length));
        Assert.All(channel.SnapshotOutputWrites(), w => Assert.Equal(33, w.Length));

        channel.FeatureWrites.Clear();
        channel.OutputWrites.Clear();
        var frame = TongfangTestData.Frame();
        Assert.True(keyboard.WriteSoftwareFrame(frame));

        var features = channel.SnapshotFeatureWrites();
        Assert.Equal(2, features.Length);
        Assert.All(features, w => Assert.Equal(16, w.Length));
        Assert.Equal(0x12, features[0][1]);
        Assert.Equal(8, features[0][4]);
        Assert.Equal(51, features[1][3]);

        var outputs = channel.SnapshotOutputWrites();
        Assert.Equal(16, outputs.Length);
        var reassembled = new byte[TongfangIds.FrameSize];
        for (int i = 0; i < outputs.Length; i++)
        {
            Assert.Equal(33, outputs[i].Length);
            Assert.Equal(0, outputs[i][0]);
            outputs[i].AsSpan(1).CopyTo(reassembled.AsSpan(i * 32));
        }
        Assert.Equal(frame, reassembled);
    }

    private static void AssertSameWrites(List<HidWrite> expected, List<HidWrite> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Output, actual[i].Output);
            Assert.Equal(expected[i].Data, actual[i].Data);
        }
    }
}

public class TongfangDeviceTests
{
    [Fact]
    public void FrameEncoder_MapsLayoutByIdToOffsetsAndMirrors()
    {
        var sourceLayout = TestLayouts.Generic();
        var layout = new KeyboardLayout
        {
            Id = sourceLayout.Id,
            Name = sourceLayout.Name,
            Width = sourceLayout.Width,
            Height = sourceLayout.Height,
            Zones = sourceLayout.Zones,
            Leds = sourceLayout.Leds,
            Mirrors = new Dictionary<int, int[]> { [5] = [29], [341] = [317] },
        };
        var encoder = new TongfangFrameEncoder(layout);
        Assert.Equal(99, encoder.MappedKeyCount);

        var pixels = new LinearRgba[layout.Leds.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = LinearRgba.FromRgb(new RgbColor((byte)i, (byte)(i + 1), (byte)(i + 2), 255));
        var frame = new byte[TongfangIds.FrameSize];
        Array.Fill(frame, (byte)0xEE);
        int mapped = encoder.EncodePerKey(pixels, frame);
        Assert.Equal(99, mapped);

        int IndexOf(string id) => Array.FindIndex(layout.Leds, l => l.Id == id);
        void Expect(string id, int offset)
        {
            var c = pixels[IndexOf(id)].ToPwm();
            Assert.Equal(new[] { c.R, c.G, c.B }, frame[offset..(offset + 3)]);
        }
        Expect("Esc", 21);
        Expect("A", 57);
        Expect("Space", 169);
        Expect("Menu", 265);
        Expect("Enter", 345);
        Expect("Backslash", 349);
        Expect("ShiftL", 5);
        Expect("ShiftR", 341);
        Expect("Right", 361);
        var shift = pixels[IndexOf("ShiftL")].ToPwm();
        Assert.Equal(new[] { shift.R, shift.G, shift.B }, frame[29..32]);
        var shiftR = pixels[IndexOf("ShiftR")].ToPwm();
        Assert.Equal(new[] { shiftR.R, shiftR.G, shiftR.B }, frame[317..320]);
        Assert.Throws<ArgumentException>(() => encoder.EncodePerKey(pixels, new byte[511]));
    }

    [Fact]
    public void OutputPipeline_DownsamplesForFourZoneAndOneZone()
    {
        var layout = TestLayouts.Generic();
        var pixels = new LinearRgba[layout.Leds.Length];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = LinearRgba.FromRgb(new RgbColor((byte)(i * 2), (byte)(255 - i), (byte)(i * 3 % 255), 255));

        var four = new RecordingZoneSink();
        var fourPipeline = new TongfangOutputPipeline(layout, HwCapability.FourZone, null, four);
        Assert.True(fourPipeline.Submit(pixels));
        Assert.Equal(HwCapability.FourZone, four.Capability);
        var expectedFour = new LinearRgba[4];
        ZoneDownsampler.Downsample(pixels, layout, 4, expectedFour);
        Assert.Equal(expectedFour, four.LastZones);

        var one = new RecordingZoneSink();
        var onePipeline = new TongfangOutputPipeline(layout, HwCapability.OneZone, null, one);
        Assert.True(onePipeline.Submit(pixels));
        Assert.Equal(HwCapability.OneZone, one.Capability);
        var expectedOne = new LinearRgba[1];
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

    [Fact]
    public void Keyboard_SwitchPreset_UpdatesRetainedReadbackForNextHandBack()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;

        Assert.True(keyboard.SwitchPreset("fw-9", persist: false));
        Assert.Equal("fw-9", keyboard.State.ActivePreset);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 9, 5, 25, 8, 2, 0 });
        int mark = channel.FeatureWrites.Count;

        Assert.True(keyboard.HandBackToFirmware());
        var writes = channel.FeatureWrites.Skip(mark).ToList();
        Assert.Contains(writes, w => IsEffectFrame(w, 9));
        Assert.DoesNotContain(writes, w => IsEffectFrame(w, 3) || IsEffectFrame(w, 2) || IsEffectFrame(w, 1));
        Assert.Equal("fw-9", keyboard.State.ActivePreset);
    }

    [Fact]
    public void Keyboard_SaveStaticFrame_PersistTrue_HandBackReplaysFullCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        int mark = channel.FeatureWrites.Count;
        var frame = TongfangTestData.Frame();

        Assert.True(keyboard.SaveStaticFrame(frame, persist: true));
        Assert.Equal("fw-51", keyboard.State.ActivePreset);
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Contains(channel.FeatureWrites.Skip(mark), w => IsEffectFrame(w, 51) && w[8] == 1);

        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 51, 0, 25, 8, 0, 0 });
        int handBackMark = channel.FeatureWrites.Count;
        int outputMark = channel.OutputWrites.Count;
        Assert.True(keyboard.HandBackToFirmware());
        var handback = channel.FeatureWrites.Skip(handBackMark).ToList();
        Assert.Contains(handback, w => IsEffectFrame(w, 51) && w[8] == 0);
        Assert.DoesNotContain(handback, w => IsEffectFrame(w, 2) || IsEffectFrame(w, 0));
        var chunks = channel.OutputWrites.Skip(outputMark).ToList();
        Assert.Equal(9, chunks.Count);
        Assert.Equal(new byte[65], chunks[0]);
        var replayed = chunks.Skip(1).SelectMany(c => c[1..]).ToArray();
        Assert.Equal(frame, replayed);
        Assert.Equal("fw-51", keyboard.State.ActivePreset);
    }

    [Fact]
    public void Keyboard_SaveStaticFrame_NonPersist_HandBackStillFallsBackToNativePreset()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;

        Assert.True(keyboard.SaveStaticFrame(TongfangTestData.Frame(), persist: false));
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 2, 5, 25, 8, 1, 0 });
        int mark = channel.FeatureWrites.Count;
        Assert.True(keyboard.HandBackToFirmware());
        var handback = channel.FeatureWrites.Skip(mark).ToList();
        Assert.Contains(handback, w => IsEffectFrame(w, 2));
        Assert.DoesNotContain(handback, w => IsEffectFrame(w, 51));
        Assert.Equal("fw-2", keyboard.State.ActivePreset);
    }

    [Fact]
    public void Keyboard_HandBack_WhenPersistedCustomReplayVerificationFails_FallsBackToNativePresetWithLog()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        var logs = new List<string>();
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel, logs.Add);
        var keyboard = result.Keyboard!;

        Assert.True(keyboard.SaveStaticFrame(TongfangTestData.Frame(), persist: true));
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 0x33, 0, 0, 0, 0, 0, 0 });
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 2, 5, 25, 8, 1, 0 });
        int mark = channel.FeatureWrites.Count;
        Assert.True(keyboard.HandBackToFirmware());
        var handback = channel.FeatureWrites.Skip(mark).ToList();
        int replayIndex = handback.FindIndex(w => IsEffectFrame(w, 51) && w[8] == 0);
        int fallbackIndex = handback.FindIndex(w => IsEffectFrame(w, 2) && w[8] == 0);
        Assert.True(replayIndex >= 0);
        Assert.True(fallbackIndex > replayIndex);
        Assert.Equal("fw-2", keyboard.State.ActivePreset);
        Assert.Contains(logs, l => l.Contains("回退默认固件灯效"));
    }

    [Fact]
    public void Keyboard_SwitchPreset_PersistTrue_ClearsPersistedCustomFrameMemory()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;

        Assert.True(keyboard.SaveStaticFrame(TongfangTestData.Frame(), persist: true));
        Assert.True(keyboard.SwitchPreset("fw-9", persist: true));
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 9, 5, 25, 8, 2, 0 });
        Assert.True(keyboard.BeginSoftwareStreaming());
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 51, 0, 25, 8, 0, 0 });
        Assert.True(keyboard.RefreshFirmwareLighting());
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 2, 5, 25, 8, 1, 0 });
        int mark = channel.FeatureWrites.Count;
        Assert.True(keyboard.HandBackToFirmware());
        var handback = channel.FeatureWrites.Skip(mark).ToList();
        Assert.Contains(handback, w => IsEffectFrame(w, 2));
        Assert.DoesNotContain(handback, w => IsEffectFrame(w, 51));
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
    public void Keyboard_HandBack_ValidationFailure_KeepsStreamingStateForRetry()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 });
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());

        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 51, 5, 25, 8, 2, 0 });
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 51, 5, 25, 8, 2, 0 });
        Assert.False(keyboard.HandBackToFirmware());
        Assert.False(keyboard.Faulted);
        Assert.True(keyboard.SoftwareStreaming);

        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 2, 5, 25, 8, 2, 0 });
        Assert.True(keyboard.HandBackToFirmware());
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Equal("fw-2", keyboard.State.ActivePreset);
    }

    [Fact]
    public void Keyboard_HandBackBestEffort_ClearsFaultedState()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 });
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());
        channel.FailWrites = true;
        Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame()));
        Assert.True(keyboard.Faulted);
        channel.FailWrites = false;
        Assert.True(keyboard.HandBackBestEffort());
        Assert.False(keyboard.Faulted);
        Assert.False(keyboard.SoftwareStreaming);
    }

    [Fact]
    public void Keyboard_WriteFailureReadbackSoftwareMarker_RestoresSoftwareState()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 });
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());
        Assert.True(keyboard.WriteSoftwareFrame(TongfangTestData.Frame()));

        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 0x33, 0x00, 25, 0, 0, 0 });
        channel.FailWrites = true;
        Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame(1)));

        Assert.False(keyboard.Faulted);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal(DeviceControlState.SoftwareActive, keyboard.ControlState);

        channel.FailWrites = false;
        Assert.True(keyboard.WriteSoftwareFrame(TongfangTestData.Frame(2)));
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
    public void BeginSoftwareStreaming_WhenRefreshInvalid_StillEntersSoftwareStream()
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

        Assert.True(keyboard.BeginSoftwareStreaming());
        Assert.True(keyboard.SoftwareStreaming);
        Assert.True(TongfangModeMarker.Exists);
        Assert.Contains(channel.FeatureWrites, w => IsEffectFrame(w, 51));
        Assert.DoesNotContain(channel.FeatureWrites, w => IsEffectFrame(w, 3));

        var recovered = new FakeHidChannel(descriptor);
        TongfangModeMarker.TrySelfHeal(null, _ => recovered, () => [descriptor]);
        Assert.Contains(recovered.FeatureWrites, w => IsEffectFrame(w, 3));
        Assert.DoesNotContain(recovered.FeatureWrites, w => IsEffectFrame(w, 51));
        Assert.False(TongfangModeMarker.Exists);
    }

    [Fact]
    public void BeginSoftwareStreaming_WhenSoftwareOffMarkerCarriesNativeEffect_StillEnters()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = new FakeHidChannel(descriptor);
        channel.FeatureResponses.Enqueue([0, 0x80, 0x22, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        channel.FeatureResponses.Enqueue([0, 0x88, 0, 0x0E, 0xF0, 0x28, 0x08, 0, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        channel.FeatureWrites.Clear();

        Assert.True(keyboard.BeginSoftwareStreaming());
        Assert.Contains(channel.FeatureWrites, w => IsEffectFrame(w, 51));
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
            Assert.True(HidLeaseSharedDirectory.TryEnsureExists(dir, out string? error));
            Assert.Null(error);
            Assert.True(HidLeaseSharedDirectory.GrantsUsersFileWrite(dir));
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

    [Fact]
    public void RefreshFirmwareLighting_InvalidResponsesPauseIoAfterThreshold()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = new FakeHidChannel(descriptor);
        channel.FeatureResponses.Enqueue([0, 0x80, 0x22, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        for (int i = 0; i < 20; i++) channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 11, 25, 8, 2, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        int featureBefore = channel.FeatureCalls;
        int readBefore = channel.FeatureReadLengths.Count;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) Assert.False(keyboard.RefreshFirmwareLighting());
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 500);
        Assert.Equal(3, channel.FeatureCalls - featureBefore);
        Assert.Equal(3, channel.FeatureReadLengths.Count - readBefore);
        Assert.False(keyboard.Faulted);
    }

    [Fact]
    public void RefreshFirmwareLighting_ValidResponseResetsFailureCount()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = new FakeHidChannel(descriptor);
        var valid = new byte[] { 0, 0x88, 2, 3, 5, 25, 8, 2, 0 };
        var invalid = new byte[] { 0, 0x88, 2, 3, 11, 25, 8, 2, 0 };
        channel.FeatureResponses.Enqueue([0, 0x80, 0x22, 0, 0, 0, 0, 0, 0]);
        channel.FeatureResponses.Enqueue(valid);
        channel.FeatureResponses.Enqueue(invalid);
        channel.FeatureResponses.Enqueue(invalid);
        channel.FeatureResponses.Enqueue(valid);
        channel.FeatureResponses.Enqueue(invalid);
        channel.FeatureResponses.Enqueue(invalid);
        channel.FeatureResponses.Enqueue(valid);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        int featureBefore = channel.FeatureCalls;

        Assert.False(keyboard.RefreshFirmwareLighting());
        Assert.False(keyboard.RefreshFirmwareLighting());
        Assert.True(keyboard.RefreshFirmwareLighting());
        Assert.False(keyboard.RefreshFirmwareLighting());
        Assert.False(keyboard.RefreshFirmwareLighting());
        Assert.True(keyboard.RefreshFirmwareLighting());

        Assert.Equal(6, channel.FeatureCalls - featureBefore);
        Assert.False(keyboard.Faulted);
    }

    [Fact]
    public void RefreshFirmwareLighting_IoFailureStillFaults()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        channel.FailFeatures = true;

        Assert.False(keyboard.RefreshFirmwareLighting());
        Assert.True(keyboard.Faulted);
    }

    [Fact]
    public void AbandonedChannel_KeyboardRefusesIoAndReportsAbandoned()
    {
        using var marker = new TempMarkerScope();
        var descriptor = UniqueDescriptor();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var probe = TongfangProbe.Probe(TongfangTestData.Channels(descriptor), null, null, _ => channel);
        var keyboard = probe.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());
        int featureCalls = channel.FeatureCalls;
        int writeCalls = channel.WriteCalls;
        int openCalls = channel.OpenCalls;

        channel.IsAbandoned = true;
        Assert.True(keyboard.IsChannelAbandoned);
        Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame()));
        Assert.True(keyboard.Faulted);
        Assert.False(keyboard.BeginSoftwareStreaming());
        Assert.False(keyboard.ReenterSoftwareStreaming());
        Assert.False(keyboard.RefreshFirmwareLighting());
        Assert.False(keyboard.HandBackToFirmware());
        Assert.False(keyboard.HandBackBestEffort());

        Assert.Equal(featureCalls, channel.FeatureCalls);
        Assert.Equal(writeCalls, channel.WriteCalls);
        Assert.Equal(openCalls, channel.OpenCalls);
    }

    [Fact]
    public void TongfangHidFilter_MatchesVendorCaseInsensitively()
    {
        Assert.True(TongfangHidFilter.Matches(@"\\?\hid#vid_048d&pid_600b&mi_01&col01#7&1a2b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}"));
        Assert.True(TongfangHidFilter.Matches(@"\\?\hid#VID_048D&pid_600b#2"));
        Assert.False(TongfangHidFilter.Matches(@"\\?\hid#vid_046d&pid_c52b&mi_00#7&1a2b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}"));
        Assert.False(TongfangHidFilter.Matches(@"\\?\hid#vid_048e&pid_600b#2"));
        Assert.True(TongfangHidFilter.Matches(@"\\?\hid#vid_zzzz&pid_600b#2"));
        Assert.True(TongfangHidFilter.Matches(@"\\?\usb#other-device"));
    }

    [Fact]
    public void PollReadback_AdoptsHardwareBrightness_ForBothSoftwareMarkers()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());

        channel.FeatureResponses.Enqueue([0, 0x88, 2, 0x33, 0x00, 40, 0, 0, 0]);
        Assert.Equal(DeviceProbeResult.BrightnessAdopted, keyboard.PollReadback(out int percent));
        Assert.Equal(80, percent);
        Assert.Equal(DeviceControlState.SoftwareActive, keyboard.ControlState);

        channel.FeatureResponses.Enqueue([0, 0x88, 2, 0x33, 0xF0, 12, 0, 0, 0]);
        Assert.Equal(DeviceProbeResult.BrightnessAdopted, keyboard.PollReadback(out percent));
        Assert.Equal(24, percent);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal((byte)0x33, keyboard.LastReadback.EffectId);
        Assert.Equal((byte)0xF0, keyboard.LastReadback.Speed);
    }

    [Fact]
    public void PowerSourceChange_IgnoresZeroBrightnessJitterWithinSettleWindow()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());

        keyboard.NotifyPowerSourceChanged();
        Assert.Equal(DeviceControlState.RecoveryPending, keyboard.ControlState);

        channel.FeatureResponses.Enqueue([0, 0x88, 2, 0x33, 0x00, 0, 0, 0, 0]);
        Assert.Equal(DeviceProbeResult.JitterIgnored, keyboard.Reconcile(out int percent));
        Assert.Equal(-1, percent);
        Assert.Equal(DeviceControlState.SoftwareActive, keyboard.ControlState);
        Assert.True(keyboard.SoftwareStreaming);

        channel.FeatureResponses.Enqueue([0, 0x88, 2, 0x33, 0x00, 30, 0, 0, 0]);
        Assert.Equal(DeviceProbeResult.BrightnessAdopted, keyboard.Reconcile(out percent));
        Assert.Equal(60, percent);
    }

    [Fact]
    public void PowerObservationWindow_IsIdleUntilOpened_ThenFiresAtFirstAndSecondDue()
    {
        var window = default(PowerObservationWindow);
        Assert.False(window.TryTakeDue(long.MaxValue));
        Assert.False(window.IsSettling(1));

        window.Open(1000);
        Assert.True(window.IsSettling(1000 + PowerObservationWindow.SettleMs - 1));
        Assert.False(window.IsSettling(1000 + PowerObservationWindow.SettleMs));
        Assert.False(window.TryTakeDue(1000 + PowerObservationWindow.FirstReconcileMs - 1));
        Assert.True(window.TryTakeDue(1000 + PowerObservationWindow.FirstReconcileMs));
        Assert.False(window.TryTakeDue(1000 + PowerObservationWindow.FirstReconcileMs + 1));
        Assert.True(window.TryTakeDue(1000 + PowerObservationWindow.SecondReconcileMs));
        Assert.False(window.TryTakeDue(1000 + PowerObservationWindow.SecondReconcileMs + 1000));
    }

    [Fact]
    public void PollReadback_ExternalEffect_YieldsControlWithoutRetaking()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());

        channel.FeatureResponses.Enqueue([0, 0x88, 2, 9, 5, 25, 8, 2, 0]);
        Assert.Equal(DeviceProbeResult.YieldedToFirmware, keyboard.PollReadback(out _));
        Assert.Equal(DeviceControlState.FirmwareActive, keyboard.ControlState);
        Assert.False(keyboard.SoftwareStreaming);

        int featureCalls = channel.FeatureCalls;
        int writeCalls = channel.WriteCalls;
        Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame()));
        Assert.Equal(featureCalls, channel.FeatureCalls);
        Assert.Equal(writeCalls, channel.WriteCalls);

        channel.FeatureResponses.Enqueue([0, 0x88, 2, 9, 5, 25, 8, 2, 0]);
        Assert.Equal(DeviceProbeResult.YieldedToFirmware, keyboard.Reconcile(out _));
        Assert.Equal(DeviceControlState.FirmwareActive, keyboard.ControlState);
    }

    [Fact]
    public void FailedWrite_WithoutReadback_MarksOutcomeUnknownAndBlocksBlindRetry()
    {
        using var marker = new TempMarkerScope();
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 3, 5, 25, 8, 2, 0]);
        using var result = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        var keyboard = result.Keyboard!;
        Assert.True(keyboard.BeginSoftwareStreaming());
        Assert.True(keyboard.WriteSoftwareFrame(TongfangTestData.Frame()));

        channel.FailWrites = true;
        Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame(1)));
        Assert.True(keyboard.Faulted);
        Assert.Equal(DeviceControlState.OutcomeUnknown, keyboard.ControlState);
        Assert.True(keyboard.OutcomeUnknown);

        int featureCalls = channel.FeatureCalls;
        int writeCalls = channel.WriteCalls;
        for (int i = 0; i < 5; i++) Assert.False(keyboard.WriteSoftwareFrame(TongfangTestData.Frame(2 + i)));
        Assert.Equal(featureCalls, channel.FeatureCalls);
        Assert.Equal(writeCalls, channel.WriteCalls);

        Assert.Equal(DeviceProbeResult.OutcomeUnknown, keyboard.Reconcile(out _));
        Assert.Equal(DeviceControlState.OutcomeUnknown, keyboard.ControlState);

        channel.FailWrites = false;
        channel.FeatureResponses.Enqueue([0, 0x88, 2, 0x33, 0x00, 30, 0, 0, 0]);
        Assert.Equal(DeviceProbeResult.BrightnessAdopted, keyboard.Reconcile(out int percent));
        Assert.Equal(60, percent);
        Assert.Equal(DeviceControlState.SoftwareActive, keyboard.ControlState);
        Assert.False(keyboard.Faulted);
        Assert.True(keyboard.WriteSoftwareFrame(TongfangTestData.Frame(9)));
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
    public LinearRgba[] LastZones { get; private set; } = Array.Empty<LinearRgba>();

    public void Write(ReadOnlySpan<LinearRgba> zones, HwCapability capability)
    {
        Capability = capability;
        LastZones = zones.ToArray();
    }
}

public class TongfangHardwareTests
{
    [SkippableFact]
    [Trait("Category", "Hardware")]
    public void RealDevice_ProbeIsSelfConsistent()
    {
        Skip.If(Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1",
            "硬件用例需设置 TOPLAPRGB_HW_TEST=1 并接入同方键盘");
        using var result = TongfangProbe.Probe(ec: new AcpiDriverEcReader());
        // 硬件用例必须 fail-closed：枚举或握手未通过直接判失败，避免未接管被当作通过。
        Assert.True(result.Found);
        Assert.Equal(result.LedCapability, result.Capabilities.Led);
        Assert.NotNull(result.Keyboard);
        var keyboard = result.Keyboard!;
        Assert.True(result.Capabilities.FirmwareSupported);
        Assert.Equal(keyboard.State.Presets.Count, result.Firmware.Presets.Count);
        Assert.True(keyboard.BeginSoftwareStreaming());
        Assert.True(keyboard.WriteSoftwareFrame(new byte[TongfangIds.FrameSize]));
        Assert.True(keyboard.HandBackToFirmware());
    }
}
