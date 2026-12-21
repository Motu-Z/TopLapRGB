namespace TopLapRgb.Core.Effects;

public sealed class ScanEffect : LightEffect
{
    public const string EffectId = "scan";

    private static readonly string[] Styles = ["oneway", "bounce", "collide"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "oneway"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "sine"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "扫光色", "#00e5ff"),
        S.Color("color2", "辅色", "#ff2d7a"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Slider("count", "光带数", "1", 1, 3, 1),
        S.Direction(),
        S.Slider("width", "扫光宽度", "0.15", 0.03, 0.5, 0.01),
        S.Speed("速度", "0.35"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private int _count = 1;
    private float _dir;
    private float _width = 0.15f;
    private float _speed = 0.35f;

    public override string Id => EffectId;
    public override string Name => "扫描";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = (WaveformKind)p.GetEnum("waveform");
        _count = Math.Clamp((int)MathF.Round(p.GetFloat("count")), 1, 3);
        _dir = p.GetFloat("direction");
        _width = MathF.Max(0.01f, p.GetFloat("width"));
        _speed = p.GetFloat("speed");
    }

    private RgbColor BeamColor(int k, float u) => _c.Mode switch
    {
        0 => _c.C1,
        1 => RgbColor.Lerp(_c.C1, _c.C2, u),
        _ => _count > 1 ? _c.Pal[k % _c.PalCount]
            : Fx.PaletteAt(_c.Pal, _c.PalCount, u, _c.Bounce),
    };

    private float Band(float behind)
    {
        if (behind < 0f || behind >= _width) return 0f;
        float f = 1f - behind / _width;
        return f * f;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        int beams = _count;
        var leds = ctx.Leds;
        var bg = _c.Bg;
        for (int i = 0; i < leds.Length; i++)
        {
            float u = Fx.AngleU(_dir, leds[i].X, leds[i].Y);
            float best = 0f;
            RgbColor bestCol = _c.C1;
            for (int k = 0; k < beams; k++)
            {
                float inten;
                float ph = t + (float)k / beams;
                float p = Waveform.Eval(_waveform, ph);
                float s = Waveform.Derivative(_waveform, ph);
                if (_style == 0)
                {
                    inten = Band(Fx.Frac(p - u));
                }
                else if (_style == 1)
                {
                    inten = Band(s >= 0f ? p - u : u - p);
                }
                else
                {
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
