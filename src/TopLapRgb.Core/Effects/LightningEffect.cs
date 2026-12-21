namespace TopLapRgb.Core.Effects;

public sealed class LightningEffect : LightEffect
{
    public const string EffectId = "lightning";

    private static readonly string[] Styles = ["arc", "multi"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "arc"),
        S.Mode(Opts.Color3, "dual"),
        S.Color("color", "电光色", "#9fe8ff"),
        S.Color("color2", "电弧辅色", "#3b6bff"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Slider("concurrent", "并发上限", "2", 1, 4, 1, S.When("style", "multi")),
        S.Slider("width", "电弧宽度", "0.08", 0.02, 0.2, 0.01),
        S.Speed("速度", "0.55"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private int _concurrent = 2;
    private float _width = 0.08f;
    private float _speed = 0.55f;

    public override string Id => EffectId;
    public override string Name => "闪电";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _concurrent = Math.Clamp((int)MathF.Round(p.GetFloat("concurrent")), 1, 4);
        _width = MathF.Max(0.01f, p.GetFloat("width"));
        _speed = p.GetFloat("speed");
    }

    private RgbColor MixColor(float t) => _c.Mode switch
    {
        0 => _c.C1,
        1 => RgbColor.Lerp(_c.C2, _c.C1, t),
        _ => Fx.PaletteAt(_c.Pal, _c.PalCount, t, _c.Bounce),
    };

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        var bg = _c.Bg;
        for (int i = 0; i < leds.Length; i++) frame[i] = bg;

        float t = (float)(ctx.Time * Fx.Rate(_speed));
        int slots = _style == 1 ? _concurrent : 1;
        for (int s = 0; s < slots; s++)
        {
            float st = t + Fx.Hash(s * 977 + 31) * 5f + s * 0.27f;
            int cyc = (int)MathF.Floor(st);
            float local = st - cyc;
            if (local >= 0.36f) continue;
            float peak;
            if (local < 0.06f) peak = 1f;
            else if (local < 0.11f) peak = 0.12f;
            else if (local < 0.17f) peak = 0.85f;
            else peak = 0.85f * MathF.Exp(-(local - 0.17f) * 12f);
            if (peak < 0.01f) continue;
            float bx = Fx.Hash(cyc * 131 + s * 977 + 7);
            float slant = (Fx.Hash(cyc * 733 + s * 311 + 3) - 0.5f) * 0.22f;
            float flick = 0.8f + 0.2f * MathF.Sin(local * 140f + s);
            bool ambient = local < 0.17f;
            float ambLevel = peak * 0.14f;
            for (int i = 0; i < leds.Length; i++)
            {
                if (ambient) Fx.Glow(ref frame[i], MixColor(0f), ambLevel);
                float y = leds[i].Y;
                int seg = Math.Clamp((int)(y * 6f), 0, 5);
                float jitter = (Fx.Hash(cyc * 311 + s * 977 + seg * 53) - 0.5f) * 0.14f;
                float pathX = bx + slant * (y - 0.5f) + jitter;
                float dist = MathF.Abs(leds[i].X - pathX);
                float w = _width * (1.15f - 0.45f * y) * (0.7f + 0.3f * peak);
                float core = MathF.Exp(-(dist * dist) / (w * w));
                float inten = core * peak * flick;
                if (inten < 0.015f) continue;
                var col = MixColor(Math.Clamp(core * 1.25f, 0f, 1f));
                Fx.Glow(ref frame[i], col, inten);
            }
        }
    }
}
