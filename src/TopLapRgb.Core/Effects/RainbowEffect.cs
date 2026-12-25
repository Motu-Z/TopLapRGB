namespace TopLapRgb.Core.Effects;

/// <summary>彩虹：满亮色相主导（流动 / 旋转 / 扩散）。</summary>
public sealed class RainbowEffect : LightEffect
{
    public const string EffectId = "rainbow";

    private static readonly string[] Styles = ["linear", "rotate", "expand"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "linear"),
        S.Mode(Opts.Color3, "multi"),
        S.Color("color", "主色", "#ff6b6b", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#3b6bff", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Speed("速度", "1.0"),
        S.Direction("0", S.When("style", "linear")),
        S.Bool("reverse", "反向", "false", S.When("style", "rotate", "expand")),
        S.Slider("spread", "色相跨度", "0.35", 0, 1, 0.05, S.When("style", "linear", "rotate", "expand")),
        S.Slider("brightness", "亮度", "1", 0, 1, 0.05),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _brightness = 1f;
    private float _dir;
    private float _spread = 0.35f;
    private bool _reverse;
    private float _speed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "彩虹";
    public override string MinCap => "1zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _brightness = Math.Clamp(p.GetFloat("brightness"), 0f, 1f);
        _dir = p.GetFloat("direction");
        _spread = Math.Clamp(p.GetFloat("spread"), 0f, 1f);
        _reverse = p.GetBool("reverse");
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        bool rev = _style != 0 && _reverse;
        double td = ctx.Time * Fx.Rate(_speed, 0.35f) * (rev ? -1.0 : 1.0);
        float t = (float)(td - Math.Floor(td));
        float aspect = ctx.Aspect;
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        // spread 直接表示色相跨度：0 为纯色，1 为整跨越一次完整色环。
        float span = _spread;
        float rotateTurns = 0.2f + _spread * 1.8f;

        for (int i = 0; i < count; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            float phase = _style switch
            {
                0 => t + Fx.AngleU(_dir, x, y) * span,
                1 => t + Fx.Frac(MathF.Atan2(y - 0.5f, (x - 0.5f) * aspect) / MathF.Tau) * rotateTurns,
                _ => t + MathF.Sqrt((x - 0.5f) * (x - 0.5f) * aspect * aspect + (y - 0.5f) * (y - 0.5f)) * span,
            };

            RgbColor c = _c.Mode switch
            {
                0 => _c.C1,
                1 => RgbColor.Lerp(_c.C1, _c.C2, Fx.Fold01(phase)),
                _ => Fx.PaletteAt(_c.Pal, _c.PalCount, phase, false),
            };
            frame[i] = RgbColor.Scale(c, _brightness);
        }
    }
}
