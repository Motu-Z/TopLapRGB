namespace TopLapRgb.Core.Effects;

public sealed class VortexEffect : LightEffect
{
    public const string EffectId = "vortex";

    private static readonly string[] Styles = ["spiral", "radar", "ripple", "pinwheel"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "spiral"),
        S.Mode(Opts.Color3, "dual"),
        S.Color("color", "主色", "#00e5ff"),
        S.Color("color2", "次色", "#12204a"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Bool("reverse", "反向", "false"),
        S.Slider("cx", "中心 X", "0.5", 0, 1, 0.01),
        S.Slider("cy", "中心 Y", "0.5", 0, 1, 0.01),
        S.Slider("arms", "扇叶数", "2", 1, 4, 1, S.When("style", "spiral", "pinwheel")),
        S.Slider("twist", "扭曲度", "0.5", 0.1, 2, 0.05, S.When("style", "spiral", "ripple")),
        S.Slider("speed", "速度", "0.35", 0, 1, 0.05),
        S.Slider("minBright", "暗部亮度", "0.05", 0, 0.6, 0.01),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private bool _reverse;
    private float _cx = 0.5f;
    private float _cy = 0.5f;
    private float _arms = 2f;
    private float _twist = 0.5f;
    private float _speed = 0.35f;
    private float _minBright = 0.05f;

    public override string Id => EffectId;
    public override string Name => "旋涡";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _reverse = p.GetBool("reverse");
        _cx = p.GetFloat("cx");
        _cy = p.GetFloat("cy");
        _arms = MathF.Max(1f, p.GetFloat("arms"));
        _twist = MathF.Max(0.01f, p.GetFloat("twist"));
        _speed = p.GetFloat("speed");
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 0.6f);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed);
        float t = (float)(td - Math.Floor(td));
        float dir = _reverse ? -1f : 1f;
        var leds = ctx.Leds;
        float aspect = ctx.Aspect;
        for (int i = 0; i < leds.Length; i++)
        {
            float dx = (leds[i].X - _cx) * aspect, dy = leds[i].Y - _cy;
            float r = MathF.Sqrt(dx * dx + dy * dy);
            float a = Fx.Frac(MathF.Atan2(dy, dx) * (1f / MathF.Tau));
            if (_style == 1)
            {
                float rel = Fx.Frac(Fx.Frac(dir * t) - a);
                if (rel < 0.24f)
                {
                    float inten = MathF.Exp(-rel * 19f);
                    RgbColor beamColor = _c.Mode == 2
                        ? Fx.PaletteAt(_c.Pal, _c.PalCount, rel * 2.2f + (int)r, _c.Bounce)
                        : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, rel * 3.5f) : _c.C1;
                    frame[i] = Fx.Lit(_c, beamColor, inten);
                }
                else
                {
                    frame[i] = _c.Bg;
                }
                continue;
            }
            float v = _style switch
            {
                2 => Fx.Frac(r * _twist * 3f - dir * t * 1.5f),
                3 => Fx.Frac(a * _arms - dir * t * 1.5f),
                _ => Fx.Frac(a * _arms + r * _twist * 2.5f - dir * t * 2f),
            };
            if (_c.Mode == 0)
            {
                float wave = 0.5f + 0.5f * MathF.Cos(v * MathF.Tau);
                float level = _minBright + (1f - _minBright) * MathF.Pow(wave, 1.8f);
                frame[i] = Fx.Lit(_c, _c.C1, level);
            }
            else if (_c.Mode == 1)
            {
                float wave = 0.5f + 0.5f * MathF.Cos(v * MathF.Tau);
                float level = _minBright + (1f - _minBright) * MathF.Pow(wave, 1.8f);
                frame[i] = Fx.Lit(_c, RgbColor.Lerp(_c.C2, _c.C1, wave), level);
            }
            else
            {
                var col = Fx.PaletteAt(_c.Pal, _c.PalCount, v, _c.Bounce);
                float level = 0.5f + 0.5f * MathF.Sin(v * MathF.Tau + r * 4f);
                level = _minBright + (1f - _minBright) * level;
                frame[i] = Fx.Lit(_c, col, level);
            }
        }
    }
}
