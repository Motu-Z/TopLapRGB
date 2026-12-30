using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using Xunit;

namespace TopLapRgb.Tests;

public class FirmwareParamsTests
{
    private static List<byte[]> ColorSlots(IEnumerable<byte[]> writes) =>
        writes.Where(w => w.Length >= 9 && w[1] == 0x14).ToList();

    private static byte[] EffectFrame(IEnumerable<byte[]> writes) =>
        Assert.Single(writes, w => w.Length >= 9 && w[1] == 0x08);

    private static byte[] SlotFrame(List<byte[]> frames, int slot) =>
        Assert.Single(frames, f => f[3] == slot);

    private static (TongfangProbeResult Probe, TongfangKeyboard Keyboard, FakeHidChannel Channel) CreateKeyboard(byte effect = 3)
    {
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: effect);
        var probe = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        return (probe, probe.Keyboard!, channel);
    }

    [Fact]
    public void FirmwareContract_DefaultsPreserveLegacyShape()
    {
        var preset = new FirmwarePreset("fw-1", "单色");
        Assert.False(preset.IsCustom);
        Assert.Equal(FirmwareColorBehavior.None, preset.ColorBehavior);
        Assert.False(preset.EditableColor);
        Assert.False(preset.HasSpeed);
        Assert.Equal(FirmwareDirectionKind.None, preset.DirectionKind);
        Assert.Null(preset.NameEn);

        var state = new FirmwareState(true, true, false, "fw-1", [preset]);
        Assert.Null(state.CurrentParams);

        var options = new FirmwareEffectParams();
        Assert.Null(options.Brightness);
        Assert.Null(options.Speed);
        Assert.Null(options.Direction);
        Assert.Null(options.Colors);

        Assert.False(NullFirmwareController.Instance.ApplyPreset("fw-1", options, false));
    }

    [Fact]
    public void Keyboard_PresetsExposeCatalogCapabilities()
    {
        var (probe, keyboard, _) = CreateKeyboard();
        using var probeLease = probe;
        var presets = keyboard.State.Presets;

        var single = Assert.Single(presets, p => p.Id == "fw-1");
        Assert.Equal(FirmwareColorBehavior.Single, single.ColorBehavior);
        Assert.True(single.EditableColor);
        Assert.False(single.HasSpeed);
        Assert.Equal(FirmwareDirectionKind.None, single.DirectionKind);
        Assert.Equal("Single", single.NameEn);

        var breathing = Assert.Single(presets, p => p.Id == "fw-2");
        Assert.Equal(FirmwareColorBehavior.Palette7, breathing.ColorBehavior);
        Assert.False(breathing.EditableColor);
        Assert.True(breathing.HasSpeed);
        Assert.Equal(FirmwareDirectionKind.None, breathing.DirectionKind);

        var wave = Assert.Single(presets, p => p.Id == "fw-3");
        Assert.True(wave.EditableColor);
        Assert.True(wave.HasSpeed);
        Assert.Equal(FirmwareDirectionKind.Wave4, wave.DirectionKind);

        var reactive = Assert.Single(presets, p => p.Id == "fw-4");
        Assert.Equal(FirmwareDirectionKind.Binary, reactive.DirectionKind);
        Assert.False(reactive.HasSpeed);
    }

    [Fact]
    public void Keyboard_ApplyPreset_WritesPaletteSpeedDirectionBrightnessAndUpdatesState()
    {
        var (probe, keyboard, channel) = CreateKeyboard();
        using var probeLease = probe;
        channel.FeatureWrites.Clear();
        var colors = Enumerable.Range(0, 7).Select(i => new RgbColor((byte)(10 + i * 20), (byte)(5 + i), (byte)(200 - i * 10))).ToArray();

        Assert.True(keyboard.ApplyPreset("fw-3", new FirmwareEffectParams(60, 9, 3, colors), persist: true));

        var writes = channel.SnapshotFeatureWrites().ToList();
        var effect = EffectFrame(writes);
        Assert.Equal(3, effect[3]);
        Assert.Equal(FirmwareCodec.SpeedByte(9), effect[4]);
        Assert.Equal(FirmwareCodec.BrightnessByte(60), effect[5]);
        Assert.Equal(8, effect[6]);
        Assert.Equal(3, effect[7]);
        Assert.Equal(1, effect[8]);

        var slots = ColorSlots(writes);
        Assert.Equal(7, slots.Count);
        for (int slot = 1; slot <= 7; slot++)
        {
            var frame = SlotFrame(slots, slot);
            var expected = colors[slot - 1];
            Assert.Equal(expected.R, frame[4]);
            Assert.Equal(expected.G, frame[5]);
            Assert.Equal(expected.B, frame[6]);
            Assert.Equal(1, frame[8]);
        }

        var state = keyboard.State;
        Assert.Equal("fw-3", state.ActivePreset);
        var current = Assert.IsType<FirmwareEffectParams>(state.CurrentParams);
        Assert.Equal(60, current.Brightness);
        Assert.Equal(FirmwareCodec.SpeedFromByte(FirmwareCodec.SpeedByte(9)), current.Speed);
        Assert.Equal(3, current.Direction);
        Assert.Equal(colors, current.Colors);
    }

    [Fact]
    public void Keyboard_ApplyPreset_CapsPaletteAtSevenColors()
    {
        var (probe, keyboard, channel) = CreateKeyboard();
        using var probeLease = probe;
        channel.FeatureWrites.Clear();
        var colors = Enumerable.Range(0, 8).Select(i => new RgbColor((byte)(20 + i * 10), (byte)(30 + i), (byte)(40 + i))).ToArray();

        Assert.True(keyboard.ApplyPreset("fw-9", new FirmwareEffectParams(50, 5, 1, colors), persist: false));

        var slots = ColorSlots(channel.SnapshotFeatureWrites().ToList());
        Assert.Equal(7, slots.Count);
        Assert.Equal(colors[0].R, SlotFrame(slots, 1)[4]);
        Assert.Equal(colors[6].R, SlotFrame(slots, 7)[4]);
        Assert.DoesNotContain(slots, f => f[4] == colors[7].R);
        var current = keyboard.State.CurrentParams!;
        Assert.Equal(7, current.Colors!.Count);
        Assert.Equal(colors[6], current.Colors[6]);
    }

    [Fact]
    public void Keyboard_ApplyPreset_SingleColorUsesOneColorAndIgnoresSpeed()
    {
        var (probe, keyboard, channel) = CreateKeyboard();
        using var probeLease = probe;
        channel.FeatureWrites.Clear();
        var green = new RgbColor(1, 200, 3);

        Assert.True(keyboard.ApplyPreset("fw-1", new FirmwareEffectParams(80, 10, 3, [green, new RgbColor(9, 9, 9)]), persist: false));

        var writes = channel.SnapshotFeatureWrites().ToList();
        var effect = EffectFrame(writes);
        Assert.Equal(1, effect[3]);
        Assert.Equal(FirmwareCodec.SpeedByte(5), effect[4]);
        Assert.Equal(FirmwareCodec.BrightnessByte(80), effect[5]);
        Assert.Equal(0, effect[7]);
        Assert.Equal(0, effect[8]);
        var slots = ColorSlots(writes);
        Assert.Equal(7, slots.Count);
        Assert.All(slots, f =>
        {
            Assert.Equal(green.R, f[4]);
            Assert.Equal(green.G, f[5]);
            Assert.Equal(green.B, f[6]);
        });
        var current = keyboard.State.CurrentParams!;
        Assert.Equal(80, current.Brightness);
        Assert.Null(current.Speed);
        Assert.Null(current.Direction);
        Assert.Equal([green], current.Colors);
    }

    [Fact]
    public void Keyboard_ApplyPreset_IgnoresUnsupportedColorAndDirection()
    {
        var (probe, keyboard, channel) = CreateKeyboard();
        using var probeLease = probe;
        channel.FeatureWrites.Clear();

        Assert.True(keyboard.ApplyPreset("fw-2", new FirmwareEffectParams(50, 9, 3, [new RgbColor(0, 0, 255)]), persist: false));

        var writes = channel.SnapshotFeatureWrites().ToList();
        var effect = EffectFrame(writes);
        Assert.Equal(2, effect[3]);
        Assert.Equal(FirmwareCodec.SpeedByte(9), effect[4]);
        Assert.Equal(0, effect[7]);
        var slots = ColorSlots(writes);
        Assert.Equal(7, slots.Count);
        Assert.Equal(FirmwareCodec.DefaultColors[0].R, SlotFrame(slots, 1)[4]);
        Assert.Equal(FirmwareCodec.DefaultColors[6].B, SlotFrame(slots, 7)[6]);
        var current = keyboard.State.CurrentParams!;
        Assert.Equal(FirmwareCodec.SpeedFromByte(FirmwareCodec.SpeedByte(9)), current.Speed);
        Assert.Null(current.Direction);
        Assert.Equal(7, current.Colors!.Count);
        Assert.Equal(FirmwareCodec.DefaultColors[0], current.Colors[0]);
    }

    [Fact]
    public void Keyboard_HandBack_PreservesAppliedColors()
    {
        using var marker = new TempMarkerScope();
        var (probe, keyboard, channel) = CreateKeyboard(effect: 9);
        using var probeLease = probe;
        var custom = new RgbColor(200, 10, 20);
        Assert.True(keyboard.ApplyPreset("fw-9", new FirmwareEffectParams(60, 5, 2, [custom]), persist: false));
        channel.FeatureResponses.Enqueue(new byte[] { 0, 0x88, 2, 9, 5, 30, 8, 2, 0 });
        channel.FeatureWrites.Clear();

        Assert.True(keyboard.HandBackToFirmware());

        var slots = ColorSlots(channel.SnapshotFeatureWrites().ToList());
        Assert.Equal(7, slots.Count);
        Assert.All(slots, f =>
        {
            Assert.Equal(custom.R, f[4]);
            Assert.Equal(custom.G, f[5]);
            Assert.Equal(custom.B, f[6]);
        });
        Assert.Equal("fw-9", keyboard.State.ActivePreset);
    }
}
