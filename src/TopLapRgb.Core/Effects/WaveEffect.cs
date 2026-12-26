namespace TopLapRgb.Core.Effects;

public sealed class WaveEffect : LightEffect
{
    public const string EffectId = "wave";

    private static readonly string[] Styles = ["linear", "mirror", "bars"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "linear"),
        S.Mode(Opts.Color3, "dual"),
        S.Color("color", "主色", "#ff7a1a", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#12204a", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Direction("0"),
        S.Speed("速率", "1.0"),
        S.Slider("bands", "光带数", "2", 1, 6, 1),
        S.Slider("bend", "弯曲度", "0.5", 0, 1, 0.05, S.When("style", "linear")),
        S.Slider("minBright", "暗部亮度", "0", 0, 1, 0.01),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _dir;
    private float _bands = 2f;
    private float _bend = 0.5f;
    private float _minBright;
    private float _speed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "波浪";
    public override bool DualSecondaryIsShading => true;
    public override string MinCap => "1zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _dir = p.GetFloat("direction");
        _bands = Math.Clamp(MathF.Round(p.GetFloat("bands")), 1f, 6f);
        _bend = Math.Clamp(p.GetFloat("bend"), 0f, 1f);
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 1f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        // 连续时间相位，避免周期回绕造成一帧跳变。
        float t = (float)(ctx.Time * Fx.Rate(_speed, 0.45f));
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);

        for (int i = 0; i < count; i++)
        {
            var l = leds[i];
            float u = Fx.AngleU(_dir, l.X, l.Y);
            float v = Fx.AngleV(_dir, l.X, l.Y); // 正交轴，避免 bars 在 90°/270° 退化
            float phase = _style switch
            {
                0 => (u - _bend * 0.28f * MathF.Sin(v * MathF.Tau)) * _bands - t,
                1 => MathF.Abs(u - 0.5f) * 2f * _bands - t,
                _ => MathF.Floor(u * _bands * 3f) / (_bands * 3f) * _bands - t,
            };

            float w = 0.5f + 0.5f * MathF.Sin(phase * MathF.Tau);
            float level = _style == 2 ? ((1f - v) <= w ? 1f : 0f) : w;

            // 暗部下限完全由 _minBright 控制。
            level = _minBright + (1f - _minBright) * Math.Clamp(level, 0f, 1f);
            RgbColor col = _c.Mode switch
            {
                0 => _c.C1,
                1 => RgbColor.Lerp(_c.C2, _c.C1, w),
                _ => Fx.PaletteAt(_c.Pal, _c.PalCount, phase * 0.5f, _c.Bounce),
            };
            frame[i] = Fx.Lit(_c, col, level);
        }
    }
}
