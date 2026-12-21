namespace TopLapRgb.Core.Effects;

public sealed class StaticEffect : LightEffect
{
    public const string EffectId = "static";

    private static readonly string[] Styles = ["single", "linear", "zones", "perKey"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "single", Fx.GroupColor),
        S.Color("color", "主色", "#ffffff"),
        new("palette", "调色盘", ParamKind.Palette, Fx.GroupColor, "#ff7a1a,#ffd23f,#38d996,#4aa8ff", 2, 8, 1, VisibleWhen: S.When("style", "linear", "zones")),
        S.Direction(v: S.When("style", "linear")),
        S.BgColor(v: S.When("style", "perKey")),
    ];

    private readonly RgbColor[] _pal = new RgbColor[8];
    private int _palCount = 2;
    private RgbColor _base = new(255, 255, 255);
    private RgbColor _bg = RgbColor.Transparent;
    private int _style;
    private float _dir;
    private int _ledCount;

    public Dictionary<int, RgbColor> KeyColors { get; } = new();

    public override string Id => EffectId;
    public override string Name => "静态";
    public override string MinCap => "1zone";
    public override bool IsStatic => true;
    public override bool SupportsKeyColors => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Attach(int ledCount) => _ledCount = ledCount;

    public override void SetKeyColors(IReadOnlyDictionary<int, string>? keyColors)
    {
        KeyColors.Clear();
        if (keyColors == null) return;
        foreach (var kv in keyColors)
            if (kv.Key >= 0 && (_ledCount <= 0 || kv.Key < _ledCount))
                KeyColors[kv.Key] = RgbColor.FromHex(kv.Value);
    }

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _base = p.GetColor("color");
        _dir = p.GetFloat("direction");
        _bg = p.GetColor("bgColor");
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.ZonePal);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        for (int i = 0; i < leds.Length; i++)
        {
            if (KeyColors.TryGetValue(i, out var kc))
            {
                frame[i] = kc;
                continue;
            }
            if (_style == 3)
            {
                frame[i] = _bg;
                continue;
            }
            RgbColor c;
            if (_style == 1)
            {
                c = Fx.PaletteClamp(_pal, _palCount, Fx.AngleU(_dir, leds[i].X, leds[i].Y));
            }
            else if (_style == 2)
            {
                int z = leds[i].Zone;
                c = _pal[((z % _palCount) + _palCount) % _palCount];
            }
            else
            {
                c = _base;
            }
            frame[i] = c;
        }
    }

    public override void Reset() => KeyColors.Clear();
}
