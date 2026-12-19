namespace TopLapRgb.Core.Effects;

public sealed class ScanEffect : LightEffect
{
    public const string EffectId = "scan";

    private static readonly string[] Styles = ["单向扫掠", "往返折返", "对撞聚散"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "单向扫掠"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "锯齿波"),
        S.Mode(Opts.ColorSingleMulti, "单色"),
        S.Color("color", "扫光色", "#00e5ff"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Loop(),
        S.Slider("count", "光带数", "1", 1, 3, 1),
        S.Direction(),
        S.Bool("reverse", "反向", "false"),
        S.Slider("width", "扫光宽度", "0.15", 0.03, 0.5, 0.01),
        S.Slider("speed", "速度", "4", 1, 10, 1),
        S.Bg(true),
        S.BgColor("#050a12"),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private int _count = 1;
    private float _dir;
    private bool _reverse;
    private float _width = 0.15f;
    private float _speed = 4f;

    public override string Id => EffectId;
    public override string Name => "扫描";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = p.HasExplicit("waveform")
            ? Waveform.Parse(p.GetString("waveform"))
            : (_style == 0 ? WaveformKind.Saw : WaveformKind.Sin);
        _count = Math.Clamp((int)MathF.Round(p.GetFloat("count")), 1, 3);
        _dir = p.GetFloat("direction");
        _reverse = p.GetBool("reverse");
        _width = MathF.Max(0.01f, p.GetFloat("width"));
        _speed = p.GetFloat("speed");
    }

    private RgbColor BeamColor(int k, float u) =>
        _c.Mode == 0 ? _c.C1
            : _count > 1 ? _c.Pal[k % _c.PalCount]
            : Fx.PaletteAt(_c.Pal, _c.PalCount, u, _c.Bounce);

    private float Band(float behind)
    {
        if (behind < 0f || behind >= _width) return 0f;
        float f = 1f - behind / _width;
        return f * f;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed)) * (_reverse ? -1f : 1f);
        int beams = _count;
        var leds = ctx.Leds;
        var bg = _c.BgOrTransparent();
        for (int i = 0; i < leds.Length; i++)
        {
            float u = Fx.AngleU(_dir, leds[i].X, leds[i].Y);
            float best = 0f;
            RgbColor bestCol = _c.C1;
            for (int k = 0; k < beams; k++)
            {
                float inten;
                if (_style == 0)
                {
                    float head = Waveform.Eval(_waveform, t + (float)k / beams);
                    inten = Band(Fx.Frac(head - u));
                }
                else if (_style == 1)
                {
                    float ph = t + (float)k / beams;
                    float p, s;
                    if (_waveform == WaveformKind.Sin)
                    {
                        float c = MathF.Cos(ph * MathF.Tau);
                        p = 0.5f - 0.5f * c;
                        s = MathF.Sin(ph * MathF.Tau);
                    }
                    else
                    {
                        p = Waveform.Eval(_waveform, ph);
                        s = Waveform.Eval(_waveform, ph + 0.002f) - p;
                    }
                    inten = Band(s >= 0f ? p - u : u - p);
                }
                else
                {
                    float ph = t + (float)k / beams;
                    float p, s;
                    if (_waveform == WaveformKind.Sin)
                    {
                        float c = MathF.Cos(ph * MathF.Tau);
                        p = 0.5f - 0.5f * c;
                        s = MathF.Sin(ph * MathF.Tau);
                    }
                    else
                    {
                        p = Waveform.Eval(_waveform, ph);
                        s = Waveform.Eval(_waveform, ph + 0.002f) - p;
                    }
                    float headL = p * 0.5f, headR = 1f - headL;
                    float bl = s >= 0f ? headL - u : u - headL;
                    float br = s >= 0f ? u - headR : headR - u;
                    inten = MathF.Max(Band(bl), Band(br));
                }
                if (inten > best)
                {
                    best = inten;
                    bestCol = BeamColor(k, u);
                }
            }
            frame[i] = best > 0f ? Fx.Lit(_c, bestCol, best) : bg;
        }
    }
}
