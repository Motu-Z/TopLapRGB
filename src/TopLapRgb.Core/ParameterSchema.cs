using System.Globalization;
using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

public enum ParamKind
{
    Color,
    Slider,
    Enum,
    Bool,
    Palette,
}

public sealed record ParamVisibleWhen(string Key, string[] Values);

public sealed record ParamDef(
    string Key,
    string Label,
    ParamKind Kind,
    string Group,
    string Default,
    double Min = 0,
    double Max = 1,
    double Step = 0.01,
    string[]? Options = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ParamVisibleWhen? VisibleWhen = null);

public sealed class ParamReader
{
    private readonly IReadOnlyDictionary<string, string>? _values;
    private readonly Dictionary<string, ParamDef> _defs;

    public ParamReader(IReadOnlyList<ParamDef> schema, IReadOnlyDictionary<string, string>? values)
    {
        _values = values;
        _defs = new Dictionary<string, ParamDef>(schema.Count);
        foreach (var d in schema) _defs[d.Key] = d;
    }

    public bool Has(string key) => _defs.ContainsKey(key);


    public string GetString(string key)
    {
        if (_values != null && _values.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v)) return v;
        return _defs.TryGetValue(key, out var d) ? d.Default : "";
    }

    public float GetFloat(string key) =>
        float.TryParse(GetString(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0f;

    public bool GetBool(string key) => GetString(key) is "true" or "True" or "1";

    public string GetDefault(string key) => _defs.TryGetValue(key, out var d) ? d.Default : "";

    public RgbColor GetColor(string key) => RgbColor.FromHex(GetString(key));

    public int GetEnum(string key)
    {
        string s = GetString(key);
        if (_defs.TryGetValue(key, out var d) && d.Options != null)
        {
            for (int i = 0; i < d.Options.Length; i++)
                if (d.Options[i] == s)
                    return i;
        }
        return 0;
    }
}

internal static class Opts
{
    public static readonly string[] Color3 = ["single", "dual", "multi"];
    public static readonly string[] Color2 = ["dual", "multi"];
    public static readonly string[] ColorSingleMulti = ["single", "multi"];
    public static readonly string[] ColorSingleDual = ["single", "dual"];
    public static readonly string[] Loop = ["首尾循环", "折返平滑"];
    public static readonly string[] Retrigger = ["叠加", "重置"];
}

internal static class S
{
    public const string Rainbow = "#ff3b30,#ffcc00,#34c759,#00b7ff,#5856d6,#ff2d92";

    public static ParamDef Color(string key, string label, string def) => new(key, label, ParamKind.Color, Fx.GroupColor, def);

    public static ParamDef Mode(string[] opts, string def) => new("colorMode", "色彩模式", ParamKind.Enum, Fx.GroupColor, def, Options: opts);

    public static ParamDef Palette(string def, string[]? visibleColorModes = null) =>
        new("palette", "调色盘", ParamKind.Palette, Fx.GroupColor, def, 1, 6, 1,
            VisibleWhen: visibleColorModes == null ? null : new ParamVisibleWhen("colorMode", visibleColorModes));

    public static ParamDef Loop() => new("paletteLoop", "调色盘循环", ParamKind.Enum, Fx.GroupColor, "折返平滑", Options: Opts.Loop);

    public static ParamDef Bg(bool on = false, ParamVisibleWhen? v = null) => new("bgEnabled", "启用底色", ParamKind.Bool, Fx.GroupColor, on ? "true" : "false", VisibleWhen: v);

    public static ParamDef BgColor(string def = "#000000", ParamVisibleWhen? v = null) =>
        new("bgColor", "底色", ParamKind.Color, Fx.GroupColor, def, VisibleWhen: v ?? new ParamVisibleWhen("bgEnabled", ["true"]));

    public static ParamDef Enum(string key, string label, string[] opts, string def, string group = Fx.GroupMotion, ParamVisibleWhen? v = null) =>
        new(key, label, ParamKind.Enum, group, def, Options: opts, VisibleWhen: v);

    public static ParamDef Slider(string key, string label, string def, double min, double max, double step, ParamVisibleWhen? v = null) =>
        new(key, label, ParamKind.Slider, Fx.GroupMotion, def, min, max, step, VisibleWhen: v);

    public static ParamDef Bool(string key, string label, string def, ParamVisibleWhen? v = null) =>
        new(key, label, ParamKind.Bool, Fx.GroupMotion, def, VisibleWhen: v);

    public static ParamDef Speed(string label = "速度", string def = "0.45", ParamVisibleWhen? v = null) =>
        new("speed", label, ParamKind.Slider, Fx.GroupMotion, def, 0, 1, 0.05, VisibleWhen: v);

    public static ParamDef Direction(string def = "0", ParamVisibleWhen? v = null) =>
        new("direction", "方向", ParamKind.Slider, Fx.GroupMotion, def, 0, 360, 1, VisibleWhen: v);

    public static ParamVisibleWhen When(string key, params string[] values) => new(key, values);
}
