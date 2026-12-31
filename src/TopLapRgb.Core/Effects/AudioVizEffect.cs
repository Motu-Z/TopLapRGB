namespace TopLapRgb.Core.Effects;

public sealed class AudioVizEffect : LightEffect
{
    public const string EffectId = "audio-viz";

    private static readonly string[] Styles = ["bars", "mirror", "beat"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "mirror"),
        S.Mode(Opts.Color3, "multi"),
        S.Direction("90", S.When("style", "bars", "mirror")),
        S.Color("color", "低频主色", "#00e5ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "高频辅色", "#ff2d7a", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.BgColor(),
        S.Slider("gain", "增益", "1.0", 0.1, 3.0, 0.1),
        S.Slider("attack", "上升响应", "0.1", 0.05, 1.0, 0.05),
        S.Slider("release", "回落衰减", "0.4", 0.1, 2.0, 0.05),
        S.Slider("noiseFloor", "噪声门限", "0.05", 0, 0.5, 0.01),
    ];

    private const int MaxBands = 64;
    private const int Bars = 14;
    private const int PosLutSize = 256;
    private const float MinHz = 55f;
    private const float MaxHz = 8000f;

    private readonly float[] _spectrum = new float[MaxBands];
    private readonly float[] _smoothBuf = new float[MaxBands];
    private readonly float[] _bands = new float[MaxBands];
    private readonly float[] _eqWeights = new float[MaxBands];
    private readonly int[] _barBand = new int[Bars];
    private readonly int[] _posBand = new int[PosLutSize];
    private readonly ColorSet _c = new();

    private int _preparedBands;
    private int _style;
    private float _gain = 1.0f;
    private float _attack = 0.1f;
    private float _release = 0.4f;
    private float _noise = 0.05f;
    private float _dir = 90f;
    private float _lowAvg;
    private float _beat;
    private int _beatIndex;
    private float _energy;
    private bool _primed;
    private RgbColor[]? _lastFrame;
    private long _consumedVersion = -1;
    private bool _settled;
    private bool _hasLastFrame;

    public override string Id => EffectId;
    public override string Name => "音频律动";
    public override string MinCap => "4zone";
    public override bool RequiresAudio => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _gain = Math.Clamp(p.GetFloat("gain"), 0.1f, 3f);
        _attack = Math.Clamp(p.GetFloat("attack"), 0.05f, 1.0f);
        _release = Math.Clamp(p.GetFloat("release"), 0.1f, 2.0f);
        _noise = Math.Clamp(p.GetFloat("noiseFloor"), 0f, 0.5f);
        _dir = p.GetFloat("direction");
        EnsureBandTables(_preparedBands > 0 ? _preparedBands : MaxBands);
        _settled = false;
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        EnsureBandTables(_preparedBands > 0 ? _preparedBands : MaxBands);
        _lastFrame = null;
        _hasLastFrame = false;
        _settled = false;
    }

    public override bool NeedsContinuousFrameUpdate(IAudioSpectrumSource? audio, IScreenSampleSource? screen)
    {
        if (audio is not IFrameVersionSource { HasVersion: true } versioned) return true;
        return !_settled || versioned.Version != _consumedVersion;
    }

    private void EnsureBandTables(int bands)
    {
        if (bands <= 0) bands = MaxBands;
        if (bands > MaxBands) bands = MaxBands;
        if (_preparedBands == bands) return;
        _preparedBands = bands;

        float denom = Math.Max(1, bands - 1);
        for (int i = 0; i < bands; i++)
        {
            float t = i / denom;
            float tilt = 0.92f + 0.08f * t;
            float m = (t - 0.52f) / 0.24f;
            float mid = 1f + 0.07f * MathF.Exp(-m * m);
            float high = i >= bands - 2 ? 1.08f : 1f;
            _eqWeights[i] = tilt * mid * high;
        }

        for (int b = 0; b < Bars; b++)
        {
            float barT = Bars > 1 ? b / (float)(Bars - 1) : 0f;
            _barBand[b] = BandAtLogPosition(barT, bands);
        }

        for (int i = 0; i < PosLutSize; i++)
        {
            float posT = i / (float)(PosLutSize - 1);
            _posBand[i] = BandAtLogPosition(posT, bands);
        }
    }

    private RgbColor MixColor(float t) => _c.Mode switch
    {
        0 => _c.C1,
        1 => RgbColor.Lerp(_c.C1, _c.C2, t),
        _ => Fx.PaletteAt(_c.Pal, _c.PalCount, t, _c.Bounce),
    };

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var src = ctx.Audio;
        if (src == null)
        {
            frame.Fill(_c.Bg);
            return;
        }

        int bands = Math.Clamp(src.BandCount, 1, MaxBands);
        EnsureBandTables(bands);

        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        var versionedSource = src as IFrameVersionSource;
        bool versioned = versionedSource is { HasVersion: true };
        long version = versioned ? versionedSource!.Version : 0;
        if (versioned && _settled && _hasLastFrame && version == _consumedVersion && _lastFrame != null && _lastFrame.Length == count)
        {
            _lastFrame.AsSpan(0, count).CopyTo(frame);
            return;
        }

        var sp = _spectrum.AsSpan(0, bands);
        sp.Clear();
        src.ReadSpectrum(sp);
        for (int i = 0; i < sp.Length; i++)
            if (!float.IsFinite(sp[i])) sp[i] = 0f;

        float dt = float.IsFinite(ctx.Dt) ? Math.Clamp(ctx.Dt, 0f, 0.25f) : 0f;
        float gate = 1f - _noise;
        int lowN = Math.Max(1, bands / 4);

        // 1. 相邻 3 点频段平滑 + 噪声门 + 增益倍率 + 均衡权重 + S 曲线动态对比度
        float lowSum = 0f;
        for (int i = 0; i < bands; i++)
        {
            float acc = sp[i] * 0.68f;
            float wsum = 0.68f;
            if (i > 0)
            {
                acc += sp[i - 1] * 0.16f;
                wsum += 0.16f;
            }
            if (i + 1 < bands)
            {
                acc += sp[i + 1] * 0.16f;
                wsum += 0.16f;
            }

            float raw = acc / wsum;
            float v = raw <= _noise ? 0f : Math.Clamp((raw - _noise) / gate, 0f, 1f);
            v = Math.Clamp(v * _gain * _eqWeights[i], 0f, 1f);
            if (v > 0f && v < 1f)
            {
                const float curvePow = 0.85f;
                float vp = MathF.Pow(v, curvePow);
                float np = MathF.Pow(1f - v, curvePow);
                v = vp / (vp + np);
            }
            _smoothBuf[i] = v;
            if (i < lowN) lowSum += v;
        }

        // 2. attack / release 一阶包络：上升与回落分别按时间常数跟随目标频段
        float attackStep = dt > 0f ? 1f - MathF.Exp(-dt / _attack) : 1f;
        float releaseStep = dt > 0f ? 1f - MathF.Exp(-dt / _release) : 1f;
        float avg = 0f;
        for (int i = 0; i < bands; i++)
        {
            float target = _smoothBuf[i];
            float held = _bands[i];
            float next = held + (target - held) * (target > held ? attackStep : releaseStep);
            _bands[i] = next;
            avg += next;
        }
        avg /= bands;
        _energy = avg;
        // 低频突增判定用包络前目标值，避免平滑拖慢闪烁触发
        float low = lowSum / lowN;

        // 3. 低频能量突增触发闪烁，回落时长由 release 控制
        if (!_primed)
        {
            _primed = true;
            _lowAvg = low;
        }
        else
        {
            if (low > _lowAvg * 1.35f + 0.02f && low > 0.08f)
            {
                if (_beat < 0.7f) _beatIndex++;
                _beat = 1f;
            }
            else if (dt > 0f) _beat *= MathF.Exp(-dt / _release * 3.0f);
            if (dt > 0f) _lowAvg = low + (_lowAvg - low) * MathF.Exp(-dt * 2.5f);
        }

        var bg = _c.Bg;
        for (int i = 0; i < count; i++)
        {
            var l = leds[i];
            float level;
            RgbColor col;
            if (_style == 0 || _style == 1)
            {
                float along = 1f - Fx.AngleU(_dir, l.X, l.Y);
                float across = 1f - Fx.AngleV(_dir, l.X, l.Y);
                float pos = _style == 0 ? across : MathF.Abs(across - 0.5f) * 2f;
                int bar = Math.Clamp((int)(pos * Bars), 0, Bars - 1);
                int band = _barBand[bar];
                float v = _bands[band];
                int rows = l.Rows > 0 ? l.Rows : 7;
                float rowFromBottom = along * Math.Max(1, rows - 1);
                float fill = Math.Clamp(v * rows - rowFromBottom, 0f, 1f);
                level = fill > 0.01f ? fill : 0f;
                float mixT = Math.Clamp((bar + 0.5f) / Bars, 0f, 1f);
                col = MixColor(_style == 1 ? mixT * 0.7f + v * 0.3f : mixT);
            }
            else
            {
                int lutIdx = Math.Clamp((int)(l.X * (PosLutSize - 1) + 0.5f), 0, PosLutSize - 1);
                int band = _posBand[lutIdx];
                level = _beat * (0.35f + 0.65f * _energy) + _bands[band] * 0.25f;
                col = _c.Mode switch
                {
                    0 => _c.C1,
                    1 => (_beatIndex & 1) == 0 ? _c.C1 : _c.C2,
                    _ => _c.PalCount > 0 ? _c.Pal[((_beatIndex % _c.PalCount) + _c.PalCount) % _c.PalCount] : _c.C1,
                };
            }
            level = Math.Clamp(level, 0f, 1f);
            frame[i] = level > 0.015f ? Fx.Lit(_c, col, level) : bg;
        }

        _consumedVersion = version;
        bool silent = _energy < 0.001f && _beat < 0.001f;
        if (silent)
        {
            for (int i = 0; i < bands; i++)
                if (_bands[i] >= 0.001f) { silent = false; break; }
        }
        bool same = _hasLastFrame && _lastFrame != null && _lastFrame.Length == count
            && frame[..count].SequenceEqual(_lastFrame.AsSpan());
        if (silent && same)
        {
            _settled = true;
        }
        else
        {
            if (_lastFrame == null || _lastFrame.Length != count) _lastFrame = new RgbColor[count];
            frame[..count].CopyTo(_lastFrame);
            _hasLastFrame = true;
            _settled = false;
        }
    }

    // 与 SpectrumAnalyzer 的 55Hz–8kHz 指数频段边界保持一致。
    private static int BandAtLogPosition(float t, int bands)
    {
        t = Math.Clamp(t, 0f, 1f);
        float ratio = MaxHz / MinHz;
        float freq = MinHz * MathF.Pow(ratio, t);
        for (int b = 1; b < bands; b++)
        {
            float edge = MinHz * MathF.Pow(ratio, MathF.Pow(b / (float)bands, 0.94f));
            if (freq < edge) return b - 1;
        }
        return bands - 1;
    }
}
