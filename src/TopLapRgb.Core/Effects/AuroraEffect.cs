namespace TopLapRgb.Core.Effects;

public sealed class AuroraEffect : LightEffect
{
    public const string EffectId = "aurora";

    private static readonly string[] Styles = ["smooth", "cloud", "row", "sand"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "smooth"),
        S.Palette("#22ffb0,#2f7bff,#b14dff,#ff5fa2"),
        S.Loop(),
        S.Slider("scale", "纹理密度", "1", 0.2, 3, 0.05, S.When("style", "smooth", "cloud", "sand")),
        S.Slider("tail", "拖尾长度", "0.4", 0.1, 1, 0.05, S.When("style", "row")),
        S.Speed("速度", "0.2"),
        S.Slider("brightness", "亮度", "1", 0, 1, 0.05),
        S.Slider("minBright", "暗部亮度", "0.05", 0, 0.6, 0.01),
        S.BgColor(),
    ];

    private readonly RgbColor[] _pal = new RgbColor[8];
    private int _palCount = 2;
    private bool _bounce = true;
    private RgbColor _bg = RgbColor.Transparent;
    private int _style;
    private float _scale = 1f;
    private float _tail = 0.4f;
    private float _speed = 0.2f;
    private float _brightness = 1f;
    private float _minBright = 0.05f;

    public override string Id => EffectId;
    public override string Name => "极光";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.AuroraPal);
        _bounce = p.GetEnum("paletteLoop") == 1;
        _bg = p.GetColor("bgColor");
        _scale = MathF.Max(0.05f, p.GetFloat("scale"));
        _tail = MathF.Max(0.02f, p.GetFloat("tail"));
        _speed = p.GetFloat("speed");
        _brightness = Math.Clamp(p.GetFloat("brightness"), 0f, 1f);
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 0.6f);
    }

    private static float WrapUnit(double v) => (float)(v - Math.Floor(v));
    private static float WrapTau(double v) => (float)(v - Math.Floor(v / Math.Tau) * Math.Tau);

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed);
        float p07 = WrapTau(td * 0.7);
        float p05 = WrapTau(td * 0.5);
        float p06 = WrapTau(td * 0.6);
        float p045 = WrapTau(td * 0.45);
        float p14 = WrapTau(td * 1.4);
        float p20 = WrapTau(td * 2.0);
        float p10 = WrapTau(td);
        float pal035 = WrapUnit(td * 0.35);
        float pal012 = WrapUnit(td * 0.12);
        float pal16 = WrapUnit(td * 1.6);
        float mPhase = WrapUnit(td * 0.25);
        double sBase = td * 0.55;
        int grainTick = (int)Math.Floor(td * 12.0);
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        for (int i = 0; i < count; i++)
        {
            var l = leds[i];
            float x = l.X, y = l.Y;
            RgbColor c;
            float level;
            if (_style == 0)
            {
                float wx = x + 0.08f * MathF.Sin(y * 5.3f * _scale + p07) + 0.04f * MathF.Cos(x * 7.1f * _scale - p05);
                float wy = y + 0.06f * MathF.Cos(x * 4.7f * _scale + p06);
                float p = wx * _scale * 0.9f + 0.25f * MathF.Sin(wy * _scale * 5f + p20) + pal035;
                float m = 0.5f + 0.5f * MathF.Sin(((wx * _scale * 2.2f - wy * _scale * 1.7f) * 0.25f + mPhase) * MathF.Tau);
                c = Fx.PaletteAt(_pal, _palCount, p, _bounce);
                level = _minBright + (1f - _minBright) * m;
            }
            else if (_style == 1)
            {
                float wx = x + 0.08f * MathF.Sin(y * 5.3f * _scale + p07) + 0.04f * MathF.Cos(x * 7.1f * _scale - p05);
                float wy = y + 0.06f * MathF.Cos(x * 4.7f * _scale + p06);
                float warp = 0.55f * MathF.Sin(wx * _scale * 3.1f + p06) + 0.45f * MathF.Sin(wy * _scale * 2.3f - p045 + 1.3f);
                float p = (wx + wy) * 0.25f * _scale + warp * 0.22f + pal012;
                float cloud = 0.5f + 0.5f * MathF.Sin((warp + wx * _scale) * MathF.Tau * 0.5f);
                c = Fx.PaletteAt(_pal, _palCount, p, _bounce);
                level = _minBright + (1f - _minBright) * cloud;
            }
            else if (_style == 2)
            {
                int row = l.Row;
                float h1 = Fx.Hash(row * 131 + 7);
                double s = sBase + h1 * 3.0;
                double cycleD = Math.Floor(s);
                int cycle = (int)cycleD;
                float local = (float)(s - cycleD);
                float origin = Fx.Hash(row * 977 + cycle * 31 + 5);
                float bound = MathF.Max(origin, 1f - origin);
                float r = local * bound * 1.15f;
                float d = MathF.Abs(x - origin);
                float width = MathF.Max(0.04f, _tail * 0.6f);
                float q = 1f - (r - d) / width;
                float inten = d <= r && q > 0f ? q * q : 0f;
                inten *= MathF.Min(1f, local * 12f) * MathF.Min(1f, (1f - local) * 4f);
                c = Fx.PaletteAt(_pal, _palCount, row * 0.17f + local * 0.25f, _bounce);
                level = inten;
            }
            else
            {
                float wave = MathF.Sin(x * _scale * 6.5f + p14 + y * 2.2f) * 0.12f;
                float band = y * _scale * 2.2f - pal16 + wave + 0.08f * MathF.Sin(x * _scale * 11f - p10);
                c = Fx.PaletteAt(_pal, _palCount, band, _bounce);
                float grain = 0.82f + 0.18f * Fx.Hash(l.Index * 7 + grainTick * 131);
                float bandLevel = 0.5f + 0.5f * MathF.Sin(band * MathF.Tau);
                level = grain * (_minBright + (1f - _minBright) * bandLevel);
            }
            frame[i] = Fx.Lit(_bg, c, level * _brightness);
        }
    }
}
