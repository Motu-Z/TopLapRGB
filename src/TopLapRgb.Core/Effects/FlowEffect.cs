namespace TopLapRgb.Core.Effects;

/// <summary>流光（原 AuroraEffect）：非规则有机流动与意境飘荡。</summary>
public sealed class FlowEffect : LightEffect
{
    public const string EffectId = "flow";

    private static readonly string[] Styles = ["cloud", "drift", "wisp"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "cloud"),
        S.Mode(Opts.Color3, "multi"),
        S.Color("color", "主色", "#22ffb0", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#b14dff", S.When("colorMode", "dual")),
        S.Palette("#22ffb0,#2f7bff,#b14dff,#ff5fa2", ["multi"]),
        S.Speed("速度", "1.0"),
        S.Slider("scale", "纹理密度", "1.0", 0.2, 3.0, 0.05),
        S.Slider("minBright", "暗部亮度", "0", 0, 1, 0.01),
        S.Loop(),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _scale = 1.0f;
    private float _speed = Fx.SpeedDefault;
    private float _minBright;

    public override string Id => EffectId;
    public override string Name => "流光";
    public override string MinCap => "1zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.AuroraPal);
        _style = p.GetEnum("style");
        _scale = Math.Clamp(p.GetFloat("scale"), 0.2f, 3.0f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 1f);
    }

    private static float WrapTau(double v) => (float)(v - Math.Floor(v / Math.Tau) * Math.Tau);

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed, 0.35f);
        float p07 = WrapTau(td * 0.7);
        float p05 = WrapTau(td * 0.5);
        float p06 = WrapTau(td * 0.6);
        float p045 = WrapTau(td * 0.45);
        float p14 = WrapTau(td * 1.4);
        float p10 = WrapTau(td);
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);

        for (int i = 0; i < count; i++)
        {
            var l = leds[i];
            float x = l.X, y = l.Y;
            float inten;
            float colorT;

            if (_style == 0) // cloud：柔边二维云雾漫染
            {
                float n = MathF.Sin(x * 3.1f * _scale + p07) * MathF.Cos(y * 2.7f * _scale - p05)
                    + 0.5f * MathF.Sin((x + y) * 4.3f * _scale - p06);
                float v = 0.5f + 0.5f * Math.Clamp(n * 0.68f, -1f, 1f);
                inten = _minBright + (1f - _minBright) * v;
                colorT = v;
            }
            else if (_style == 1) // drift：大块光斑缓慢交融游走
            {
                float cx1 = 0.5f + 0.38f * MathF.Sin(p045);
                float cy1 = 0.5f + 0.28f * MathF.Cos(p05);
                float cx2 = 0.5f + 0.36f * MathF.Cos(p06);
                float cy2 = 0.5f + 0.30f * MathF.Sin(p07);
                float d1 = (x - cx1) * (x - cx1) * ctx.Aspect * ctx.Aspect + (y - cy1) * (y - cy1);
                float d2 = (x - cx2) * (x - cx2) * ctx.Aspect * ctx.Aspect + (y - cy2) * (y - cy2);
                float g1 = MathF.Exp(-d1 * (2.5f + _scale));
                float g2 = MathF.Exp(-d2 * (2.5f + _scale));
                float v = Math.Clamp(g1 + g2 * 0.9f, 0f, 1f);
                inten = _minBright + (1f - _minBright) * v;
                colorT = g1 / MathF.Max(0.001f, g1 + g2);
            }
            else // wisp：带弧度飘荡流丝 / 剑气拖尾
            {
                float band = MathF.Sin(x * 4.5f * _scale - p14 + MathF.Sin(y * 5.0f * _scale + p10) * 1.15f);
                float ridge = MathF.Pow(MathF.Max(0f, band * 0.5f + 0.5f), 2.4f);
                float fade = 0.5f + 0.5f * MathF.Sin(y * 3.0f - p07);
                float v = Math.Clamp(ridge * (0.55f + 0.45f * fade), 0f, 1f);
                inten = _minBright + (1f - _minBright) * v;
                colorT = Fx.Frac(x * 0.6f + y * 0.4f + (float)(td * 0.18));
            }

            frame[i] = Fx.Lit(_c, _c.At(colorT), inten);
        }
    }
}
