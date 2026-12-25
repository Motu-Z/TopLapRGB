namespace TopLapRgb.Core.Effects;

public sealed class ScanEffect : LightEffect
{
    public const string EffectId = "scan";

    private static readonly string[] Styles = ["oneway", "bounce", "collide"];
    private const float KeyUnitNorm = 1f / 22f;

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "oneway"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "扫光色", "#00e5ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "辅色", "#ff2d7a", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Direction("0"),
        S.Speed("速率", "1.0"),
        S.Slider("width", "扫光宽度", "2.5", 0.5, 8.0, 0.1),
        S.Slider("minBright", "暗部亮度", "0", 0, 1, 0.01),
        S.Loop(),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _dir;
    private float _width = 2.5f * KeyUnitNorm;
    private float _minBright;
    private float _speed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "扫描";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _dir = p.GetFloat("direction");
        _width = Math.Clamp(p.GetFloat("width"), 0.5f, 8.0f) * KeyUnitNorm;
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 1f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    private RgbColor BeamColor(float u) => _c.Mode switch
    {
        0 => _c.C1,
        1 => RgbColor.Lerp(_c.C1, _c.C2, u),
        _ => Fx.PaletteAt(_c.Pal, _c.PalCount, u, _c.Bounce),
    };

    private float SoftBand(float dist)
    {
        if (dist >= _width) return 0f;
        float f = 1f - dist / _width;
        return f * f;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed, 0.55f);
        float p01 = (float)(td - Math.Floor(td));
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);

        for (int i = 0; i < count; i++)
        {
            float u = Fx.AngleU(_dir, leds[i].X, leds[i].Y);
            float level;
            if (_style == 0) // oneway：严格单调 0->1
            {
                float behind = Fx.Frac(p01 - u);
                level = SoftBand(behind);
            }
            else if (_style == 1) // bounce：线性往返
            {
                float pos = Fx.Fold01(p01);
                level = SoftBand(MathF.Abs(u - pos));
            }
            else // collide：两端匀速对撞（三角波，无峰值停顿）
            {
                float pos = Fx.Fold01(p01) * 0.5f;
                float d1 = MathF.Abs(u - pos);
                float d2 = MathF.Abs(u - (1f - pos));
                level = MathF.Max(SoftBand(d1), SoftBand(d2));
            }

            level = _minBright + (1f - _minBright) * level;
            frame[i] = Fx.Lit(_c, BeamColor(u), level);
        }
    }
}
