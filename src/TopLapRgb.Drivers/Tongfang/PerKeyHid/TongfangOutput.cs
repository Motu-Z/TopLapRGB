using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

public interface ITongfangZoneSink
{
    void Write(ReadOnlySpan<LinearRgba> zones, HwCapability capability);
}

public sealed class TongfangFrameEncoder
{
    private readonly KeyboardLayout _layout;
    private int[] _ledOffsets;
    private int _ledCount;
    private TongfangSlotProfile _profile;

    public TongfangFrameEncoder(KeyboardLayout layout, IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        _layout = layout;
        _ledCount = layout.Leds.Length;
        _ledOffsets = new int[_ledCount];
        _profile = TongfangKeyMap.ForLayout(layout, keyOverrides);
        ApplyProfile(keyOverrides);
    }

    public void ReloadKeyOverrides(IReadOnlyDictionary<string, int>? keyOverrides)
    {
        _profile = TongfangKeyMap.ForLayout(_layout, keyOverrides);
        ApplyProfile(keyOverrides);
    }

    private void ApplyProfile(IReadOnlyDictionary<string, int>? keyOverrides)
    {
        int mapped = 0;
        for (int i = 0; i < _ledCount; i++)
        {
            if (_profile.TryGetOffset(_layout.Leds[i].Id, out int offset))
            {
                _ledOffsets[i] = offset;
                mapped++;
            }
            else
            {
                _ledOffsets[i] = -1;
            }
        }
        MappedKeyCount = mapped;
        Profile = _profile;
    }

    public int MappedKeyCount { get; private set; }
    public TongfangSlotProfile Profile { get; private set; } = null!;
    public int LedCount => _ledCount;

    /// <summary>线性光帧出口：每键做一次 Linear → PWM（γ≈2.2）查表量化。</summary>
    public int EncodePerKey(ReadOnlySpan<LinearRgba> pixels, Span<byte> frame512)
    {
        if (frame512.Length < TongfangIds.FrameSize) throw new ArgumentException("目标帧必须为 512 字节", nameof(frame512));
        frame512[..TongfangIds.FrameSize].Clear();
        int n = Math.Min(_ledCount, pixels.Length);
        var buffer = frame512[..TongfangIds.FrameSize];
        int mapped = 0;
        for (int i = 0; i < n; i++)
        {
            int offset = _ledOffsets[i];
            if (offset < 0) continue;
            var pwm = pixels[i].ToPwm();
            TongfangKeyMap.SetKey(buffer, offset, pwm.R, pwm.G, pwm.B, _profile.MirrorOffsets(offset));
            mapped++;
        }
        return mapped;
    }

    public static void Downsample(KeyboardLayout layout, ReadOnlySpan<LinearRgba> pixels, HwCapability capability, Span<LinearRgba> zoneBuffer)
    {
        int zones = capability switch
        {
            HwCapability.FourZone => 4,
            HwCapability.OneZone => 1,
            _ => 0,
        };
        if (zones == 0) throw new ArgumentException("仅在 4zone / 1zone 能力下执行分区降采样", nameof(capability));
        ZoneDownsampler.Downsample(pixels, layout, zones, zoneBuffer);
    }
}

public sealed class TongfangOutputPipeline
{
    private readonly KeyboardLayout _layout;
    private readonly HwCapability _capability;
    private readonly TongfangKeyboard? _keyboard;
    private readonly ITongfangZoneSink? _zoneSink;
    private TongfangFrameEncoder _encoder;
    private readonly byte[] _frame = new byte[TongfangIds.FrameSize];
    private readonly LinearRgba[] _zones = new LinearRgba[4];
    private readonly int _zoneCount;

    public TongfangOutputPipeline(KeyboardLayout layout, HwCapability capability, TongfangKeyboard? keyboard = null, ITongfangZoneSink? zoneSink = null,
        IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        _layout = layout;
        _capability = capability;
        _keyboard = keyboard;
        _zoneSink = zoneSink;
        _encoder = new TongfangFrameEncoder(layout, keyOverrides);
        _zoneCount = capability switch
        {
            HwCapability.FourZone => 4,
            HwCapability.OneZone => 1,
            _ => 0,
        };
    }

    public TongfangFrameEncoder Encoder => _encoder;

    public void ReloadKeyOverrides(IReadOnlyDictionary<string, int>? keyOverrides) =>
        _encoder.ReloadKeyOverrides(keyOverrides);

    public bool SupportsSoftwareOutput => _capability == HwCapability.PerKey ? _keyboard != null : _zoneSink != null;

    public bool Submit(ReadOnlySpan<LinearRgba> pixels)
    {
        if (pixels.Length < _layout.Leds.Length) return false;
        if (_capability == HwCapability.PerKey)
        {
            if (_keyboard == null) return false;
            _encoder.EncodePerKey(pixels, _frame);
            return _keyboard.WriteSoftwareFrame(_frame);
        }
        if (_zoneSink == null) return false;
        TongfangFrameEncoder.Downsample(_layout, pixels, _capability, _zones);
        _zoneSink.Write(_zones.AsSpan(0, _zoneCount), _capability);
        return true;
    }
}
