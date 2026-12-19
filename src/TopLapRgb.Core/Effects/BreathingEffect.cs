namespace TopLapRgb.Core.Effects;

public sealed class BreathingEffect : LightEffect
{
    public const string EffectId = "breathing";

    private static readonly string[] Styles = ["同步", "奇偶交替"];

    private static readonly ParamDef[] Defs =
    [
        S.Mode(Opts.Color3, "单色"),
        S.Color("color", "主色", "#ff6a1a"),
        S.Color("color2", "次色", "#1e6bff"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Enum("style", "样式", Styles, "同步"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "正弦"),
        S.Slider("minBrightness", "谷底亮度", "0.1", 0, 0.5, 0.01),
        S.Slider("speed", "速度", "5", 1, 10, 1),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private float _min = 0.1f;
    private float _speed = 5;

    public override string Id => EffectId;
    public override string Name => "呼吸";
    public override string MinCap => "4zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = Waveform.Parse(p.GetString("waveform"));
        _min = Math.Clamp(p.GetFloat("minBrightness"), 0f, 0.5f);
        _speed = p.GetFloat("speed");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        var leds = ctx.Leds;
        float evenWave = Waveform.Eval(_waveform, t);
        float oddWave = Waveform.Eval(_waveform, t + 0.5f);
        for (int i = 0; i < leds.Length; i++)
        {
            float x = leds[i].X;
            float wave = _style == 0 ? evenWave : ((leds[i].Row & 1) != 0 ? oddWave : evenWave);
            float level = _min + (1f - _min) * wave;
            var color = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, x)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, x * 0.8f + t * 0.25f, _c.Bounce);
            frame[i] = RgbColor.Scale(color, level);
        }
    }
}
