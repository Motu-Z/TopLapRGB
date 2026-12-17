namespace TopLapRgb.Core.Effects;

public sealed class RainEffect : LightEffect
{
    public const string EffectId = "rain";

    private static readonly string[] Styles = ["竖直雨滴", "数字雨", "斜向骤雨"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "竖直雨滴"),
        S.Mode(Opts.Color3, "单色"),
        S.Color("color", "主色", "#4aa8ff"),
        S.Color("color2", "次色", "#9fe8ff"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Loop(),
        S.Direction("60", S.When("style", "斜向骤雨")),
        S.Bool("reverse", "反向", "false"),
        S.Slider("density", "密度", "0.45", 0, 1, 0.05),
        S.Slider("trail", "尾迹长度", "0.18", 0.05, 0.5, 0.01),
        S.Slider("speed", "速度", "5", 1, 10, 1),
        S.Bg(),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _dir = 60f;
    private bool _reverse;
    private float _density = 0.45f;
    private float _trail = 0.18f;
    private float _speed = 5f;

    public override string Id => EffectId;
    public override string Name => "雨滴";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _dir = p.GetFloat("direction");
        _reverse = p.GetBool("reverse");
        _density = Math.Clamp(p.GetFloat("density"), 0f, 1f);
        _trail = MathF.Max(0.02f, p.GetFloat("trail"));
        _speed = p.GetFloat("speed");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        var leds = ctx.Leds;
        var bg = _c.BgOrTransparent();
        int lanes = 6 + (int)(_density * 28f);
        for (int i = 0; i < leds.Length; i++)
        {
            var l = leds[i];
            float along, across;
            if (_style == 2)
            {
                along = Fx.AngleU(_dir, l.X, l.Y);
                across = Fx.AngleV(_dir, l.X, l.Y);
            }
            else
            {
                along = l.Y;
                across = l.X;
            }
            if (_reverse) along = 1f - along;
            int lane = Math.Clamp((int)(across * lanes), 0, lanes - 1);
            float h1 = Fx.Hash(lane * 131 + 13), h2 = Fx.Hash(lane * 733 + 7);
            float speedMul = _style == 1 ? 1.7f : _style == 2 ? 1.25f : 1f;
            float head = Fx.Frac(t * speedMul * (0.65f + 0.7f * h2) + h1);
            float d = head - along;
            if (d < 0f) d += 1f;
            if (d >= _trail)
            {
                frame[i] = bg;
                continue;
            }
            float f;
            if (_style == 0)
            {
                f = (1f - d / _trail) * (0.55f + 0.45f * h2);
            }
            else if (_style == 1)
            {
                float fade = MathF.Pow(1f - d / _trail, 1.8f);
                float headBoost = d < 0.035f ? 1f : 0.7f;
                int seg = (int)(d * 14f);
                float flick = 0.7f + 0.3f * Fx.Hash(lane * 37 + seg * 101 + (int)MathF.Floor(t * 14f) * 13);
                f = fade * headBoost * flick;
            }
            else
            {
                f = (1f - d / _trail) * (0.6f + 0.4f * h2);
            }
            if (f < 0.01f)
            {
                frame[i] = bg;
                continue;
            }
            var col = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, h2)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, lane * 0.27f + h1, _c.Bounce);
            frame[i] = Fx.Lit(_c, col, f);
        }
    }
}
