namespace TopLapRgb.Core.Effects;

public sealed class ColorCycleEffect : LightEffect
{
    public const string EffectId = "color-cycle";

    private static readonly string[] Styles = ["全盘同步", "线性流动", "中心辐射", "定点扩散"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "全盘同步"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "锯齿波"),
        S.Slider("saturation", "饱和度", "1", 0.1, 1, 0.05),
        S.Slider("brightness", "明度", "1", 0, 1, 0.05),
        S.Direction(v: S.When("style", "线性流动")),
        S.Slider("spread", "扩散范围", "0.35", 0, 1, 0.05, S.When("style", "线性流动", "中心辐射", "定点扩散", "linear", "radial", "expand")),
        S.Slider("cx", "中心 X", "0.5", 0, 1, 0.01, S.When("style", "中心辐射", "定点扩散")),
        S.Slider("cy", "中心 Y", "0.5", 0, 1, 0.01, S.When("style", "中心辐射", "定点扩散")),
        S.Bool("reverse", "反向", "false"),
        S.Slider("speed", "速度", "4", 1, 10, 1),
    ];

    private int _style;
    private WaveformKind _waveform;
    private float _saturation = 1f;
    private float _brightness = 1f;
    private float _dir;
    private float _spread = 0.35f;
    private float _cx = 0.5f;
    private float _cy = 0.5f;
    private bool _reverse;
    private float _speed = 4;

    public override string Id => EffectId;
    public override string Name => "光谱循环";
    public override string MinCap => "4zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _waveform = Waveform.Parse(p.GetString("waveform"));
        _saturation = p.GetFloat("saturation");
        _brightness = p.GetFloat("brightness");
        _dir = p.GetFloat("direction");
        _spread = p.GetFloat("spread");
        _cx = p.GetFloat("cx");
        _cy = p.GetFloat("cy");
        _reverse = p.GetBool("reverse");
        _speed = p.GetFloat("speed");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed)) * (_reverse ? -1f : 1f);
        var leds = ctx.Leds;
        for (int i = 0; i < leds.Length; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            float phase = _style switch
            {
                1 => t + Fx.AngleU(_dir, x, y) * (0.25f + _spread * 1.5f),
                2 => t + MathF.Sqrt((x - _cx) * (x - _cx) + (y - _cy) * (y - _cy)) * (0.6f + _spread * 2f),
                3 => t - MathF.Sqrt((x - _cx) * (x - _cx) + (y - _cy) * (y - _cy)) * (1.2f + _spread * 3f),
                _ => t,
            };
            float h = Waveform.Eval(_waveform, phase);
            frame[i] = RgbColor.FromHsv(h, _saturation, _brightness);
        }
    }
}
