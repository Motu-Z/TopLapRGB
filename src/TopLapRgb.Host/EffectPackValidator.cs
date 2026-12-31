using System.Globalization;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>效果包声明式校验与归一化：所有数值、颜色、调色盘与键组遵循运行时的同一套边界。</summary>
internal static class EffectPackValidator
{
    private static readonly Dictionary<string, string> BlendNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["normal"] = "Normal",
        ["add"] = "Add",
        ["screen"] = "Screen",
        ["multiply"] = "Multiply",
    };

    public static bool TryValidate(byte[]? utf8Json, out EffectPackValidationResult? result, out string errorCode, out string errorMessage)
    {
        result = null;
        errorCode = "";
        errorMessage = "";
        if (utf8Json == null || utf8Json.Length == 0)
        {
            errorCode = "invalid_json";
            errorMessage = "效果包内容为空";
            return false;
        }
        if (utf8Json.Length > EffectPackRules.MaxBytes)
        {
            errorCode = "pack_too_large";
            errorMessage = $"效果包超过大小上限（{EffectPackRules.MaxBytes / 1024} KiB）";
            return false;
        }
        EffectPack? raw;
        try
        {
            raw = JsonSerializer.Deserialize(utf8Json, HostJsonContext.Default.EffectPack);
        }
        catch (JsonException)
        {
            errorCode = "invalid_json";
            errorMessage = "效果包 JSON 格式无效";
            return false;
        }
        if (raw == null)
        {
            errorCode = "invalid_json";
            errorMessage = "效果包 JSON 不能为空";
            return false;
        }
        return TryValidate(raw, out result, out errorCode, out errorMessage);
    }

    public static bool TryValidate(EffectPack raw, out EffectPackValidationResult? result, out string errorCode, out string errorMessage)
    {
        result = null;
        errorCode = "";
        errorMessage = "";
        if (!string.Equals(raw.Format, EffectPackRules.Format, StringComparison.Ordinal))
        {
            errorCode = "invalid_format";
            errorMessage = $"format 必须为 {EffectPackRules.Format}";
            return false;
        }
        if (raw.SchemaVersion > EffectPackRules.SchemaVersion)
        {
            errorCode = "unsupported_schema";
            errorMessage = $"效果包版本 {raw.SchemaVersion} 高于当前支持的版本 {EffectPackRules.SchemaVersion}，请升级 TopLapRGB 后再导入";
            return false;
        }
        if (raw.SchemaVersion != EffectPackRules.SchemaVersion)
        {
            errorCode = "invalid_schema_version";
            errorMessage = $"效果包版本无效（当前仅支持 {EffectPackRules.SchemaVersion}）";
            return false;
        }
        if (raw.Layers == null)
        {
            errorCode = "invalid_layers";
            errorMessage = "效果包缺少 layers 图层列表";
            return false;
        }
        if (raw.Layers.Count > EffectPackRules.MaxLayers)
        {
            errorCode = "too_many_layers";
            errorMessage = $"图层数量超过上限（{EffectPackRules.MaxLayers}）";
            return false;
        }

        var warnings = new List<string>();
        var layers = new List<LayerState>(raw.Layers.Count);
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < raw.Layers.Count; i++)
        {
            LayerState? source = raw.Layers[i];
            if (source == null)
            {
                warnings.Add($"第 {i + 1} 个图层无效，已跳过");
                continue;
            }
            string effectId = (source.Effect ?? "").Trim();
            if (effectId.Length == 0 || !EffectCatalog.Contains(effectId))
            {
                warnings.Add($"第 {i + 1} 个图层使用了未知效果「{(effectId.Length == 0 ? "未指定" : effectId)}」，已跳过");
                continue;
            }
            layers.Add(NormalizeLayer(source, effectId, i + 1, usedIds));
        }
        if (layers.Count == 0)
        {
            errorCode = "no_valid_layers";
            errorMessage = "效果包中没有可用的图层";
            return false;
        }

        var uses = EffectPackRules.ComputeUses(layers);
        if (raw.Uses != null && !SameUses(raw.Uses, uses))
            warnings.Add("uses 声明与图层实际用到的采集源不一致，已自动更新");

        List<KeyGroup>? keyGroups = null;
        if (raw.KeyGroups != null)
        {
            if (raw.KeyGroups.Count > EffectPackRules.MaxKeyGroups)
                warnings.Add($"键组数量超过上限（{EffectPackRules.MaxKeyGroups}），多余键组已忽略");
            keyGroups = LightingStateNormalizer.NormalizeKeyGroups(raw.KeyGroups);
        }

        var pack = new EffectPack
        {
            Format = EffectPackRules.Format,
            SchemaVersion = EffectPackRules.SchemaVersion,
            Meta = NormalizeMeta(raw.Meta),
            Uses = uses,
            KeyGroups = keyGroups,
            Layers = layers,
        };
        result = new EffectPackValidationResult { Pack = pack, Warnings = warnings };
        return true;
    }

    private static EffectPackMeta NormalizeMeta(EffectPackMeta? raw)
    {
        string name = CleanText(raw?.Name, EffectPackRules.MaxMetaNameLength);
        if (name.Length == 0) name = "未命名效果包";
        string? author = OptionalText(raw?.Author, EffectPackRules.MaxMetaAuthorLength);
        string? description = OptionalText(raw?.Description, EffectPackRules.MaxMetaDescriptionLength);
        List<string>? tags = null;
        if (raw?.Tags != null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (string? rawTag in raw.Tags)
            {
                if (list.Count >= EffectPackRules.MaxTags) break;
                string tag = CleanText(rawTag, EffectPackRules.MaxTagLength);
                if (tag.Length == 0 || !seen.Add(tag)) continue;
                list.Add(tag);
            }
            if (list.Count > 0) tags = list;
        }
        return new EffectPackMeta { Name = name, Author = author, Description = description, Tags = tags };
    }

    private static LayerState NormalizeLayer(LayerState source, string effectId, int index, HashSet<string> usedIds)
    {
        string id = CleanText(source.Id, EffectPackRules.MaxLayerIdLength);
        if (id.Length == 0) id = $"layer-{index}";
        if (!usedIds.Add(id))
        {
            string baseId = id;
            for (int n = 2; ; n++)
            {
                string candidate = $"{baseId}-{n}";
                if (candidate.Length > EffectPackRules.MaxLayerIdLength)
                    candidate = candidate[..EffectPackRules.MaxLayerIdLength];
                if (usedIds.Add(candidate))
                {
                    id = candidate;
                    break;
                }
            }
        }

        string blend = BlendNames.TryGetValue((source.Blend ?? "").Trim(), out string? canonicalBlend) ? canonicalBlend : "Normal";
        double opacity = double.IsFinite(source.Opacity) ? Math.Clamp(source.Opacity, 0.0, 1.0) : 1.0;
        var effect = EffectCatalog.Create(effectId);
        var layer = new LayerState
        {
            Id = id,
            Effect = effectId,
            Visible = source.Visible,
            Blend = blend,
            Opacity = opacity,
            LumaKey = source.LumaKey,
            Params = NormalizeParams(source.Params, effect.Schema),
            Mask = NormalizeMask(source.Mask),
            KeyColors = NormalizeKeyColors(source.KeyColors),
        };
        return layer;
    }

    internal static Dictionary<string, string> NormalizeEffectParams(Dictionary<string, string>? source, IReadOnlyList<ParamDef> schema) =>
        NormalizeParams(source, schema);

    private static Dictionary<string, string> NormalizeParams(Dictionary<string, string>? source, IReadOnlyList<ParamDef> schema)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ParamDef def in schema)
        {
            string raw = def.Default ?? "";
            if (source != null && source.TryGetValue(def.Key, out string? provider) && provider != null)
                raw = provider;
            result[def.Key] = NormalizeParamValue(def, raw);
        }
        return result;
    }

    private static string NormalizeParamValue(ParamDef def, string raw)
    {
        string value = raw.Trim();
        switch (def.Kind)
        {
            case ParamKind.Color:
                return TryParseColor(value, out RgbColor color) ? Hex(color) : FallbackColor(def);
            case ParamKind.Palette:
                return NormalizePalette(value, def.Default);
            case ParamKind.Slider:
                return NormalizeSlider(def, value);
            case ParamKind.Enum:
                if (def.Options is { Length: > 0 } options)
                    return Array.IndexOf(options, value) >= 0 ? value : FallbackEnum(def, options);
                return value;
            case ParamKind.Bool:
                return NormalizeBool(value, def.Default);
            case ParamKind.GroupColors:
                return NormalizeGroupColors(value);
            default:
                return value;
        }
    }

    private static string NormalizeSlider(ParamDef def, string raw)
    {
        double value;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            double.TryParse(def.Default, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            if (!double.IsFinite(value)) value = def.Min;
        }
        double max = def.Max;
        if (string.Equals(def.Key, "speed", StringComparison.Ordinal))
            max = Math.Min(max, EffectPackRules.MaxSpeedMultiplier);
        else if (string.Equals(def.Key, "decaySpeed", StringComparison.Ordinal))
            max = Math.Min(max, EffectPackRules.MaxDecaySpeedMultiplier);
        if (max < def.Min) max = def.Min;
        value = Math.Clamp(value, def.Min, max);
        return value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    private static string NormalizePalette(string raw, string fallback)
    {
        var colors = new List<RgbColor>();
        foreach (string token in raw.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (colors.Count >= EffectPackRules.MaxPaletteColors) break;
            if (TryParseColor(token.Trim(), out RgbColor color)) colors.Add(color);
        }
        var fallbackColors = new List<RgbColor>();
        foreach (string token in (fallback ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (fallbackColors.Count >= EffectPackRules.MaxPaletteColors) break;
            if (TryParseColor(token.Trim(), out RgbColor color)) fallbackColors.Add(color);
        }
        if (colors.Count == 0) colors.AddRange(fallbackColors);
        for (int i = 0; colors.Count < 3 && i < fallbackColors.Count && colors.Count < EffectPackRules.MaxPaletteColors; i++)
        {
            bool exists = false;
            foreach (RgbColor c in colors)
            {
                if (c == fallbackColors[i])
                {
                    exists = true;
                    break;
                }
            }
            if (!exists) colors.Add(fallbackColors[i]);
        }
        for (int i = 0; colors.Count < 3 && i < fallbackColors.Count && colors.Count < EffectPackRules.MaxPaletteColors; i++)
            colors.Add(fallbackColors[i]);
        return string.Join(",", colors.Select(Hex));
    }

    private static string NormalizeBool(string value, string fallback)
    {
        string def = string.Equals((fallback ?? "").Trim(), "true", StringComparison.OrdinalIgnoreCase) || fallback == "1" ? "true" : "false";
        return value.ToLowerInvariant() switch
        {
            "true" or "1" => "true",
            "false" or "0" => "false",
            _ => def,
        };
    }

    private static string FallbackColor(ParamDef def)
    {
        if (TryParseColor(def.Default, out RgbColor color)) return Hex(color);
        return "#ffffff";
    }

    private static string FallbackEnum(ParamDef def, string[] options)
    {
        if (def.Default != null && Array.IndexOf(options, def.Default) >= 0) return def.Default;
        return options[0];
    }

    private static string NormalizeGroupColors(string raw)
    {
        var entries = new List<(string Id, RgbColor Color)>();
        foreach (string token in raw.Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq <= 0 || eq == token.Length - 1) continue;
            string id = token[..eq].Trim();
            if (!KeyGroupRules.IsValidGroupId(id)) continue;
            if (!TryParseColor(token[(eq + 1)..].Trim(), out RgbColor color)) continue;
            int existing = entries.FindIndex(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) entries[existing] = (id, color);
            else if (entries.Count < EffectPackRules.MaxKeyGroups) entries.Add((id, color));
        }
        return string.Join(";", entries.Select(e => $"{e.Id}={Hex(e.Color)}"));
    }

    private static int[]? NormalizeMask(int[]? mask)
    {
        if (mask == null || mask.Length == 0) return null;
        var seen = new HashSet<int>();
        var list = new List<int>(Math.Min(mask.Length, EffectPackRules.MaxMaskIndices));
        foreach (int index in mask)
        {
            if (index < 0 || !seen.Add(index)) continue;
            list.Add(index);
            if (list.Count >= EffectPackRules.MaxMaskIndices) break;
        }
        list.Sort();
        return list.Count == 0 ? null : list.ToArray();
    }

    private static Dictionary<int, string>? NormalizeKeyColors(Dictionary<int, string>? keyColors)
    {
        if (keyColors == null || keyColors.Count == 0) return null;
        var result = new Dictionary<int, string>();
        foreach (var (index, rawColor) in keyColors.OrderBy(kv => kv.Key))
        {
            if (index < 0 || result.Count >= EffectPackRules.MaxKeyColors) continue;
            if (TryParseColor(rawColor, out RgbColor color)) result[index] = Hex(color);
        }
        return result.Count == 0 ? null : result;
    }

    private static bool SameUses(List<string> declared, List<string> actual)
    {
        if (declared.Count != actual.Count) return false;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? item in declared)
        {
            string value = (item ?? "").Trim();
            if (value.Length == 0 || !set.Add(value)) return false;
        }
        foreach (string item in actual)
            if (!set.Contains(item)) return false;
        return true;
    }

    private static bool TryParseColor(string? raw, out RgbColor color) => RgbColor.TryFromHex(raw, out color);

    private static string Hex(RgbColor color) => color.A == 255
        ? $"#{color.R:x2}{color.G:x2}{color.B:x2}"
        : $"#{color.R:x2}{color.G:x2}{color.B:x2}{color.A:x2}";

    private static string CleanText(string? value, int maxLength)
    {
        string text = (value ?? "").Trim();
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static string? OptionalText(string? value, int maxLength)
    {
        string text = CleanText(value, maxLength);
        return text.Length == 0 ? null : text;
    }
}
