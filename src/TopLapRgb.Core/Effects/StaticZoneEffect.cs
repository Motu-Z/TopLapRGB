namespace TopLapRgb.Core.Effects;

public sealed class StaticZoneEffect : LightEffect
{
    public const string EffectId = "static-zone";

    /// <summary>内置 4 个固定分区规范键名（87/85 键小布局自动隐藏 numpad）。</summary>
    public static readonly string[] BuiltInZoneIds = ["main", "function", "arrows", "numpad"];

    /// <summary>自定义分区总数上限（超出应引导改用 custom-paint）。</summary>
    public const int MaxCustomZones = Fx.MaxCustomZones;

    private static readonly ParamDef[] Defs =
    [
        new("palette", "分区调色盘", ParamKind.Palette, Fx.GroupColor, "#ff7a1a,#ffd23f,#38d996,#4aa8ff", 1, Fx.MaxPaletteColors, 1),
        S.BgColor(),
    ];

    private readonly RgbColor[] _pal = new RgbColor[Fx.MaxPaletteColors];
    private int _palCount = 4;
    private RgbColor _bg = RgbColor.Transparent;

    public override string Id => EffectId;
    public override string Name => "区块";
    public override string MinCap => "4zone";
    public override bool IsStatic => true;
    public override bool SupportsKeyColors => false;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.ZonePal);
        _bg = p.GetColor("bgColor");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        for (int i = 0; i < count; i++)
        {
            int z = leds[i].Zone;
            if (z < 0)
            {
                frame[i] = _bg;
                continue;
            }
            int idx = ((z % _palCount) + _palCount) % _palCount;
            frame[i] = Fx.Compose(_pal[idx], _bg);
        }
    }
}
