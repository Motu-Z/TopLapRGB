namespace TopLapRgb.Core.Effects;

public sealed class MeteorEffect : LightEffect
{
    public const string EffectId = "meteor";

    private static readonly string[] Styles = ["多轨随机", "齐射划过"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "多轨随机"),
        S.Mode(Opts.Color3, "单色"),
        S.Color("color", "主色", "#9fe8ff"),
        S.Color("color2", "次色", "#3b6bff"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Loop(),
        S.Direction(),
        S.Bool("reverse", "反向", "false"),
        S.Slider("density", "轨道密度", "0.5", 0, 1, 0.05),
        S.Slider("tail", "拖尾长度", "0.2", 0.05, 0.5, 0.01),
        S.Slider("speed", "速度", "5", 1, 10, 1),
        S.Bg(),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _dir;
    private bool _reverse;
    private float _density = 0.5f;
    private float _tail = 0.2f;
    private float _speed = 5f;

    public override string Id => EffectId;
    public override string Name => "流星";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _dir = p.GetFloat("direction");
        _reverse = p.GetBool("reverse");
        _density = Math.Clamp(p.GetFloat("density"), 0f, 1f);
        _tail = MathF.Max(0.02f, p.GetFloat("tail"));
        _speed = p.GetFloat("speed");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed)) * (_reverse ? -1f : 1f);
        int lanes = 6 + (int)(_density * 18f);
        var leds = ctx.Leds;
        var bg = _c.BgOrTransparent();
        for (int i = 0; i < leds.Length; i++)
        {
            float u = Fx.AngleU(_dir, leds[i].X, leds[i].Y);
            float v = Fx.AngleV(_dir, leds[i].X, leds[i].Y);
            int lane = Math.Clamp((int)(v * lanes), 0, lanes - 1);
            float h1 = Fx.Hash(lane * 131 + 3), h2 = Fx.Hash(lane * 733 + 17), h3 = Fx.Hash(lane * 977 + 29);
            if (h3 > 0.2f + _density * 0.8f)
            {
                frame[i] = bg;
                continue;
            }
            float head = _style == 0 ? Fx.Frac(t * (0.55f + 0.65f * h2) + h1) : Fx.Frac(t * 0.9f + h1 * 0.02f);
            float d = Fx.Frac(head - u);
            if (d >= _tail)
            {
                frame[i] = bg;
                continue;
            }
            float f = 1f - d / _tail;
            float inten = f * MathF.Sqrt(f);
            var col = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C2, _c.C1, f)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, lane * 0.31f + h1, _c.Bounce);
            frame[i] = Fx.Lit(_c, col, inten);
        }
    }
}
