namespace TopLapRgb.Core.Effects;

public sealed class StaticGradientEffect : LightEffect
{
    public const string EffectId = "static-gradient";

    private static readonly ParamDef[] Defs =
    [
        new("palette", "调色盘", ParamKind.Palette, Fx.GroupColor, "#ff7a1a,#ffd23f,#38d996,#4aa8ff", 2, Fx.MaxPaletteColors, 1),
        S.Direction("0"),
        S.Slider("spread", "渐变跨度", "0.35", 0, 1, 0.05),
        new("paletteLoop", "调色盘循环", ParamKind.Enum, Fx.GroupColor, "bounce", Options: Opts.Loop),
    ];

    private readonly RgbColor[] _pal = new RgbColor[Fx.MaxPaletteColors];
    private int _palCount = 2;
    private float _dir;
    private float _spread = 0.35f;
    private bool _bounce = true;

    public override string Id => EffectId;
    public override string Name => "渐变";
    public override string MinCap => "1zone";
    public override bool IsStatic => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.ZonePal);
        _dir = p.GetFloat("direction");
        _spread = Math.Clamp(p.GetFloat("spread"), 0f, 1f);
        _bounce = p.GetEnum("paletteLoop") == 1;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        float scale = 0.25f + _spread * 1.75f;
        for (int i = 0; i < count; i++)
        {
            float u = Fx.AngleU(_dir, leds[i].X, leds[i].Y);
            frame[i] = Fx.PaletteAt(_pal, _palCount, u * scale, _bounce);
        }
    }
}
