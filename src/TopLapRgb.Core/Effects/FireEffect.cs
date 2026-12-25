namespace TopLapRgb.Core.Effects;

public sealed class FireEffect : LightEffect
{
    public const string EffectId = "fire";

    private static readonly string[] Styles = ["rising", "ember"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "rising"),
        new("palette", "焰色阶", ParamKind.Palette, Fx.GroupColor, "#240400,#7a1200,#ff4d00,#ffb300,#fff1a8", 3, Fx.MaxPaletteColors, 1),
        S.Slider("intensity", "烈度", "0.8", 0.1, 1, 0.05),
        S.Speed("速率", "1.0"),
        S.Slider("sparks", "火星密度", "0.5", 0, 1, 0.05),
        S.BgColor(),
    ];

    private readonly RgbColor[] _pal = new RgbColor[Fx.MaxPaletteColors];
    private int _palCount = 2;
    private RgbColor _bg = RgbColor.Transparent;
    private int _style;
    private float _intensity = 0.8f;
    private float _sparks = 0.5f;
    private float _speed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "火焰";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.FirePal);
        _bg = p.GetColor("bgColor");
        _intensity = Math.Clamp(p.GetFloat("intensity"), 0.05f, 1f);
        _sparks = Math.Clamp(p.GetFloat("sparks"), 0f, 1f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed, 0.7f);
        float p5 = (float)(td * 5.0 - Math.Floor(td * 5.0 / Math.Tau) * Math.Tau);
        float p4 = (float)(td * 4.0 - Math.Floor(td * 4.0 / Math.Tau) * Math.Tau);
        float p35 = (float)(td * 3.5 - Math.Floor(td * 3.5 / Math.Tau) * Math.Tau);
        float scroll = (float)(td * 1.1 % 240.0);
        int tick6 = (int)Math.Floor(td * 6.0);
        var leds = ctx.Leds;
        const float cool = 0.5f;
        float sparkGate = 1f - 0.07f * _sparks;
        int count = Math.Min(frame.Length, leds.Length);
        for (int i = 0; i < count; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            // 纵向连续滚动的噪声取样，避免整屏离散刷新造成卡顿观感。
            float ys = y * 10f + scroll;
            int yi = (int)MathF.Floor(ys);
            float yf = ys - yi;
            int ix = (int)MathF.Floor(x * 16f);
            float n0 = Fx.Hash(ix * 73 + yi * 197) - 0.5f;
            float n1 = Fx.Hash(ix * 73 + (yi + 1) * 197) - 0.5f;
            float n = n0 + (n1 - n0) * yf;
            float heat;
            if (_style == 0)
            {
                // Y=0 顶 / Y=1 底：底部热、向上翻卷并冷却消散。
                float turb = 0.5f + 0.5f * MathF.Sin(x * 11f + p5 + MathF.Sin(y * 7f + p35) * 1.3f);
                turb += n * 0.28f;
                float baseHeat = y * (0.85f + 0.45f * _intensity);
                heat = baseHeat - (1f - cool) * 0.1f + (turb - 0.5f) * (0.3f + 0.45f * (1f - cool)) - (1f - y) * (1f - y) * cool * 0.35f;
            }
            else
            {
                float dx = (x - 0.5f) * ctx.Aspect, dy = y - 0.5f;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float turb = 0.5f + 0.5f * MathF.Sin((x + y) * 14f + p4 + MathF.Sin(dist * 18f - p5) * 1.1f);
                turb += n * 0.28f;
                heat = (1f - dist / 0.62f) * (0.55f + 0.5f * _intensity) + (turb - 0.5f) * 0.35f * (1f - cool) - (1f - cool) * 0.08f;
            }
            if (_sparks > 0f && Fx.Hash(i * 131 + tick6 * 977) > sparkGate)
                heat = MathF.Min(1f, heat + 0.55f);
            float h01 = Math.Clamp(heat, 0f, 1f);
            // 按热度与 _bg 做线性光 Alpha 合成，避免不透明调色盘盖死底色。
            frame[i] = h01 <= 0.001f ? _bg : Fx.Lit(_bg, Fx.PaletteClamp(_pal, _palCount, h01), h01);
        }
    }
}
