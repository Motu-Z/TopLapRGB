namespace TopLapRgb.Core.Effects;

public sealed class ColorCycleEffect : LightEffect
{
    public const string EffectId = "color-cycle";

    private static readonly string[] Styles = ["sync", "linear", "radial", "expand"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "linear"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "sine"),
        S.Color("color", "基色", "#2f7bff"),
        S.Slider("saturation", "饱和度", "1", 0.1, 1, 0.05),
        S.Slider("brightness", "明度", "1", 0, 1, 0.05),
        S.Direction(v: S.When("style", "linear")),
        S.Slider("spread", "扩散范围", "0.35", 0, 1, 0.05, S.When("style", "linear", "radial", "expand")),
        S.Slider("cx", "中心 X", "0.5", 0, 1, 0.01, S.When("style", "radial", "expand")),
        S.Slider("cy", "中心 Y", "0.5", 0, 1, 0.01, S.When("style", "radial", "expand")),
        S.Bool("reverse", "反向", "false"),
        S.Bool("pulse", "亮度呼吸", "false"),
        S.Speed("速度", "0.35"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private float _baseHue;
    private float _saturation = 1f;
    private float _brightness = 1f;
    private float _dir;
    private float _spread = 0.35f;
    private float _cx = 0.5f;
    private float _cy = 0.5f;
    private bool _reverse;
    private bool _pulse;
    private float _speed = 0.35f;

    public override string Id => EffectId;
    public override string Name => "光谱循环";
    public override string MinCap => "4zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = (WaveformKind)p.GetEnum("waveform");
        _baseHue = Fx.HueOf(_c.C1);
        _saturation = p.GetFloat("saturation");
        _brightness = p.GetFloat("brightness");
        _dir = p.GetFloat("direction");
        _spread = p.GetFloat("spread");
        _cx = p.GetFloat("cx");
        _cy = p.GetFloat("cy");
        _reverse = p.GetBool("reverse");
        _pulse = p.GetBool("pulse");
        _speed = p.GetFloat("speed");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed) * (_reverse ? -1.0 : 1.0);
        float t = (float)(td - Math.Floor(td));
        float aspect = ctx.Aspect;
        var leds = ctx.Leds;
        for (int i = 0; i < leds.Length; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            float phase = _style switch
            {
                1 => t + Fx.AngleU(_dir, x, y) * (0.25f + _spread * 1.5f),
                2 => t + MathF.Sqrt((x - _cx) * (x - _cx) * aspect * aspect + (y - _cy) * (y - _cy)) * (0.6f + _spread * 2f),
                3 => t - MathF.Sqrt((x - _cx) * (x - _cx) * aspect * aspect + (y - _cy) * (y - _cy)) * (1.2f + _spread * 3f),
                _ => t,
            };
            // 色相连续绕行，波形只调制明暗：低谷显示可调底色。
            var col = RgbColor.FromHsv(_baseHue + phase, _saturation, _brightness);
            float level = _pulse ? Waveform.Eval(_waveform, phase) : 1f;
            frame[i] = Fx.Lit(_c, col, level);
        }
    }
}
