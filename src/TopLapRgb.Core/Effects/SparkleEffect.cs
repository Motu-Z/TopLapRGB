namespace TopLapRgb.Core.Effects;

public sealed class SparkleEffect : LightEffect
{
    public const string EffectId = "sparkle";

    private static readonly string[] Styles = ["twinkle", "firefly", "burst"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "twinkle"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#ffffff"),
        S.Color("color2", "次色", "#9fe8ff"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Slider("density", "星点密度", "0.5", 0, 1, 0.05),
        S.Slider("fadeTime", "余晖时长", "0.8", 0.1, 3, 0.1),
        S.Speed("速度", "0.35"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _density = 0.5f;
    private float _fade = 0.8f;
    private float _speed = 0.35f;

    public override string Id => EffectId;
    public override string Name => "繁星";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _density = Math.Clamp(p.GetFloat("density"), 0f, 1f);
        _fade = MathF.Max(0.05f, p.GetFloat("fadeTime"));
        _speed = p.GetFloat("speed");
    }

    private RgbColor StarColor(int seed, float extra)
    {
        if (_c.Mode == 0) return _c.C1;
        if (_c.Mode == 1) return RgbColor.Lerp(_c.C1, _c.C2, Fx.Hash(seed * 53 + 3));
        return Fx.PaletteAt(_c.Pal, _c.PalCount, Fx.Hash(seed * 97 + 7) + extra, _c.Bounce);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        var bg = _c.Bg;
        float aspect = ctx.Aspect;
        float speedMul = 0.65f + 1.35f * Math.Clamp(_speed, 0f, 1f);
        float time = (float)ctx.Time;
        if (_style == 0)
        {
            for (int i = 0; i < leds.Length; i++)
            {
                var l = leds[i];
                if (Fx.Hash(l.Index * 17 + 5) > 0.15f + _density * 0.85f)
                {
                    frame[i] = bg;
                    continue;
                }
                float h1 = Fx.Hash(l.Index * 131 + 1), h2 = Fx.Hash(l.Index * 733 + 9);
                float cycle = MathF.Max(0.12f, _fade * (0.7f + 0.6f * h2)) / speedMul;
                float ph = Fx.Frac(time / cycle + h1 * 7f);
                float active = ph < 0.4f ? ph / 0.4f : -1f;
                float inten = active >= 0f ? MathF.Pow(MathF.Sin(active * MathF.PI), 3f) : 0f;
                frame[i] = inten > 0.01f ? Fx.Lit(_c, StarColor(l.Index, 0f), inten) : bg;
            }
            return;
        }
        if (_style == 1)
        {
            for (int i = 0; i < leds.Length; i++) frame[i] = bg;
            int flies = 2 + (int)(_density * 10f);
            float slow = (0.47f + 1.08f * Math.Clamp(_speed, 0f, 1f)) * 0.25f;
            const float sigma2 = 2f * 0.10f * 0.10f;
            for (int k = 0; k < flies; k++)
            {
                float h1 = Fx.Hash(k * 131 + 11), h2 = Fx.Hash(k * 733 + 17), h3 = Fx.Hash(k * 977 + 23), h4 = Fx.Hash(k * 1511 + 29), h5 = Fx.Hash(k * 2011 + 31);
                float fx = 0.5f + 0.42f * MathF.Sin(time * (0.5f + 0.4f * h4) * slow * MathF.Tau + h1 * MathF.Tau) + 0.06f * MathF.Sin(time * 0.9f + h3 * 6f);
                float fy = 0.5f + 0.42f * MathF.Sin(time * (0.45f + 0.35f * h5) * slow * MathF.Tau + h2 * MathF.Tau) + 0.06f * MathF.Sin(time * 1.1f + h4 * 6f);
                var col = StarColor(k * 13 + 1, 0f);
                float life = 0.65f + 0.35f * MathF.Sin(time * 1.7f + h1 * 20f);
                for (int i = 0; i < leds.Length; i++)
                {
                    float dx = (leds[i].X - fx) * aspect, dy = leds[i].Y - fy;
                    float g = MathF.Exp(-(dx * dx + dy * dy) / sigma2) * life;
                    if (g > 0.02f) Fx.Glow(ref frame[i], col, MathF.Min(1f, g));
                }
            }
            return;
        }
        for (int i = 0; i < leds.Length; i++) frame[i] = bg;
        int bursts = 3 + (int)(_density * 8f);
        for (int b = 0; b < bursts; b++)
        {
            float h1 = Fx.Hash(b * 131 + 5), h3 = Fx.Hash(b * 977 + 11), h4 = Fx.Hash(b * 1511 + 7);
            float cycle = MathF.Max(0.2f, _fade * (0.8f + 0.6f * h3)) / speedMul;
            float s = time / cycle + h1 * 3f;
            int c = (int)MathF.Floor(s);
            float ph = s - c;
            if (ph > 0.5f) continue;
            float ox = Fx.Hash(c * 131 + b * 977 + 3), oy = 0.1f + 0.8f * Fx.Hash(c * 733 + b * 311 + 7);
            float tn = ph / 0.5f;
            float radius = 0.012f + tn * 0.12f;
            float thick = 0.025f + 0.05f * tn;
            float fadeOut = 1f - tn;
            float inten = fadeOut * fadeOut * (0.7f + 0.3f * h4);
            var col = StarColor(b * 7 + 3, tn * 0.2f);
            for (int i = 0; i < leds.Length; i++)
            {
                float dx = (leds[i].X - ox) * aspect, dy = leds[i].Y - oy;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float dd = (dist - radius) / thick;
                float g = MathF.Exp(-dd * dd) * inten;
                if (tn < 0.18f)
                {
                    float core = MathF.Exp(-(dist * dist) / 0.0005f) * (1f - tn / 0.18f);
                    if (core > g) g = core;
                }
                if (g > 0.02f) Fx.Glow(ref frame[i], col, MathF.Min(1f, g));
            }
        }
    }
}
