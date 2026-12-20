namespace TopLapRgb.Core.Effects;

public sealed class StrobeEffect : LightEffect
{
    public const string EffectId = "strobe";

    private static readonly string[] Styles = ["sync", "alternate", "random"];

    private static readonly ParamDef[] Defs =
    [
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#ffffff"),
        S.Color("color2", "次色", "#ff3b30"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Enum("style", "样式", Styles, "sync"),
        S.Enum("waveform", "波形曲线", Waveform.Options, "square"),
        S.Slider("dutyCycle", "占空比", "0.5", 0.05, 0.95, 0.05),
        S.Speed("速度", "0.45"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private WaveformKind _waveform;
    private float _duty = 0.5f;
    private float _speed = 0.45f;

    public override string Id => EffectId;
    public override string Name => "闪烁";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _waveform = (WaveformKind)p.GetEnum("waveform");
        _duty = Math.Clamp(p.GetFloat("dutyCycle"), 0.02f, 0.98f);
        _speed = p.GetFloat("speed");
    }

    // 方波保持硬开关；连续波形按占空比截取脉冲窗口并保留亮度渐变。
    private float LevelAt(float phase)
    {
        if (_waveform == WaveformKind.Square) return Fx.Frac(phase) < _duty ? 1f : 0f;
        float v = Waveform.Eval(_waveform, phase);
        return Math.Clamp((v - (1f - _duty)) / _duty, 0f, 1f);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        int cycle = (int)MathF.Floor(t);
        float phase = t - cycle;
        var leds = ctx.Leds;
        float evenLevel = _style != 2 ? LevelAt(phase) : 0f;
        float oddLevel = _style == 1 ? LevelAt(phase + 0.5f) : 0f;
        var bg = _c.Bg;
        for (int i = 0; i < leds.Length; i++)
        {
            float level;
            if (_style == 0)
            {
                level = evenLevel;
            }
            else if (_style == 1)
            {
                level = (leds[i].Row & 1) != 0 ? oddLevel : evenLevel;
            }
            else
            {
                int cell = (int)(leds[i].X * 14f);
                if (Fx.Hash(cell * 131 + leds[i].Row * 17 + cycle * 7919) >= _duty)
                {
                    frame[i] = bg;
                    continue;
                }
                level = _waveform == WaveformKind.Square ? 1f : LevelAt(phase);
            }
            if (level <= 0f)
            {
                frame[i] = bg;
                continue;
            }
            var col = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, leds[i].Row & 1)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, leds[i].X + cycle * 0.13f, _c.Bounce);
            frame[i] = Fx.Lit(_c, col, level);
        }
    }
}
