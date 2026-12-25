namespace TopLapRgb.Core.Effects;

/// <summary>彩虹（原 ColorCycleEffect）：满亮色相主导（sync / linear / rotate / expand）。</summary>
public sealed class RainbowEffect : LightEffect
{
    public const string EffectId = "rainbow";

    private static readonly string[] Styles = ["sync", "linear", "rotate", "expand"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "linear"),
        S.ColorSource("hsv"),
        new("palette", "调色盘", ParamKind.Palette, Fx.GroupColor, S.Rainbow, 2, Fx.MaxPaletteColors, 1,
            VisibleWhen: S.When("colorSource", "palette")),
        S.Speed("速度", "1.0"),
        S.Direction("0", S.When("style", "linear")),
        S.Bool("reverse", "反向", "false", S.When("style", "sync", "rotate", "expand")),
        S.Slider("spread", "扩散范围", "0.35", 0, 1, 0.05, S.When("style", "linear", "rotate", "expand")),
        S.Slider("saturation", "饱和度", "1", 0.1, 1, 0.05, S.When("colorSource", "hsv")),
        S.Slider("brightness", "亮度", "1", 0, 1, 0.05),
        S.Loop("bounce", S.When("colorSource", "palette")),
    ];

    private readonly RgbColor[] _pal = new RgbColor[Fx.MaxPaletteColors];
    private int _palCount = 7;
    private int _style = 1;
    private bool _usePalette;
    private bool _bounce = true;
    private float _saturation = 1f;
    private float _brightness = 1f;
    private float _dir;
    private float _spread = 0.35f;
    private bool _reverse;
    private float _speed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "彩虹";
    public override string MinCap => "1zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _usePalette = p.GetEnum("colorSource") == 1;
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.Rainbow);
        _bounce = p.GetEnum("paletteLoop") == 1;
        _saturation = Math.Clamp(p.GetFloat("saturation"), 0.1f, 1f);
        _brightness = Math.Clamp(p.GetFloat("brightness"), 0f, 1f);
        _dir = p.GetFloat("direction");
        _spread = Math.Clamp(p.GetFloat("spread"), 0f, 1f);
        _reverse = p.GetBool("reverse");
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        bool rev = _style != 1 && _reverse;
        double td = ctx.Time * Fx.Rate(_speed, 0.35f) * (rev ? -1.0 : 1.0);
        float t = (float)(td - Math.Floor(td));
        float aspect = ctx.Aspect;
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        float span = 0.25f + _spread * 1.5f;
        // rotate 连续角跨度（0.2~2.0 圈），不取整避免 spread 前段死区；hsv/循环色盘按 1 周期闭合无接缝。
        float rotateTurns = 0.2f + _spread * 1.8f;
        bool rotPaletteWrap = _style == 2 && _usePalette;

        for (int i = 0; i < count; i++)
        {
            float x = leds[i].X, y = leds[i].Y;
            float phase = _style switch
            {
                0 => t,
                1 => t + Fx.AngleU(_dir, x, y) * span,
                2 => t + Fx.Frac(MathF.Atan2(y - 0.5f, (x - 0.5f) * aspect) / MathF.Tau) * rotateTurns,
                _ => t + MathF.Sqrt((x - 0.5f) * (x - 0.5f) * aspect * aspect + (y - 0.5f) * (y - 0.5f)) * span,
            };

            RgbColor c = _usePalette
                ? RgbColor.Scale(Fx.PaletteAt(_pal, _palCount, phase, _bounce && !rotPaletteWrap), _brightness)
                : RgbColor.FromHsv(phase, _saturation, _brightness);
            frame[i] = c;
        }
    }
}
