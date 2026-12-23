namespace TopLapRgb.Core.Effects;

public sealed class FireEffect : LightEffect
{
    public const string EffectId = "fire";

    private static readonly string[] Styles = ["rising", "ember"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "rising"),
        new("palette", "焰色阶", ParamKind.Palette, Fx.GroupColor, "#240400,#7a1200,#ff4d00,#ffb300,#fff1a8", 1, 7, 1),
        S.Slider("intensity", "烈度", "0.8", 0.1, 1, 0.05),
        S.Slider("cooling", "衰减", "0.5", 0, 1, 0.05),
        S.Speed("速度", "0.35"),
        S.BgColor(),
    ];

    private readonly RgbColor[] _pal = new RgbColor[8];
    private int _palCount = 2;
    private RgbColor _bg = RgbColor.Transparent;
    private int _style;
    private float _intensity = 0.8f;
    private float _cooling = 0.5f;
    private float _speed = 0.35f;

    public override string Id => EffectId;
    public override string Name => "火焰";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.FirePal);
        _bg = p.GetColor("bgColor");
        _intensity = Math.Clamp(p.GetFloat("intensity"), 0.05f, 1f);
        _cooling = Math.Clamp(p.GetFloat("cooling"), 0f, 1f);
        _speed = p.GetFloat("speed");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed);
        float p5 = (float)(td * 5.0 - Math.Floor(td * 5.0 / Math.Tau) * Math.Tau);
        float p4 = (float)(td * 4.0 - Math.Floor(td * 4.0 / Math.Tau) * Math.Tau);
        float p35 = (float)(td * 3.5 - Math.Floor(td * 3.5 / Math.Tau) * Math.Tau);
        float scroll14 = (float)(td * 1.4 - Math.Floor(td * 1.4 / 100.0) * 100.0);
        int tick9 = (int)Math.Floor(td * 9.0);
        int tick6 = (int)Math.Floor(td * 6.0);
        var leds = ctx.Leds;
        float cool = _cooling;
        int count = Math.Min(frame.Length, leds.Length);
        for (int i = 0; i < count; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            float n = Fx.Hash((int)MathF.Floor(x * 16f) * 73 + (int)MathF.Floor((y + scroll14) * 10f) * 197 + tick9 * 31) - 0.5f;
            float heat;
            if (_style == 0)
            {
                float turb = 0.5f + 0.5f * MathF.Sin(x * 11f + p5 + MathF.Sin(y * 7f - p35) * 1.3f);
                turb += n * 0.28f;
                float baseHeat = (1f - y) * (0.85f + 0.45f * _intensity);
                heat = baseHeat - (1f - cool) * 0.1f + (turb - 0.5f) * (0.3f + 0.45f * (1f - cool)) - y * y * cool * 0.35f;
            }
            else
            {
                float dx = (x - 0.5f) * ctx.Aspect, dy = y - 0.5f;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float turb = 0.5f + 0.5f * MathF.Sin((x + y) * 14f + p4 + MathF.Sin(dist * 18f - p5) * 1.1f);
                turb += n * 0.28f;
                heat = (1f - dist / 0.62f) * (0.55f + 0.5f * _intensity) + (turb - 0.5f) * 0.35f * (1f - cool) - (1f - cool) * 0.08f;
            }
            if (y < 0.65f && Fx.Hash(i * 131 + tick6 * 977) > 0.965f)
                heat = MathF.Min(1f, heat + 0.55f);
            frame[i] = Fx.Compose(Fx.PaletteClamp(_pal, _palCount, Math.Clamp(heat, 0f, 1f)), _bg);
        }
    }
}
