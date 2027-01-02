namespace TopLapRgb.Core.Effects;

public sealed class LightningEffect : LightEffect
{
    public const string EffectId = "lightning";

    private static readonly string[] Styles = ["storm", "sheet"];
    private const float KeyUnitNorm = 1f / 22f;

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "storm"),
        S.Mode(Opts.Color3, "dual"),
        S.Color("color", "电光色", "#9fe8ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "电弧辅色", "#3b6bff", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Speed("速率", "1.0"),
        S.Slider("skyFlash", "苍穹闪光", "0.6", 0, 1, 0.05, S.When("style", "storm")),
        S.Slider("bolts", "并发上限", "2", 1, 4, 1, S.When("style", "storm")),
        S.Slider("width", "电弧宽度", "0.7", 0.3, 3.0, 0.1, S.When("style", "storm")),
        S.BgColor(),
    ];

    private const int MaxSlots = 4;
    private readonly ColorSet _c = new();
    private readonly int[] _slotCycle = { int.MinValue, int.MinValue, int.MinValue, int.MinValue };
    private readonly bool[] _slotEnabled = new bool[MaxSlots];
    private int _style;
    private int _bolts = 2;
    private float _widthKeyUnits = 0.7f;
    private float _skyFlash = 0.6f;
    private float _speed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "闪电";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _bolts = Math.Clamp((int)MathF.Round(p.GetFloat("bolts")), 1, 4);
        _widthKeyUnits = Math.Clamp(p.GetFloat("width"), 0.3f, 3.0f);
        _skyFlash = Math.Clamp(p.GetFloat("skyFlash"), 0f, 1f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    private RgbColor PickPaletteColor(int seed) =>
        Fx.PaletteAt(_c.Pal, _c.PalCount, Fx.Hash(seed), _c.Bounce);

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
        int count = Math.Min(frame.Length, leds.Length);
        frame[..count].Fill(_c.Bg);

        float t = (float)(ctx.Time * Fx.Rate(_speed, 0.55f));
        float aspect = ctx.Aspect;

        if (_style == 1) // sheet 云闪
        {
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
                // 槽位在 0.48 截止，衰减尾巴先平滑收到零，避免余光瞬间熄灭。
                if (local > 0.42f) flash *= Math.Clamp((0.48f - local) / 0.06f, 0f, 1f);
                if (flash < 0.01f) continue;

                float cx = 0.15f + Fx.Hash(cyc * 193 + s * 977 + 5) * 0.7f;
                float cy = 0.15f + Fx.Hash(cyc * 317 + s * 547 + 9) * 0.7f;
                float radius = 0.42f + Fx.Hash(cyc * 733 + s * 131 + 3) * 0.45f;
                float invR2 = 1f / (radius * radius);
                int seed = cyc * 271 + s * 613 + 11;
                RgbColor outerCol = HaloOrSkyColor(seed);
                RgbColor centerCol = CoreColor(seed);

                for (int i = 0; i < count; i++)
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

        // storm：固定 4 个槽位，_bolts 仅在槽位新周期起点锁存，调低滑块不截断正在闪烁的电弧。
        float boltWidth = _widthKeyUnits * KeyUnitNorm * aspect;
        for (int s = 0; s < MaxSlots; s++)
        {
            float st = t + Fx.Hash(s * 977 + 31) * 5f + s * 0.27f;
            int cyc = (int)MathF.Floor(st);
            float local = st - cyc;
            if (_slotCycle[s] != cyc)
            {
                _slotCycle[s] = cyc;
                _slotEnabled[s] = s < _bolts;
            }
            if (!_slotEnabled[s] || local >= 0.36f) continue;

            float bx = Fx.Hash(cyc * 131 + s * 977 + 7);
            int seed = cyc * 271 + s * 613 + 11;

            if (_skyFlash > 0f && Fx.Hash(cyc * 547 + s * 223 + 19) < 0.30f)
            {
                float skyFlash = local < 0.05f ? 1f : local < 0.09f ? 0.22f : local < 0.14f ? 0.68f : 0.68f * MathF.Exp(-(local - 0.14f) * 16f);
                if (local > 0.30f) skyFlash *= Math.Clamp((0.36f - local) / 0.06f, 0f, 1f);
                float skyLevel = skyFlash * _skyFlash * 0.45f;
                if (skyLevel > 0.01f)
                {
                    // 云闪亮度以落雷点上方为中心随距离衰减，不再全键盘均亮。
                    RgbColor skyCol = HaloOrSkyColor(seed);
                    for (int i = 0; i < count; i++)
                    {
                        float dxs = (leds[i].X - bx) * aspect;
                        float dys = leds[i].Y - 0.12f;
                        float fall = MathF.Exp(-(dxs * dxs + dys * dys) * 2.2f);
                        if (skyLevel * fall > 0.01f) Fx.Glow(ref frame[i], skyCol, skyLevel * fall);
                    }
                }
            }

            float peak;
            if (local < 0.06f) peak = 1f;
            else if (local < 0.11f) peak = 0.12f;
            else if (local < 0.17f) peak = 0.85f;
            else peak = 0.85f * MathF.Exp(-(local - 0.17f) * 12f);
            // 槽位在 0.36 截止，电弧余晖先平滑收到零再重掷下一轮位置。
            if (local > 0.30f) peak *= Math.Clamp((0.36f - local) / 0.06f, 0f, 1f);
            if (peak < 0.01f) continue;

            float slant = (Fx.Hash(cyc * 733 + s * 311 + 3) - 0.5f) * 0.22f;
            float flick = 0.8f + 0.2f * MathF.Sin(local * 140f + s);
            RgbColor coreCol = CoreColor(seed);
            RgbColor haloCol = HaloOrSkyColor(seed);

            for (int i = 0; i < count; i++)
            {
                float y = leds[i].Y;
                int seg = Math.Clamp((int)(y * 6f), 0, 5);
                float jitter = (Fx.Hash(cyc * 311 + s * 977 + seg * 53) - 0.5f) * 0.14f;
                float pathX = bx + slant * (y - 0.5f) + jitter;
                float dist = MathF.Abs(leds[i].X - pathX) * aspect;
                float w = boltWidth * (1.15f - 0.45f * y) * (0.7f + 0.3f * peak);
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
