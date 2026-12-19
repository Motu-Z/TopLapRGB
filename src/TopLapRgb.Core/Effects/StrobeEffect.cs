namespace TopLapRgb.Core.Effects;

public sealed class StrobeEffect : LightEffect
{
    public const string EffectId = "strobe";

    private static readonly string[] Styles = ["同步频闪", "交替闪烁", "随机脉冲"];

    private static readonly ParamDef[] Defs =
    [
        S.Mode(Opts.Color3, "单色"),
        S.Color("color", "主色", "#ffffff"),
        S.Color("color2", "次色", "#ff3b30"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Enum("style", "样式", Styles, "同步频闪"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "方波"),
        S.Slider("dutyCycle", "占空比", "0.5", 0.05, 0.95, 0.05),
        S.Slider("speed", "速度", "5", 1, 10, 1),
        S.Bg(),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private float _duty = 0.5f;
    private float _speed = 5;

    public override string Id => EffectId;
    public override string Name => "闪烁";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = Waveform.Parse(p.GetString("waveform"));
        _duty = Math.Clamp(p.GetFloat("dutyCycle"), 0.02f, 0.98f);
        _speed = p.GetFloat("speed");
    }

    private bool OnAt(float phase)
    {
        if (_waveform == WaveformKind.Square) return Fx.Frac(phase) < _duty;
        return Waveform.Eval(_waveform, phase) >= 1f - _duty;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        int cycle = (int)MathF.Floor(t);
        float phase = t - cycle;
        var leds = ctx.Leds;
        bool evenOn = _style != 2 && OnAt(phase);
        bool oddOn = _style == 1 && OnAt(phase + 0.5f);
        for (int i = 0; i < leds.Length; i++)
        {
            bool on;
            if (_style == 0)
            {
                on = evenOn;
            }
            else if (_style == 1)
            {
                on = (leds[i].Row & 1) != 0 ? oddOn : evenOn;
            }
            else
            {
                int cell = (int)(leds[i].X * 14f);
                on = Fx.Hash(cell * 131 + leds[i].Row * 17 + cycle * 7919) < _duty;
            }
            if (!on)
            {
                frame[i] = _c.BgOrTransparent();
                continue;
            }
            frame[i] = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, leds[i].Row & 1)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, leds[i].X + cycle * 0.13f, _c.Bounce);
        }
    }
}
