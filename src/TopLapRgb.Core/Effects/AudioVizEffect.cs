namespace TopLapRgb.Core.Effects;

public sealed class AudioVizEffect : LightEffect
{
    public const string EffectId = "audio-viz";

    private static readonly string[] Styles = ["bars", "mirror", "beat", "wave"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "mirror"),
        S.Direction("90"),
        S.Color("color", "低频主色", "#00e5ff"),
        S.Color("color2", "高频辅色", "#ff2d7a"),
        S.BgColor(),
        S.Slider("gain", "增益", "1.5", 0, 4, 0.1),
        S.Slider("decay", "衰减", "4", 0.5, 12, 0.5),
        S.Slider("noiseFloor", "噪声门限", "0.05", 0, 0.5, 0.01),
    ];

    private const int MaxBands = 64;
    private const int Bars = 14;
    private const float MinHz = 40f;
    private const float MaxHz = 16000f;
    private readonly float[] _spectrum = new float[MaxBands];
    private readonly float[] _bands = new float[MaxBands];
    private readonly ColorSet _c = new();
    private int _style;
    private float _gain = 1.5f;
    private float _decay = 4f;
    private float _noise = 0.05f;
    private float _dir = 90f;
    private float _wavePhase;
    private float _lowAvg;
    private float _beat;
    private float _energy;
    private bool _primed;

    public override string Id => EffectId;
    public override string Name => "音频律动";
    public override string MinCap => "4zone";
    public override bool RequiresAudio => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _gain = MathF.Max(0f, p.GetFloat("gain"));
        _decay = MathF.Max(0.1f, p.GetFloat("decay"));
        _noise = Math.Clamp(p.GetFloat("noiseFloor"), 0f, 0.5f);
        _dir = p.GetFloat("direction");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var src = ctx.Audio;
        if (src == null)
        {
            frame.Fill(_c.Bg);
            return;
        }
        int bands = Math.Clamp(src.BandCount, 1, MaxBands);
        var sp = _spectrum.AsSpan(0, bands);
        sp.Clear();
        src.ReadSpectrum(sp);

        float dt = ctx.Dt;
        float decayF = dt > 0f ? MathF.Exp(-dt * _decay) : 1f;
        float sum = 0f, lowSum = 0f;
        int lowN = Math.Max(1, bands / 4);
        float gate = 1f - _noise;
        for (int k = 0; k < bands; k++)
        {
            float raw = sp[k];
            raw = raw <= _noise ? 0f : (raw - _noise) / gate;
            float eq = 0.75f + 0.9f * (k / (float)Math.Max(1, bands - 1));
            raw = Math.Clamp(raw * eq * _gain, 0f, 1f);
            float held = _bands[k] * decayF;
            _bands[k] = raw > held ? raw : held;
            sum += raw;
            if (k < lowN) lowSum += raw;
        }
        float energy = sum / bands;
        float low = lowSum / lowN;
        _energy = dt > 0f ? energy + (_energy - energy) * MathF.Exp(-dt * 8f) : energy;

        if (!_primed)
        {
            _primed = true;
            _lowAvg = low;
        }
        else
        {
            if (low > _lowAvg * 1.35f + 0.02f && low > 0.08f) _beat = 1f;
            else if (dt > 0f) _beat *= MathF.Exp(-dt * _decay * 1.5f);
            if (dt > 0f) _lowAvg = low + (_lowAvg - low) * MathF.Exp(-dt * 2.5f);
        }
        if (_style == 3) _wavePhase += dt * (0.25f + _energy * 3f);

        var bg = _c.Bg;
        var leds = ctx.Leds;
        for (int i = 0; i < leds.Length; i++)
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
                float barT = Bars > 1 ? bar / (float)(Bars - 1) : 0f;
                int band = BandAtLogPosition(barT, bands);
                float v = _bands[band];
                float edge = 0.08f;
                float fill = Math.Clamp((v * 1.04f - along) / edge, 0f, 1f);
                level = fill * (0.55f + 0.45f * v);
                float mixT = Math.Clamp((bar + 0.5f) / Bars, 0f, 1f);
                col = RgbColor.Lerp(_c.C1, _c.C2, _style == 1 ? mixT * 0.7f + v * 0.3f : mixT);
            }
            else if (_style == 2)
            {
                int band = BandAtLogPosition(l.X, bands);
                level = _beat * (0.35f + 0.65f * _energy) + _bands[band] * 0.25f;
                col = RgbColor.Lerp(_c.C1, _c.C2, Math.Clamp(_beat, 0f, 1f));
            }
            else
            {
                float w = 0.5f + 0.5f * MathF.Sin((l.X * 2.5f - _wavePhase) * MathF.Tau);
                level = (0.12f + 0.88f * _energy) * (0.35f + 0.65f * w);
                col = RgbColor.Lerp(_c.C1, _c.C2, w);
            }
            level = Math.Clamp(level, 0f, 1f);
            frame[i] = level > 0.015f ? Fx.Lit(_c, col, level) : bg;
        }
    }

    // 与 SpectrumAnalyzer 的 40Hz–16kHz 对数频段边界保持一致。
    private static int BandAtLogPosition(float t, int bands)
    {
        t = Math.Clamp(t, 0f, 1f);
        float ratio = MaxHz / MinHz;
        float freq = MinHz * MathF.Pow(ratio, t);
        for (int b = 1; b < bands; b++)
        {
            float edge = MinHz * MathF.Pow(ratio, b / (float)bands);
            if (freq < edge) return b - 1;
        }
        return bands - 1;
    }
}
