namespace TopLapRgb.Core.Effects;

public sealed class VortexEffect : LightEffect
{
    public const string EffectId = "vortex";

    private static readonly string[] Styles = ["spiral", "rings"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "spiral"),
        S.Mode(Opts.Color3, "dual"),
        S.Color("color", "主色", "#00e5ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#12204a", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Bool("reverse", "反向", "false"),
        S.Slider("centerX", "中心 X", "0.5", 0, 1, 0.01),
        S.Slider("centerY", "中心 Y", "0.5", 0, 1, 0.01),
        S.Slider("arms", "扇叶数", "2", 1, 4, 1, S.When("style", "spiral")),
        S.Slider("bladeWidth", "扇叶宽度", "0.5", 0, 1, 0.05, S.When("style", "spiral")),
        S.Slider("twist", "扭曲度", "0.5", 0.1, 2, 0.05, S.When("style", "spiral")),
        S.Speed("速率", "1.0"),
        S.Slider("minBright", "暗部亮度", "0", 0, 1, 0.01),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private bool _reverse;
    private float _cx = 0.5f;
    private float _cy = 0.5f;
    private float _arms = 2f;
    private float _bladeWidth = 0.5f;
    private float _twist = 0.5f;
    private float _speed = Fx.SpeedDefault;
    private float _minBright;

    public override string Id => EffectId;
    public override string Name => "漩涡";
    public override bool DualSecondaryIsShading => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _reverse = p.GetBool("reverse");
        _cx = Math.Clamp(p.GetFloat("centerX"), 0f, 1f);
        _cy = Math.Clamp(p.GetFloat("centerY"), 0f, 1f);
        _arms = MathF.Max(1f, p.GetFloat("arms"));
        _bladeWidth = Math.Clamp(p.GetFloat("bladeWidth"), 0f, 1f);
        _twist = MathF.Max(0.01f, p.GetFloat("twist"));
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 1f);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        float dir = _reverse ? -1f : 1f;
        var leds = ctx.Leds;
        float aspect = ctx.Aspect;
        float bladePow = 0.7f + (1f - _bladeWidth) * 4.5f;
        int count = Math.Min(frame.Length, leds.Length);
        for (int i = 0; i < count; i++)
        {
            float dx = (leds[i].X - _cx) * aspect, dy = leds[i].Y - _cy;
            float r = MathF.Sqrt(dx * dx + dy * dy);
            float a = Fx.Frac(MathF.Atan2(dy, dx) * (1f / MathF.Tau));
            if (_style == 1)
            {
                // rings：每个环一个颜色，环内明暗由环相位决定。
                float rc = r * 2.5f - dir * t * 1.5f;
                int ringIdx = (int)MathF.Floor(rc);
                float ringWave = 0.5f + 0.5f * MathF.Cos(Fx.Frac(rc) * MathF.Tau);
                RgbColor rcol = _c.Mode switch
                {
                    0 => _c.C1,
                    1 => RgbColor.Lerp(_c.C2, _c.C1, ringWave),
                    _ => _c.Pal[_c.PalCount > 0 ? ((ringIdx % _c.PalCount) + _c.PalCount) % _c.PalCount : 0],
                };
                float rlevel = _minBright + (1f - _minBright) * MathF.Pow(ringWave, 1.8f);
                frame[i] = Fx.Lit(_c, rcol, rlevel);
                continue;
            }

            // spiral：扇叶数、扇叶宽度与扭曲度均可调。
            float v = Fx.Frac(a * _arms + r * _twist * 2.5f - dir * t * 2f);
            float wave = 0.5f + 0.5f * MathF.Cos(v * MathF.Tau);
            float shaped = MathF.Pow(wave, bladePow);
            RgbColor col = _c.Mode switch
            {
                0 => _c.C1,
                1 => RgbColor.Lerp(_c.C2, _c.C1, wave),
                _ => Fx.PaletteAt(_c.Pal, _c.PalCount, v, false),
            };
            float level = _minBright + (1f - _minBright) * shaped;
            frame[i] = Fx.Lit(_c, col, level);
        }
    }
}
