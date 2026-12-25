namespace TopLapRgb.Core;

/// <summary>按设备能力、驱动白名单与系统信号源计算可用灯效、子样式与参数（对外单一下发口径）。</summary>
public static class EffectSupport
{
    /// <summary>单区 / 四区键盘允许的并行精简灯效白名单（契约 §1.1）。</summary>
    public static readonly string[] NonPerKeyAllowedEffects =
    [
        "static-solid",
        "static-gradient",
        "breathing",
        "rainbow",
        "flow",
        "wave",
        "screen-ambient",
        "audio-viz",
    ];

    /// <summary>非单键设备必须隐藏的依赖二维坐标子样式（契约 §1.1）。</summary>
    private static readonly Dictionary<string, HashSet<string>> NonPerKeyHiddenStyles = new(StringComparer.Ordinal)
    {
        ["flow"] = new(["wisp"], StringComparer.Ordinal),
        ["wave"] = new(["bars", "cliff"], StringComparer.Ordinal),
        ["rainbow"] = new(["rotate", "expand"], StringComparer.Ordinal),
    };

    /// <summary>非单键设备必须隐藏的依赖单键几何坐标参数。</summary>
    private static readonly HashSet<string> NonPerKeyHiddenParams = new(StringComparer.Ordinal)
    {
        "radius",
        "arms",
        "twist",
        "centerX",
        "centerY",
        "interference",
        "width",
        "trail",
        "angle",
    };

    public static bool IsNonPerKey(HwCapability cap) => cap is HwCapability.OneZone or HwCapability.FourZone;

    public static string[] Resolve(IReadOnlyList<LightEffect> effects, DeviceCapabilities caps, bool audio, bool screen, bool telemetry)
    {
        string[]? whitelist = caps.SupportedEffects;
        int rank;
        if (whitelist != null)
        {
            if (whitelist.Length == 0) return [];
            rank = 0;
        }
        else
        {
            rank = caps.Primary switch
            {
                HwCapability.OneZone => 1,
                HwCapability.FourZone => 2,
                HwCapability.PerKey => 3,
                _ => caps.ZoneCount switch
                {
                    <= 0 => 0,
                    1 => 1,
                    <= 3 => 2,
                    _ => 3,
                },
            };
            if (rank == 0) return [];
        }

        if (whitelist != null)
        {
            // 驱动显式白名单（含原厂直控 ID）优先；仅过滤目录内依赖缺失信号源的条目，不与软件目录名求交集。
            var byId = new Dictionary<string, LightEffect>(effects.Count, StringComparer.Ordinal);
            foreach (var effect in effects) byId[effect.Id] = effect;
            var allowedResult = new List<string>(whitelist.Length);
            foreach (var id in whitelist)
            {
                if (byId.TryGetValue(id, out var e) && ((e.RequiresAudio && !audio) || (e.RequiresScreen && !screen) || (e.RequiresTelemetry && !telemetry)))
                    continue;
                allowedResult.Add(id);
            }
            return allowedResult.ToArray();
        }

        if (rank is 1 or 2)
        {
            var byId = new Dictionary<string, LightEffect>(effects.Count, StringComparer.Ordinal);
            foreach (var effect in effects) byId[effect.Id] = effect;
            var result = new List<string>(NonPerKeyAllowedEffects.Length);
            foreach (string id in NonPerKeyAllowedEffects)
            {
                if (!byId.TryGetValue(id, out var e)) continue;
                if ((e.RequiresAudio && !audio) || (e.RequiresScreen && !screen) || (e.RequiresTelemetry && !telemetry)) continue;
                result.Add(id);
            }
            return result.ToArray();
        }

        var list = new List<string>();
        foreach (var effect in effects)
        {
            if (MinRank(effect.MinCap) > rank) continue;
            if (effect.RequiresAudio && !audio) continue;
            if (effect.RequiresScreen && !screen) continue;
            if (effect.RequiresTelemetry && !telemetry) continue;
            list.Add(effect.Id);
        }
        return list.ToArray();
    }

    /// <summary>过滤当前设备能力下允许暴露的 style 枚举选项（不往灯效内部塞设备特化）。</summary>
    public static string[] FilterStyles(string effectId, IReadOnlyList<string> styles, HwCapability cap)
    {
        if (!IsNonPerKey(cap) || !NonPerKeyHiddenStyles.TryGetValue(effectId, out var hidden))
            return [.. styles];
        var list = new List<string>(styles.Count);
        foreach (var s in styles)
            if (!hidden.Contains(s)) list.Add(s);
        return list.ToArray();
    }

    /// <summary>过滤当前设备能力下允许暴露的参数定义（隐藏二维坐标相关参数与不可用 style 选项）。</summary>
    public static IReadOnlyList<ParamDef> FilterSchema(LightEffect effect, HwCapability cap)
    {
        if (!IsNonPerKey(cap)) return effect.Schema;
        var filtered = new List<ParamDef>(effect.Schema.Count);
        foreach (var p in effect.Schema)
        {
            if (NonPerKeyHiddenParams.Contains(p.Key)) continue;
            if (p.Key == "style" && p.Options != null)
            {
                var opts = FilterStyles(effect.Id, p.Options, cap);
                string def = opts.Contains(p.Default) ? p.Default : (opts.Length > 0 ? opts[0] : p.Default);
                filtered.Add(p with { Options = opts, Default = def });
                continue;
            }
            filtered.Add(p);
        }
        return filtered;
    }

    private static int MinRank(string? minCap) => minCap switch
    {
        "1zone" => 1,
        "4zone" => 2,
        "perkey" => 3,
        _ => 3,
    };
}
