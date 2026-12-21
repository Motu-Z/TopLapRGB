namespace TopLapRgb.Core.Effects;

public sealed class WaveEffect : LightEffect
{
    public const string EffectId = "wave";

    private static readonly string[] Styles = ["linear", "mirror", "bars", "cliff"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "linear"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "sine"),
        S.Mode(Opts.Color3, "dual"),
        S.Color("color", "主色", "#ff7a1a"),
        S.Color("color2", "次色", "#12204a"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Direction(),
        S.Slider("wavelength", "波长", "0.6", 0.2, 2, 0.05),
        S.Slider("height", "浪高", "0.7", 0.1, 1, 0.05, S.When("style", "bars", "cliff")),
        S.Slider("litWidth", "亮区宽度", "0.35", 0.05, 0.8, 0.01, S.When("style", "bars", "cliff")),
        S.Speed("速度", "0.35"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private float _dir;
    private float _dirPrev;
    private float _wavelength = 0.6f;
    private float _height = 0.7f;
    private float _litWidth = 0.35f;
    private float _speed = 0.35f;
    private float _medianW = 0.045f;
    private int _cols = 16;
    private float[]? _u;
    private float[]? _uCol;
    private float[]? _layoutX;
    private float[]? _layoutY;

    public override string Id => EffectId;
    public override string Name => "波浪";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = (WaveformKind)p.GetEnum("waveform");
        _dir = p.GetFloat("direction");
        _wavelength = MathF.Max(0.05f, p.GetFloat("wavelength"));
        _height = Math.Clamp(p.GetFloat("height"), 0.05f, 1f);
        _litWidth = Math.Clamp(p.GetFloat("litWidth"), 0.05f, 0.95f);
        _speed = p.GetFloat("speed");
        if (_layoutX != null && MathF.Abs(_dir - _dirPrev) > 0.01f) RecomputeU();
        _dirPrev = _dir;
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        base.AttachLayout(leds, layoutKey);
        if (_u == null || _u.Length != leds.Length)
        {
            _u = new float[leds.Length];
            _uCol = new float[leds.Length];
            _layoutX = new float[leds.Length];
            _layoutY = new float[leds.Length];
        }
        if (leds.Length == 0)
        {
            _medianW = 0.045f;
            _cols = 16;
            return;
        }
        var widths = new float[leds.Length];
        for (int i = 0; i < leds.Length; i++)
        {
            _layoutX![i] = leds[i].X;
            _layoutY![i] = leds[i].Y;
            widths[i] = leds[i].Width;
        }
        Array.Sort(widths);
        _medianW = MathF.Max(0.03f, widths[widths.Length / 2]);
        _cols = Math.Clamp((int)MathF.Round(1f / _medianW), 8, 24);
        RecomputeU();
        _dirPrev = _dir;
    }

    private void RecomputeU()
    {
        if (_u == null || _uCol == null || _layoutX == null || _layoutY == null) return;
        int n = _u.Length;
        for (int i = 0; i < n; i++)
        {
            float x = _layoutX[i];
            _u[i] = Fx.AngleU(_dir, x, _layoutY[i]);
            float colX = (MathF.Floor(x * _cols) + 0.5f) / _cols;
            _uCol[i] = Fx.AngleU(_dir, colX, 0.5f);
        }
    }

    private float EvalWave(float phase) =>
        _waveform == WaveformKind.Sin
            ? 0.5f + 0.5f * MathF.Sin(phase * MathF.Tau)
            : Waveform.Eval(_waveform, phase + 0.25f);

    private RgbColor ColorAt(float w, float u) => _c.Mode switch
    {
        0 => _c.C1,
        1 => RgbColor.Lerp(_c.C2, _c.C1, w),
        _ => Fx.PaletteAt(_c.Pal, _c.PalCount, w * 0.6f + u * 0.2f, _c.Bounce),
    };

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed);
        float t = (float)(td - Math.Floor(td));
        var leds = ctx.Leds;
        var uArr = _u;
        var uColArr = _uCol;
        bool cached = uArr != null && uColArr != null && uArr.Length == leds.Length && uColArr.Length == leds.Length;
        for (int i = 0; i < leds.Length; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            if (_style == 2)
            {
                // 柱状波浪：后浪推前浪，浪峰亮、水面暗，按列量化成柱。
                float uCol = cached ? uColArr![i] : Fx.AngleU(_dir, (MathF.Floor(x * _cols) + 0.5f) / _cols, 0.5f);
                float w = EvalWave(uCol / _wavelength - t);
                float cut = 1f - _litWidth;
                float crest = Math.Clamp((w - cut) / _litWidth, 0f, 1f);
                crest = crest * crest * (3f - 2f * crest);
                float level = 0.05f + 0.95f * _height * crest;
                frame[i] = Fx.Lit(_c, ColorAt(crest, uCol), level);
                continue;
            }
            if (_style == 3)
            {
                // 海浪拍崖：高 u 端固定亮区为崖，其余为涌向崖面的浪与浪花。
                float u = cached ? uArr![i] : Fx.AngleU(_dir, x, y);
                float cliffStart = 1f - _litWidth;
                if (u >= cliffStart)
                {
                    float edge = (u - cliffStart) / _litWidth;
                    float level = 0.72f + 0.28f * Math.Clamp(edge, 0f, 1f);
                    frame[i] = Fx.Lit(_c, ColorAt(1f, u), level);
                    continue;
                }
                float w = EvalWave(u / _wavelength - t);
                float sea = 0.06f + 0.30f * _height * w * w;
                float shore = Math.Clamp(1f - (cliffStart - u) / MathF.Max(0.08f, _wavelength * 0.6f), 0f, 1f);
                float crash = shore * (0.35f + 0.65f * w) * _height;
                float level2 = Math.Clamp(sea + 0.65f * crash, 0f, 1f);
                frame[i] = Fx.Lit(_c, ColorAt(Math.Clamp(w * 0.6f + crash, 0f, 1f), u), level2);
                continue;
            }
            float uu = cached ? uArr![i] : Fx.AngleU(_dir, x, y);
            float wv;
            if (_style == 0)
            {
                wv = EvalWave(uu / _wavelength - t);
            }
            else
            {
                float w1 = EvalWave(uu / _wavelength - t);
                float w2 = EvalWave((1f - uu) / _wavelength - t);
                wv = MathF.Max(w1, w2);
            }
            frame[i] = Fx.Lit(_c, ColorAt(wv, uu), 0.28f + 0.72f * wv);
        }
    }
}
