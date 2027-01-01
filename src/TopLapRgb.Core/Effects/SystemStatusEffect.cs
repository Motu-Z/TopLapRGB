namespace TopLapRgb.Core.Effects;

/// <summary>系统状态渲染器：单指标条与四行总览共用；只读信号总线，离线信号与未使用键位保持透明。</summary>
public sealed class SystemStatusEffect : LightEffect
{
    public const string EffectId = "system-status";
    public const string ModeBar = "bar";
    public const string ModeDashboard = "dashboard";
    public const string StyleProgress = "progress";
    public const string StyleSolid = "solid";
    public const string StyleBreath = "breath";
    public const string PositionDigits = "digits";
    public const string PositionTop = "top";
    public const string PositionHome = "home";
    public const string PositionBottom = "bottom";
    public const string PositionGroup = "group";

    private static readonly string[] Modes = [ModeBar, ModeDashboard];
    private static readonly string[] Positions = [PositionDigits, PositionTop, PositionHome, PositionBottom, PositionGroup];
    private static readonly string[] Styles = [StyleProgress, StyleSolid, StyleBreath];

    private static readonly string[] Digits = ["D1", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9", "D0"];
    private static readonly string[] TopRow = ["Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P"];
    private static readonly string[] HomeRow = ["A", "S", "D", "F", "G", "H", "J", "K", "L", "Semicolon"];
    private static readonly string[] BottomRow = ["Z", "X", "C", "V", "B", "N", "M", "Comma", "Period", "Slash"];

    private static ParamDef FreeText(string key, string label, string def, string group) =>
        new(key, label, ParamKind.Text, group, def);

    private static ParamDef Slider(string key, string label, string def, double min, double max, double step, string group) =>
        new(key, label, ParamKind.Slider, group, def, min, max, step);

    private static ParamDef Color(string key, string label, string def) =>
        new(key, label, ParamKind.Color, "色彩", def);

    private static ParamDef Bool(string key, string label, string def) =>
        new(key, label, ParamKind.Bool, "高级", def);

    private static readonly ParamDef[] Defs =
    [
        new("mode", "模式", ParamKind.Enum, "基础", ModeBar, Options: Modes),
        FreeText("metric", "指标", SystemRuleOptions.MetricBattery, "基础"),
        new("position", "显示位置", ParamKind.Enum, "基础", PositionDigits, Options: Positions),
        FreeText("group", "键组", "", "基础"),
        FreeText("row1", "第一行", SystemRuleOptions.MetricBattery, "基础"),
        FreeText("row2", "第二行", SystemRuleOptions.MetricCpu, "基础"),
        FreeText("row3", "第三行", SystemRuleOptions.MetricGpu, "基础"),
        FreeText("row4", "第四行", SystemRuleOptions.MetricMemory, "基础"),
        new("style", "样式", ParamKind.Enum, "样式", StyleProgress, Options: Styles),
        Color("colorNormal", "常规", "#2EE6A6"),
        Color("colorWarn", "警告", "#FFB020"),
        Color("colorCritical", "高危", "#FF4D4D"),
        Color("colorAc", "插电", "#7FDBFF"),
        Slider("min", "量程下限", "0", 0, 1000, 1, "高级"),
        Slider("max", "量程上限", "100", 0, 1000, 1, "高级"),
        Slider("warnAt", "警告阈值", "50", 0, 100, 1, "高级"),
        Slider("criticalAt", "高危阈值", "80", 0, 100, 1, "高级"),
        Bool("smooth", "末格平滑", "true"),
        Bool("reverse", "反向填充", "false"),
        Bool("chargeBreath", "充电末格呼吸", "true"),
        Slider("dim", "背景压暗", "0.15", 0, 1, 0.01, "高级"),
        Slider("fadeMs", "淡入淡出", "180", 0, 1000, 10, "高级"),
        Slider("pollMs", "采样间隔", "1000", 250, 5000, 50, "高级"),
    ];

    private static readonly RgbColor Green = RgbColor.FromHex("#2EE6A6");
    private static readonly RgbColor Amber = RgbColor.FromHex("#FFB020");
    private static readonly RgbColor Red = RgbColor.FromHex("#FF4D4D");
    private static readonly RgbColor Cyan = RgbColor.FromHex("#2FD6E8");
    private static readonly RgbColor Violet = RgbColor.FromHex("#7C6CFF");
    private static readonly RgbColor Mint = RgbColor.FromHex("#3DE28A");
    private static readonly RgbColor Ice = RgbColor.FromHex("#7FDBFF");

    private int _mode;
    private string _metric = SystemRuleOptions.MetricBattery;
    private string _position = PositionDigits;
    private string _positionGroup = "";
    private string[] _rows = [SystemRuleOptions.MetricBattery, SystemRuleOptions.MetricCpu, SystemRuleOptions.MetricGpu, SystemRuleOptions.MetricMemory];
    private int _style;
    private int _min;
    private int _max = 100;
    private int _warnAt = 50;
    private int _criticalAt = 80;
    private bool _smooth = true;
    private bool _reverse;
    private bool _chargeBreath = true;
    private RgbColor _normal = Green;
    private RgbColor _warn = Amber;
    private RgbColor _critical = Red;
    private RgbColor _ac = Ice;
    private KeyGroupSet? _keyGroups;
    private bool _animating = true;

    public override string Id => EffectId;
    public override string Name => "系统状态";
    public override string MinCap => "perkey";
    public override bool RequiresSignals => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    /// <summary>从持久化参数解析出该效果引用的指标 id（避免采样未使用的指标）。</summary>
    public static IReadOnlyList<string> ReferencedMetrics(IReadOnlyDictionary<string, string>? parameters)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        string mode = ParseMode(parameters != null && parameters.TryGetValue("mode", out string? m) ? m : null);
        if (mode == ModeDashboard)
        {
            foreach (string key in new[] { "row1", "row2", "row3", "row4" })
            {
                // 键缺失按旧默认采样，显式空串才是「留空」。
                string id = NormalizeMetricId(parameters != null && parameters.TryGetValue(key, out string? v) ? v : DefaultRow(key));
                if (id.Length > 0) result.Add(id);
            }
        }
        else
        {
            string id = NormalizeMetricId(parameters != null && parameters.TryGetValue("metric", out string? v) ? v : null);
            if (id.Length > 0) result.Add(id);
        }
        return result.ToArray();
    }

    public static int PollMsOf(IReadOnlyDictionary<string, string>? parameters)
    {
        if (parameters != null && parameters.TryGetValue("pollMs", out string? raw)
            && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
            && double.IsFinite(v))
            return Math.Clamp((int)Math.Round(v), 250, 5000);
        return 1000;
    }

    public static int FadeMsOf(IReadOnlyDictionary<string, string>? parameters)
    {
        if (parameters != null && parameters.TryGetValue("fadeMs", out string? raw)
            && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
            && double.IsFinite(v))
            return Math.Clamp((int)Math.Round(v), 0, 1000);
        return 180;
    }

    public static double DimOf(IReadOnlyDictionary<string, string>? parameters)
    {
        if (parameters != null && parameters.TryGetValue("dim", out string? raw)
            && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
            && double.IsFinite(v))
            return Math.Clamp(v, 0.0, 1.0);
        return SystemRuleOptions.DefaultDim;
    }

    public static string NormalizeMetricId(string? value)
    {
        string v = (value ?? "").Trim();
        if (v.Length == 0) return "";
        string mapped = SystemRuleOptions.NormalizeMetric(v);
        return mapped == SystemRuleOptions.DefaultMetric && !SignalNamespaces.IsValidId(v)
            && !string.Equals(v, "battery", StringComparison.OrdinalIgnoreCase) ? "" : mapped;
    }

    private static string ParseMode(string? value)
    {
        string v = (value ?? "").Trim();
        if (v is ModeDashboard or "metric-dashboard") return ModeDashboard;
        if (v is ModeBar or "metric-bar") return ModeBar;
        return ModeBar;
    }

    private static string DefaultRow(string key) => key switch
    {
        "row2" => SystemRuleOptions.MetricCpu,
        "row3" => SystemRuleOptions.MetricGpu,
        "row4" => SystemRuleOptions.MetricMemory,
        _ => SystemRuleOptions.MetricBattery,
    };

    private static string RowMetric(ParamReader p, string key) =>
        p.TryGetString(key, out string? v)
            ? NormalizeMetricId(v)
            : NormalizeMetricId(p.GetDefault(key));

    public override void Configure(ParamReader p)
    {
        _mode = ParseMode(p.GetString("mode")) == ModeDashboard ? 1 : 0;
        _metric = NormalizeMetricId(p.GetString("metric"));
        if (_metric.Length == 0) _metric = SystemRuleOptions.MetricBattery;
        string pos = p.GetString("position");
        _position = Array.IndexOf(Positions, pos) >= 0 ? pos : PositionDigits;
        _positionGroup = p.GetString("group").Trim();
        // 键缺失按旧默认显示；显式空串才是「留空」。
        _rows =
        [
            RowMetric(p, "row1"),
            RowMetric(p, "row2"),
            RowMetric(p, "row3"),
            RowMetric(p, "row4"),
        ];
        string style = p.GetString("style");
        _style = Array.IndexOf(Styles, style) >= 0 ? Array.IndexOf(Styles, style) : 0;
        _min = (int)Math.Round(p.GetFloat("min"));
        _max = (int)Math.Round(p.GetFloat("max"));
        _warnAt = (int)Math.Round(p.GetFloat("warnAt"));
        _criticalAt = (int)Math.Round(p.GetFloat("criticalAt"));
        _smooth = p.GetBool("smooth");
        _reverse = p.GetBool("reverse");
        _chargeBreath = p.GetBool("chargeBreath");
        _normal = p.GetColor("colorNormal");
        _warn = p.GetColor("colorWarn");
        _critical = p.GetColor("colorCritical");
        _ac = p.GetColor("colorAc");
    }

    public override void AttachKeyGroups(KeyGroupSet? groups) => _keyGroups = groups;

    public override bool NeedsContinuousFrameUpdate(IAudioSpectrumSource? audio, IScreenSampleSource? screen) => _animating;

    private enum MetricKind
    {
        Generic,
        Battery,
        Cpu,
        Gpu,
        Memory,
    }

    private readonly record struct RowStyle(RgbColor Color, bool EndBreath, bool EndBlink);

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        frame.Clear();
        var reader = ctx.Signals;
        if (reader == null)
        {
            _animating = false;
            return;
        }
        bool animate = false;
        double t = ctx.Time;
        if (_mode == 0)
        {
            MetricSample? sample = reader.Current(_metric);
            if (sample.HasValue)
            {
                int[] cells = ResolveRowCells(_position, _positionGroup, ctx.Leds);
                RenderCells(frame, cells, sample.Value, KindOf(_metric, sample.Value), t, ref animate);
            }
        }
        else
        {
            for (int i = 0; i < 4; i++)
            {
                string id = _rows[i];
                if (id.Length == 0) continue;
                MetricSample? sample = reader.Current(id);
                if (!sample.HasValue) continue;
                int[] cells = ResolveBuiltInRow(i, ctx.Leds);
                RenderCells(frame, cells, sample.Value, KindOf(id, sample.Value), t, ref animate);
            }
        }
        _animating = animate;
    }

    private static MetricKind KindOf(string metricId, MetricSample sample)
    {
        if (sample.State is "ac" or "charging") return MetricKind.Battery;
        if (string.Equals(metricId, SystemRuleOptions.MetricBattery, StringComparison.Ordinal)) return MetricKind.Battery;
        if (string.Equals(metricId, SystemRuleOptions.MetricCpu, StringComparison.Ordinal)) return MetricKind.Cpu;
        if (string.Equals(metricId, SystemRuleOptions.MetricGpu, StringComparison.Ordinal)) return MetricKind.Gpu;
        if (string.Equals(metricId, SystemRuleOptions.MetricMemory, StringComparison.Ordinal)) return MetricKind.Memory;
        return MetricKind.Generic;
    }

    private int[] ResolveBuiltInRow(int row, ReadOnlySpan<LedPoint> leds) => row switch
    {
        0 => ResolveIds(Digits, leds),
        1 => ResolveIds(TopRow, leds),
        2 => ResolveIds(HomeRow, leds),
        _ => ResolveIds(BottomRow, leds),
    };

    private int[] ResolveRowCells(string position, string groupId, ReadOnlySpan<LedPoint> leds) => position switch
    {
        PositionTop => ResolveBuiltInRow(1, leds),
        PositionHome => ResolveBuiltInRow(2, leds),
        PositionBottom => ResolveBuiltInRow(3, leds),
        PositionGroup when groupId.Length > 0 && _keyGroups?.Find(groupId) is { } g => g.Indices,
        _ => ResolveBuiltInRow(0, leds),
    };

    private static int[] ResolveIds(string[] ids, ReadOnlySpan<LedPoint> leds)
    {
        var result = new List<int>(ids.Length);
        foreach (string id in ids)
        {
            for (int i = 0; i < leds.Length; i++)
            {
                if (!string.Equals(leds[i].Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(i);
                break;
            }
        }
        return result.ToArray();
    }

    private RowStyle StyleFor(MetricSample sample, MetricKind kind)
    {
        double value = sample.Value;
        bool plugged = sample.State is "ac" or "charging";
        if (plugged)
            return value >= 95 ? new RowStyle(_normal, false, false) : new RowStyle(_ac, _chargeBreath, false);
        if (kind == MetricKind.Battery)
        {
            if (value > 50) return new RowStyle(_normal, false, false);
            if (value >= 20) return new RowStyle(_warn, false, false);
            return new RowStyle(_critical, false, value < 10);
        }
        if (value > _criticalAt) return new RowStyle(_critical, false, false);
        if (value >= _warnAt) return new RowStyle(_warn, false, false);
        return new RowStyle(kind switch
        {
            MetricKind.Cpu => Cyan,
            MetricKind.Gpu => Violet,
            MetricKind.Memory => Mint,
            _ => _normal,
        }, false, false);
    }

    private void RenderCells(Span<RgbColor> frame, int[] cells, MetricSample sample, MetricKind kind, double t, ref bool animate)
    {
        int n = cells.Length;
        if (n == 0) return;
        RowStyle style = StyleFor(sample, kind);
        float wave = 1f;
        if (_style == 2)
        {
            wave = 0.55f + 0.45f * (0.5f + 0.5f * MathF.Sin((float)(t * Math.PI * 2.0 / 2.4)));
            animate = true;
        }
        float mapped;
        if (_max > _min)
            mapped = (float)Math.Clamp((sample.Value - _min) / (double)(_max - _min) * 100.0, 0.0, 100.0);
        else
            mapped = (float)Math.Clamp(sample.Value, 0.0, 100.0);
        float filled = mapped / 100f * n;

        if (_style == 1)
        {
            for (int rank = 0; rank < n; rank++) Lit(frame, cells, rank, style.Color, 1f, _reverse);
            return;
        }
        for (int rank = 0; rank < n; rank++)
        {
            float intensity;
            if (_style == 2)
            {
                intensity = wave;
            }
            else
            {
                float level = filled - rank;
                intensity = _smooth ? Math.Clamp(level, 0f, 1f) : level > 0f ? 1f : 0f;
            }
            bool isEndCell = rank == (int)MathF.Ceiling(filled) - 1;
            if (isEndCell && intensity > 0f)
            {
                if (style.EndBreath)
                {
                    float breath = 0.55f + 0.45f * (0.5f + 0.5f * MathF.Sin((float)(t * Math.PI * 2.0 / 2.6)));
                    intensity *= breath;
                    animate = true;
                }
                else if (style.EndBlink)
                {
                    float blink = 0.5f + 0.5f * MathF.Sin((float)(t * Math.PI * 2.0 / 1.0));
                    if (blink <= 0.35f) intensity *= 0.12f;
                    animate = true;
                }
            }
            if (intensity <= 0.001f) continue;
            Lit(frame, cells, rank, style.Color, Math.Clamp(intensity, 0f, 1f), _reverse);
        }
    }

    private static void Lit(Span<RgbColor> frame, int[] cells, int rank, RgbColor color, float intensity, bool reverse)
    {
        int order = reverse ? cells.Length - 1 - rank : rank;
        if (order < 0 || order >= cells.Length) return;
        int led = cells[order];
        if ((uint)led >= (uint)frame.Length) return;
        frame[led] = new RgbColor(
            RgbColor.ToByte(color.R * intensity),
            RgbColor.ToByte(color.G * intensity),
            RgbColor.ToByte(color.B * intensity),
            255);
    }
}
