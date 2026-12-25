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

    public float GetFloat(string key)
    {
        if (TryParseFloat(GetString(key), out var f)) return f;
        if (_defs.TryGetValue(key, out var d) && TryParseFloat(d.Default, out var def)) return def;
        return 0f;
    }

    public bool GetBool(string key) => GetString(key) is "true" or "True" or "1";

    public string GetDefault(string key) => _defs.TryGetValue(key, out var d) ? d.Default : "";

    public RgbColor GetColor(string key)
    {
        if (RgbColor.TryFromHex(GetString(key), out var c)) return c;
        if (_defs.TryGetValue(key, out var d) && RgbColor.TryFromHex(d.Default, out var def)) return def;
        return RgbColor.Transparent;
    }

    public int GetEnum(string key)
    {
        if (!_defs.TryGetValue(key, out var d) || d.Options == null || d.Options.Length == 0) return 0;

        string s = GetString(key);
        int idx = Array.IndexOf(d.Options, s);
        if (idx >= 0) return idx;

        int defIdx = Array.IndexOf(d.Options, d.Default);
        return defIdx >= 0 ? defIdx : 0;
    }

    private static bool TryParseFloat(string? raw, out float value)
    {
        if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value))
            return true;
        value = 0f;
        return false;
    }
}

internal static class Opts
{
    public static readonly string[] Color3 = ["single", "dual", "multi"];
    public static readonly string[] Color2 = ["dual", "multi"];
    public static readonly string[] ColorSingleMulti = ["single", "multi"];
    public static readonly string[] ColorSingleDual = ["single", "dual"];
    public static readonly string[] ColorSource = ["hsv", "palette"];
    public static readonly string[] Loop = ["loop", "bounce"];
    public static readonly string[] Retrigger = ["stack", "reset"];
}

internal static class S
{
    public const string Rainbow = "#FF0000,#FFA500,#FFFF00,#00FF00,#00FFFF,#0000FF,#8800FF";

    public static ParamDef Color(string key, string label, string def, ParamVisibleWhen? v = null) =>
        new(key, label, ParamKind.Color, Fx.GroupColor, def, VisibleWhen: v);

    public static ParamDef Mode(string[] opts, string def) =>
        new("colorMode", "色彩模式", ParamKind.Enum, Fx.GroupColor, def, Options: opts);

    public static ParamDef ColorSource(string def = "hsv") =>
        new("colorSource", "色彩来源", ParamKind.Enum, Fx.GroupColor, def, Options: Opts.ColorSource);

    public static ParamDef Palette(string def, string[]? visibleColorModes = null) =>
        new("palette", "调色盘", ParamKind.Palette, Fx.GroupColor, def, 1, Fx.MaxPaletteColors, 1,
            VisibleWhen: visibleColorModes == null ? null : new ParamVisibleWhen("colorMode", visibleColorModes));

    public static ParamDef Loop(string def = "bounce", ParamVisibleWhen? v = null) =>
        new("paletteLoop", "调色盘循环", ParamKind.Enum, Fx.GroupColor, def, Options: Opts.Loop,
            VisibleWhen: v ?? When("colorMode", "multi"));

    public static ParamDef BgColor(string def = "#00000000", ParamVisibleWhen? v = null) =>
        new("bgColor", "底色", ParamKind.Color, Fx.GroupColor, def, VisibleWhen: v);

    public static ParamDef Enum(string key, string label, string[] opts, string def, string group = Fx.GroupMotion, ParamVisibleWhen? v = null) =>
        new(key, label, ParamKind.Enum, group, def, Options: opts, VisibleWhen: v);

    public static ParamDef Slider(string key, string label, string def, double min, double max, double step, ParamVisibleWhen? v = null) =>
        new(key, label, ParamKind.Slider, Fx.GroupMotion, def, min, max, step, VisibleWhen: v);

    public static ParamDef Bool(string key, string label, string def, ParamVisibleWhen? v = null) =>
        new(key, label, ParamKind.Bool, Fx.GroupMotion, def, VisibleWhen: v);

    public static ParamDef Speed(string label = "速率", string def = "1.0", ParamVisibleWhen? v = null) =>
        new("speed", label, ParamKind.Slider, Fx.GroupMotion, def, Fx.SpeedMin, Fx.SpeedMax, Fx.SpeedStep, VisibleWhen: v);

    public static ParamDef DecaySpeed(string label = "消退速度", string def = "1.0", ParamVisibleWhen? v = null) =>
        new("decaySpeed", label, ParamKind.Slider, Fx.GroupMotion, def, Fx.SpeedMin, Fx.DecaySpeedMax, Fx.SpeedStep, VisibleWhen: v);

    public static ParamDef Direction(string def = "0", ParamVisibleWhen? v = null) =>
        new("direction", "方向", ParamKind.Slider, Fx.GroupMotion, def, 0, 360, 1, VisibleWhen: v);

    public static ParamVisibleWhen When(string key, params string[] values) => new(key, values);
}
