namespace TopLapRgb.Core.Effects;

public sealed class SysTelemetryEffect : LightEffect
{
    public const string EffectId = "sys-telemetry";

    private static readonly string[] Styles = ["zones", "flash"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "zones"),
        S.Color("color", "低温色", "#3ba7ff"),
        S.Color("color2", "高温色", "#ff3b1f"),
        S.Color("highlight", "状态高亮色", "#ffd23f"),
        S.Slider("tempMin", "温度下限", "50", 40, 90, 1),
        S.Slider("tempMax", "温度上限", "85", 50, 100, 1),
        S.Slider("lowBattery", "低电量阈值", "20", 0, 50, 1),
        S.BgColor(),
    ];

    private int _style;
    private RgbColor _cool = RgbColor.FromHex("#3ba7ff");
    private RgbColor _hot = RgbColor.FromHex("#ff3b1f");
    private RgbColor _highlight = RgbColor.FromHex("#ffd23f");
    private RgbColor _bg = RgbColor.Transparent;
    private float _tempMin = 50f;
    private float _tempMax = 85f;
    private float _lowBattery = 20f;
    private int _lastMode = -1;
    private double _flashTime = double.NegativeInfinity;
    private int _capsIndex = -1;
    private int _escIndex = -1;
    private int[]? _tempKeys;
    private int _tempCount;

    public override string Id => EffectId;
    public override string Name => "系统状态";
    public override string MinCap => "4zone";
    public override bool RequiresTelemetry => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _cool = p.GetColor("color");
        _hot = p.GetColor("color2");
        _highlight = p.GetColor("highlight");
        _bg = p.GetColor("bgColor");
        _tempMin = p.GetFloat("tempMin");
        _tempMax = MathF.Max(_tempMin + 1f, p.GetFloat("tempMax"));
        _lowBattery = p.GetFloat("lowBattery");
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        _capsIndex = -1;
        _escIndex = -1;
        var bar = new List<(int Index, float X)>();
        for (int i = 0; i < leds.Length; i++)
        {
            var l = leds[i];
            if (l.Id == "Caps" || l.Id == "CapsLock") _capsIndex = i;
            if (l.Id == "Esc") _escIndex = i;
            if (l.Row == 0 && l.Zone == 1) bar.Add((i, l.X));
        }
        bar.Sort((a, b) => a.X.CompareTo(b.X));
        if (_tempKeys == null || _tempKeys.Length < bar.Count) _tempKeys = new int[bar.Count];
        for (int k = 0; k < bar.Count; k++) _tempKeys[k] = bar[k].Index;
        _tempCount = bar.Count;
    }

    private RgbColor PerfColor(PowerMode mode) => mode switch
    {
        PowerMode.Turbo => _hot,
        PowerMode.Performance => _highlight,
        PowerMode.Silent => _cool,
        _ => RgbColor.Lerp(_cool, _highlight, 0.35f),
    };

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var snap = ctx.Telemetry?.Current;
        if (snap == null)
        {
            frame.Fill(_bg);
            return;
        }
        var t = snap.Value;
        var leds = ctx.Leds;
        if (_style == 0)
        {
            for (int i = 0; i < leds.Length; i++) frame[i] = _bg;
            float tNorm = Math.Clamp((t.CpuTemperatureC - _tempMin) / (_tempMax - _tempMin), 0f, 1f);
            int litBar = _tempCount > 0 ? (int)MathF.Ceiling(_tempCount * tNorm) : 0;
            if (_tempKeys != null)
            {
                for (int r = 0; r < litBar; r++)
                {
                    int idx = _tempKeys[r];
                    float keyPos = _tempCount > 1 ? r / (float)(_tempCount - 1) : 0f;
                    frame[idx] = Fx.Compose(RgbColor.Lerp(_cool, _hot, keyPos), _bg);
                }
            }
            if (_capsIndex >= 0 && t.CapsLock) frame[_capsIndex] = Fx.Compose(_highlight, _bg);
            bool lowBat = t.PowerEnv == PowerEnv.DC && t.BatteryPercent <= _lowBattery;
            if (_escIndex >= 0 && lowBat)
            {
                float pulse = 0.25f + 0.75f * (0.5f + 0.5f * MathF.Sin((float)ctx.Time * 3.5f));
                frame[_escIndex] = Fx.Lit(_bg, _highlight, pulse);
            }
            return;
        }

        int mode = (int)t.PowerMode;
        if (_lastMode < 0)
        {
            _lastMode = mode;
            _flashTime = double.NegativeInfinity;
        }
        else if (mode != _lastMode)
        {
            _lastMode = mode;
            _flashTime = ctx.Time;
        }
        double age = ctx.Time - _flashTime;
        if (age >= 0 && age < 1.2)
        {
            float level = MathF.Exp(-(float)age * 4.5f);
            frame.Fill(Fx.Lit(_bg, PerfColor(t.PowerMode), level));
        }
        else
        {
            frame.Fill(_bg);
        }
    }
}
