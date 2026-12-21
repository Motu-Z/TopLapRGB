namespace TopLapRgb.Core.Effects;

public sealed class HeatmapEffect : LightEffect
{
    public const string EffectId = "heatmap";

    private static readonly ParamDef[] Defs =
    [
        new("palette", "冷→暖色阶", ParamKind.Palette, Fx.GroupColor, "#10204a,#1e78ff,#ffd23f,#ff3b1f", 2, 8, 1),
        S.Slider("decayTime", "冷却时长", "8", 0.5, 30, 0.5),
        S.Slider("sensitivity", "升温灵敏度", "0.3", 0.05, 1, 0.05),
        S.BgColor(),
    ];

    private readonly RgbColor[] _pal = new RgbColor[8];
    private int _palCount = 2;
    private RgbColor _bg = RgbColor.Transparent;
    private float[]? _heat;
    private float _decay = 8f;
    private float _sensitivity = 0.3f;

    public override string Id => EffectId;
    public override string Name => "按键热力图";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.HeatPal);
        _bg = p.GetColor("bgColor");
        _decay = MathF.Max(0.1f, p.GetFloat("decayTime"));
        _sensitivity = Math.Clamp(p.GetFloat("sensitivity"), 0.01f, 1f);
    }

    public override void Attach(int ledCount) => Ensure(ledCount);

    private void Ensure(int ledCount)
    {
        if (_heat == null || _heat.Length != ledCount) _heat = new float[ledCount];
    }

    public override void Trigger(int ledIndex, int zone, float x, float y, double time)
    {
        if (_heat == null) return;
        if ((uint)ledIndex >= (uint)_heat.Length) return;
        _heat[ledIndex] = MathF.Min(1f, _heat[ledIndex] + _sensitivity);
    }

    public override void Reset()
    {
        if (_heat != null) Array.Clear(_heat);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        Ensure(leds.Length);
        float k = ctx.Dt > 0f ? MathF.Exp(-ctx.Dt * (3f / _decay)) : 1f;
        var heat = _heat!;
        for (int i = 0; i < leds.Length; i++)
        {
            float h = heat[i];
            if (ctx.Dt > 0f)
            {
                h *= k;
                if (h < 0.002f) h = 0f;
                heat[i] = h;
            }
            frame[i] = h > 0f ? Fx.Compose(Fx.PaletteClamp(_pal, _palCount, h), _bg) : _bg;
        }
    }
}
