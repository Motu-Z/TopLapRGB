namespace TopLapRgb.Core.Effects;

public sealed class WaveEffect : LightEffect
{
    public const string EffectId = "wave";

    private static readonly string[] Styles = ["单向", "双向对冲", "柱状波浪"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "单向"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "正弦"),
        S.Mode(Opts.Color2, "双色"),
        S.Color("color", "主色", "#ff7a1a"),
        S.Color("color2", "次色", "#12204a"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Loop(),
        S.Direction(),
        S.Bool("reverse", "反向", "false"),
        S.Slider("wavelength", "波长", "0.6", 0.2, 2, 0.05),
        S.Slider("speed", "速度", "4", 1, 10, 1),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private float _dir;
    private bool _reverse;
    private float _wavelength = 0.6f;
    private float _speed = 4;
    private float[]? _u;
    private float[]? _uCol;

    public override string Id => EffectId;
    public override string Name => "波浪";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = Waveform.Parse(p.GetString("waveform"));
        _dir = p.GetFloat("direction");
        _reverse = p.GetBool("reverse");
        _wavelength = MathF.Max(0.05f, p.GetFloat("wavelength"));
        _speed = p.GetFloat("speed");
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        base.AttachLayout(leds, layoutKey);
        if (_u == null || _u.Length != leds.Length)
        {
            _u = new float[leds.Length];
            _uCol = new float[leds.Length];
        }
        for (int i = 0; i < leds.Length; i++)
        {
            float x = leds[i].X;
            float y = leds[i].Y;
            _u[i] = Fx.AngleU(_dir, x, y);
            float colX = (MathF.Floor(x * 16f) + 0.5f) / 16f;
            _uCol![i] = Fx.AngleU(_dir, colX, 0.5f);
        }
    }

    private float EvalWave(float phase) =>
        _waveform == WaveformKind.Sin
            ? 0.5f + 0.5f * MathF.Sin(phase * MathF.Tau)
            : Waveform.Eval(_waveform, phase + 0.25f);

    private RgbColor ColorAt(float w, float u) =>
        _c.Mode == 1 ? RgbColor.Lerp(_c.C2, _c.C1, w) : Fx.PaletteAt(_c.Pal, _c.PalCount, w * 0.6f + u * 0.2f, _c.Bounce);

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed)) * (_reverse ? -1f : 1f);
        var leds = ctx.Leds;
        var uArr = _u;
        var uColArr = _uCol;
        bool cached = uArr != null && uColArr != null && uArr.Length == leds.Length && uColArr.Length == leds.Length;
        for (int i = 0; i < leds.Length; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            if (_style == 2)
            {
                float colX = (MathF.Floor(x * 16f) + 0.5f) / 16f;
                float uCol = cached ? uColArr![i] : Fx.AngleU(_dir, colX, 0.5f);
                float w = EvalWave(uCol / _wavelength - t);
                float step = MathF.Round(w * 4f) / 4f;
                frame[i] = RgbColor.Scale(ColorAt(step, uCol), 0.18f + 0.82f * step);
                continue;
            }
            float u = cached ? uArr![i] : Fx.AngleU(_dir, x, y);
            float wv;
            if (_style == 0)
            {
                wv = EvalWave(u / _wavelength - t);
            }
            else
            {
                float w1 = EvalWave(u / _wavelength - t);
                float w2 = EvalWave((1f - u) / _wavelength - t);
                wv = MathF.Max(w1, w2);
            }
            frame[i] = ColorAt(wv, u);
        }
    }
}
