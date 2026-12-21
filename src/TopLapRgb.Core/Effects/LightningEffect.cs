namespace TopLapRgb.Core.Effects;

public sealed class LightningEffect : LightEffect
{
    public const string EffectId = "lightning";

    private static readonly string[] Styles = ["storm", "arc", "sheet"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "storm"),
        S.Mode(Opts.Color3, "dual"),
        S.Color("color", "电光色", "#9fe8ff"),
        S.Color("color2", "电弧辅色", "#3b6bff"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Slider("concurrent", "并发上限", "2", 1, 4, 1, S.When("style", "storm", "arc")),
        S.Slider("width", "电弧宽度", "0.08", 0.02, 0.2, 0.01, S.When("style", "storm", "arc")),
        S.Slider("skyFlash", "苍穹闪光", "0.6", 0, 1, 0.05, S.When("style", "storm")),
        S.Speed("速度", "0.55"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private int _concurrent = 2;
    private float _width = 0.08f;
    private float _skyFlash = 0.6f;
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
        _skyFlash = Math.Clamp(p.GetFloat("skyFlash"), 0f, 1f);
        _speed = p.GetFloat("speed");
    }

    private RgbColor PickPaletteColor(int seed)
    {
        int count = _c.PalCount > 0 ? _c.PalCount : 1;
        int idx = (int)(Fx.Hash(seed) * count);
        if ((uint)idx >= (uint)count) idx = 0;
        return _c.Pal[idx];
    }

    private RgbColor HaloOrSkyColor(int seed) => _c.Mode switch
    {
        0 => _c.C1,
        1 => _c.C2,
        _ => PickPaletteColor(seed),
    };

    private RgbColor CoreColor(int seed) => _c.Mode switch
    {
        0 => _c.C1,
        1 => _c.C1,
        _ => PickPaletteColor(seed),
    };

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        var bg = _c.Bg;
        for (int i = 0; i < leds.Length; i++) frame[i] = bg;

        float t = (float)(ctx.Time * Fx.Rate(_speed));
        float aspect = ctx.Aspect;

        if (_style == 2)
        {
            // 云闪（sheet）：以随机云团中心 (cx, cy) 在全键盘产生大范围柔和径向放电闪光
            for (int s = 0; s < 2; s++)
            {
                float st = t * 0.85f + Fx.Hash(s * 613 + 17) * 4f + s * 0.43f;
                int cyc = (int)MathF.Floor(st);
                float local = st - cyc;
                if (local >= 0.48f) continue;

                float flash;
                if (local < 0.06f) flash = 1f;
                else if (local < 0.12f) flash = 0.28f;
                else if (local < 0.20f) flash = 0.72f;
                else flash = 0.72f * MathF.Exp(-(local - 0.20f) * 8.5f);
                if (flash < 0.01f) continue;

                float cx = 0.15f + Fx.Hash(cyc * 193 + s * 977 + 5) * 0.7f;
                float cy = 0.15f + Fx.Hash(cyc * 317 + s * 547 + 9) * 0.7f;
                float radius = 0.42f + Fx.Hash(cyc * 733 + s * 131 + 3) * 0.45f;
                float invR2 = 1f / (radius * radius);
                int seed = cyc * 271 + s * 613 + 11;
                RgbColor outerCol = HaloOrSkyColor(seed);
                RgbColor centerCol = CoreColor(seed);

                for (int i = 0; i < leds.Length; i++)
                {
                    float dx = (leds[i].X - cx) * aspect;
                    float dy = leds[i].Y - cy;
                    float glow = MathF.Exp(-(dx * dx + dy * dy) * invR2);
                    float inten = glow * flash;
                    if (inten < 0.015f) continue;
                    RgbColor col = _c.Mode == 1
                        ? RgbColor.Lerp(outerCol, centerCol, Math.Clamp(glow * 1.2f, 0f, 1f))
                        : centerCol;
                    Fx.Glow(ref frame[i], col, inten);
                }
            }
            return;
        }

        // storm（自然雷暴）与 arc（纯净电弧）：每周期随机激活 1.._concurrent 条电弧
        int baseCyc = (int)MathF.Floor(t);
        int maxSlots = Math.Clamp(_concurrent, 1, 4);
        int activeSlots = 1 + (int)(Fx.Hash(baseCyc * 431 + 29) * maxSlots);
        if (activeSlots > maxSlots) activeSlots = maxSlots;

        if (_style == 0 && _skyFlash > 0f)
        {
            float skyFlash = 0f;
            int strongestSeed = 0;
            for (int s = 0; s < activeSlots; s++)
            {
                float st = t + Fx.Hash(s * 977 + 31) * 5f + s * 0.27f;
                int cyc = (int)MathF.Floor(st);
                float local = st - cyc;
                if (local >= 0.36f) continue;
                bool isStrong = Fx.Hash(cyc * 547 + s * 223 + 19) < 0.30f;
                if (!isStrong) continue;

                float flash;
                if (local < 0.05f) flash = 1f;
                else if (local < 0.09f) flash = 0.22f;
                else if (local < 0.14f) flash = 0.68f;
                else flash = 0.68f * MathF.Exp(-(local - 0.14f) * 16f);
                if (flash > skyFlash)
                {
                    skyFlash = flash;
                    strongestSeed = cyc * 271 + s * 613 + 11;
                }
            }

            float skyLevel = skyFlash * _skyFlash * 0.45f;
            if (skyLevel > 0.01f)
            {
                RgbColor skyCol = HaloOrSkyColor(strongestSeed);
                for (int i = 0; i < leds.Length; i++)
                    Fx.Glow(ref frame[i], skyCol, skyLevel);
            }
        }

        for (int s = 0; s < activeSlots; s++)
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
            int seed = cyc * 271 + s * 613 + 11;
            RgbColor coreCol = CoreColor(seed);
            RgbColor haloCol = HaloOrSkyColor(seed);

            for (int i = 0; i < leds.Length; i++)
            {
                float y = leds[i].Y;
                int seg = Math.Clamp((int)(y * 6f), 0, 5);
                float jitter = (Fx.Hash(cyc * 311 + s * 977 + seg * 53) - 0.5f) * 0.14f;
                float pathX = bx + slant * (y - 0.5f) + jitter;
                float dist = MathF.Abs(leds[i].X - pathX);
                float w = _width * (1.15f - 0.45f * y) * (0.7f + 0.3f * peak);
                float core = MathF.Exp(-(dist * dist) / (w * w));
                float inten = core * peak * flick;
                if (inten < 0.015f) continue;
                RgbColor col = _c.Mode == 1
                    ? RgbColor.Lerp(haloCol, coreCol, Math.Clamp(core * 1.25f, 0f, 1f))
                    : coreCol;
                Fx.Glow(ref frame[i], col, inten);
            }
        }
    }
}
