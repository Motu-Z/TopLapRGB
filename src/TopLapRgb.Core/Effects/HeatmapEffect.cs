namespace TopLapRgb.Core.Effects;

public sealed class HeatmapEffect : LightEffect
{
    public const string EffectId = "heatmap";

    private static readonly ParamDef[] Defs =
    [
        new("palette", "冷→暖色阶", ParamKind.Palette, Fx.GroupColor, "#10204a,#1e78ff,#ffd23f,#ff3b1f", 2, Fx.MaxPaletteColors, 1),
        S.Slider("sensitivity", "升温灵敏度", "0.3", 0.05, 1.0, 0.05),
        S.Slider("coolRate", "冷却时长", "8.0", 0.5, 30.0, 0.5),
        S.Slider("holdTime", "保持时长", "1.0", 0.0, 10.0, 0.5),
        S.BgColor(),
    ];

    private readonly RgbColor[] _pal = new RgbColor[Fx.MaxPaletteColors];
    private int _palCount = 4;
    private RgbColor _bg = RgbColor.Transparent;
    private float[] _heat = [];
    private double[] _lastPress = [];
    private float _coolRate = 8.0f;
    private float _holdTime = 1.0f;
    private float _sensitivity = 0.3f;
    private double _now;

    public override string Id => EffectId;
    public override string Name => "热量";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.HeatPal);
        _bg = p.GetColor("bgColor");
        _coolRate = Math.Clamp(p.GetFloat("coolRate"), 0.5f, 30.0f);
        _holdTime = Math.Clamp(p.GetFloat("holdTime"), 0.0f, 10.0f);
        _sensitivity = Math.Clamp(p.GetFloat("sensitivity"), 0.05f, 1.0f);
    }

    public override void Attach(int ledCount)
    {
        if (ledCount <= 0) return;
        if (_heat.Length != ledCount)
        {
            _heat = new float[ledCount];
            _lastPress = new double[ledCount];
        }
    }

    public override void Trigger(int ledIndex, int zone, float x, float y, double time)
    {
        if ((uint)ledIndex >= (uint)_heat.Length) return;
        _heat[ledIndex] = MathF.Min(1f, _heat[ledIndex] + _sensitivity);
        _lastPress[ledIndex] = time;
    }

    public override void Reset()
    {
        Array.Clear(_heat);
        Array.Clear(_lastPress);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        _now = ctx.Time;
        int count = Math.Min(frame.Length, Math.Min(ctx.Leds.Length, _heat.Length));
        float coolStep = ctx.Dt > 0f ? ctx.Dt / _coolRate : 0f;

        for (int i = 0; i < count; i++)
        {
            float h = _heat[i];
            if (h <= 0.001f)
            {
                frame[i] = _bg;
                continue;
            }
            if (_now - _lastPress[i] >= _holdTime)
            {
                h = MathF.Max(0f, h - coolStep);
                _heat[i] = h;
            }
            if (h <= 0.001f)
            {
                frame[i] = _bg;
                continue;
            }
            var col = Fx.PaletteClamp(_pal, _palCount, h);
            frame[i] = Fx.Lit(_bg, col, h);
        }
    }
}
