namespace TopLapRgb.Core.Effects;

public sealed class LightningEffect : LightEffect
{
    public const string EffectId = "lightning";

    private static readonly string[] Styles = ["随机电弧", "多道并发"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "随机电弧"),
        S.Color("color", "电光色", "#9fe8ff"),
        S.Color("color2", "电弧辅色", "#3b6bff"),
        S.Slider("concurrent", "并发上限", "2", 1, 4, 1, S.When("style", "多道并发")),
        S.Slider("width", "电弧宽度", "0.08", 0.02, 0.2, 0.01),
        S.Slider("speed", "速度", "6", 1, 10, 1),
        S.Bg(),
        S.BgColor(),
    ];

    private RgbColor _c1 = RgbColor.FromHex("#9fe8ff");
    private RgbColor _c2 = RgbColor.FromHex("#3b6bff");
    private RgbColor _bg = new(0, 0, 0);
    private bool _bgEnabled;
    private int _style;
    private int _concurrent = 2;
    private float _width = 0.08f;
    private float _speed = 6f;

    public override string Id => EffectId;
    public override string Name => "闪电";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _c1 = p.GetColor("color");
        _c2 = p.GetColor("color2");
        _concurrent = Math.Clamp((int)MathF.Round(p.GetFloat("concurrent")), 1, 4);
        _width = MathF.Max(0.01f, p.GetFloat("width"));
        _speed = p.GetFloat("speed");
        _bgEnabled = p.GetBool("bgEnabled");
        _bg = p.GetColor("bgColor");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        var bg = _bgEnabled ? new RgbColor(_bg.R, _bg.G, _bg.B, 255) : RgbColor.Transparent;
        for (int i = 0; i < leds.Length; i++) frame[i] = bg;

        float t = (float)(ctx.Time * Fx.Rate(_speed));
        int slots = _style == 1 ? _concurrent : 1;
        for (int s = 0; s < slots; s++)
        {
            float st = t + Fx.Hash(s * 977 + 31) * 5f + s * 0.27f;
            int cyc = (int)MathF.Floor(st);
            float local = st - cyc;
            if (local >= 0.30f) continue;
            float peak = local < 0.10f ? 1f : MathF.Exp(-(local - 0.10f) * 14f);
            if (peak < 0.01f) continue;
            float bx = Fx.Hash(cyc * 131 + s * 977 + 7);
            float slant = (Fx.Hash(cyc * 733 + s * 311 + 3) - 0.5f) * 0.22f;
            float bendAmp = 0.025f + 0.035f * Fx.Hash(cyc * 977 + s * 151 + 5);
            float bendFreq = 9f + 6f * Fx.Hash(cyc * 311 + s * 733 + 11);
            float bendPhase = Fx.Hash(cyc * 53 + s * 99 + 2) * MathF.Tau;
            float flick = 0.8f + 0.2f * MathF.Sin(local * 140f + s);
            for (int i = 0; i < leds.Length; i++)
            {
                float y = leds[i].Y;
                float pathX = bx + slant * (y - 0.5f) + bendAmp * MathF.Sin(y * bendFreq + bendPhase);
                float dist = MathF.Abs(leds[i].X - pathX);
                float w = _width * (1.15f - 0.45f * y) * (0.7f + 0.3f * peak);
                float core = MathF.Exp(-(dist * dist) / (w * w));
                float inten = core * peak * flick;
                if (inten < 0.015f) continue;
                var col = RgbColor.Lerp(_c2, _c1, Math.Clamp(core * 1.25f, 0f, 1f));
                var prev = frame[i];
                if (_bgEnabled)
                {
                    frame[i] = new RgbColor(
                        RgbColor.ToByte(prev.R + col.R * inten),
                        RgbColor.ToByte(prev.G + col.G * inten),
                        RgbColor.ToByte(prev.B + col.B * inten), 255);
                }
                else
                {
                    float lit = prev.A == 0 ? inten : inten + prev.A / 255f;
                    byte a = RgbColor.ToByte(MathF.Min(1f, lit) * 255f);
                    if (a > prev.A) frame[i] = new RgbColor(col.R, col.G, col.B, a);
                }
            }
        }
    }
}
