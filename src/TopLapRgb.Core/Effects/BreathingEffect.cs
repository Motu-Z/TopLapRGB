namespace TopLapRgb.Core.Effects;

public sealed class BreathingEffect : LightEffect
{
    public const string EffectId = "breathing";

    private static readonly string[] Styles = ["sync", "stagger", "pulse"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "sync"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#ff6a1a", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#1e6bff", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Speed("速率", "1.0"),
        S.Slider("minBright", "谷底亮度", "0", 0, 1, 0.01),
        S.Slider("duty", "占空比", "0.5", 0.05, 0.95, 0.05, S.When("style", "pulse")),
        S.Loop(),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _minBright;
    private float _duty = 0.5f;
    private float _speed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "呼吸";
    public override string MinCap => "1zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 1f);
        _duty = Math.Clamp(p.GetFloat("duty"), 0.05f, 0.95f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        double td = ctx.Time * Fx.Rate(_speed, 0.35f);
        int cycle = (int)Math.Floor(td);
        float t = (float)(td - cycle);
        float evenWave = 0.5f - 0.5f * MathF.Cos(t * MathF.Tau);
        float oddWave = 0.5f - 0.5f * MathF.Cos((t + 0.5f) * MathF.Tau);
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);

        for (int i = 0; i < count; i++)
        {
            float wave;
            int localCycle = cycle;
            if (_style == 0)
            {
                wave = evenWave;
            }
            else if (_style == 1)
            {
                bool odd = (leds[i].Row & 1) != 0;
                wave = odd ? oddWave : evenWave;
                if (odd) localCycle = (int)Math.Floor(td + 0.5);
            }
            else
            {
                float h = Fx.Hash(leds[i].Index * 131 + 17);
                float ph = Fx.Frac(t + h);
                float pulseVal = ph < _duty ? MathF.Sin(ph / _duty * MathF.PI) : 0f;
                wave = pulseVal * pulseVal;
                localCycle = (int)Math.Floor(td + h);
            }

            // dual 模式随呼吸周期在双色间交替（禁止左右静态渐变）。
            RgbColor col = _c.Mode switch
            {
                0 => _c.C1,
                1 => (localCycle & 1) == 0 ? _c.C1 : _c.C2,
                _ => Fx.PaletteAt(_c.Pal, _c.PalCount, localCycle * 0.25f + (_style == 2 ? Fx.Hash(leds[i].Index * 31) : 0f), _c.Bounce),
            };

            float level = _minBright + (1f - _minBright) * wave;
            frame[i] = Fx.Lit(_c, col, level);
        }
    }
}
