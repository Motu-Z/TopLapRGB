namespace TopLapRgb.Core.Effects;

public sealed class BreathingEffect : LightEffect
{
    public const string EffectId = "breathing";

    private static readonly string[] Styles = ["sync", "alternate", "heartbeat", "drift"];

    private static readonly ParamDef[] Defs =
    [
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#ff6a1a"),
        S.Color("color2", "次色", "#1e6bff"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Enum("style", "样式", Styles, "sync"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "sine"),
        S.Slider("minBrightness", "谷底亮度", "0.1", 0, 0.5, 0.01),
        S.Speed("速度", "0.45"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private float _min = 0.1f;
    private float _speed = 0.45f;

    public override string Id => EffectId;
    public override string Name => "呼吸";
    public override string MinCap => "4zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = (WaveformKind)p.GetEnum("waveform");
        _min = Math.Clamp(p.GetFloat("minBrightness"), 0f, 0.5f);
        _speed = p.GetFloat("speed");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed);
        float t = (float)(td - Math.Floor(td));
        float palShift = (float)(td * 0.25 - Math.Floor(td * 0.25));
        float driftShift = (float)(td * 0.08 - Math.Floor(td * 0.08));
        var leds = ctx.Leds;
        float evenWave = Waveform.Eval(_waveform, t);
        float oddWave = Waveform.Eval(_waveform, t + 0.5f);
        float p = t;
        float beat = p < 0.18f ? MathF.Sin(p / 0.18f * MathF.PI)
            : (p >= 0.24f && p < 0.42f ? 0.7f * MathF.Sin((p - 0.24f) / 0.18f * MathF.PI) : 0f);
        int count = Math.Min(frame.Length, leds.Length);
        for (int i = 0; i < count; i++)
        {
            float x = leds[i].X;
            float wave;
            RgbColor color;
            if (_style == 2)
            {
                wave = beat;
                color = _c.Mode == 0 ? _c.C1
                    : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, x)
                    : Fx.PaletteAt(_c.Pal, _c.PalCount, x * 0.8f + palShift, _c.Bounce);
            }
            else if (_style == 3)
            {
                wave = evenWave;
                color = Fx.PaletteAt(_c.Pal, _c.PalCount, x * 0.35f + driftShift, true);
            }
            else
            {
                wave = _style == 0 ? evenWave : ((leds[i].Row & 1) != 0 ? oddWave : evenWave);
                color = _c.Mode == 0 ? _c.C1
                    : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, x)
                    : Fx.PaletteAt(_c.Pal, _c.PalCount, x * 0.8f + palShift, _c.Bounce);
            }
            float level = _min + (1f - _min) * wave;
            frame[i] = Fx.Lit(_c, color, level);
        }
    }
}
