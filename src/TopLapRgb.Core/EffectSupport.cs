namespace TopLapRgb.Core;

/// <summary>按设备能力、驱动白名单与系统信号源计算可用灯效列表（对外单一下发口径）。</summary>
public static class EffectSupport
{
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
        HashSet<string>? allowed = whitelist == null ? null : new HashSet<string>(whitelist, StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var effect in effects)
        {
            if (allowed != null)
            {
                if (!allowed.Contains(effect.Id)) continue;
            }
            else if (MinRank(effect.MinCap) > rank)
            {
                continue;
            }
            if (effect.RequiresAudio && !audio) continue;
            if (effect.RequiresScreen && !screen) continue;
            if (effect.RequiresTelemetry && !telemetry) continue;
            result.Add(effect.Id);
        }
        return result.ToArray();
    }

    private static int MinRank(string? minCap) => minCap switch
    {
        "1zone" => 1,
        "4zone" => 2,
        "perkey" => 3,
        _ => 3,
    };
}
