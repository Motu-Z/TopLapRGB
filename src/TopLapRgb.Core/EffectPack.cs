using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

/// <summary>声明式效果包格式常量与能力汇总。</summary>
public static class EffectPackRules
{
    public const string Format = "toplaprgb-effect-pack";
    public const int SchemaVersion = 1;
    public const int MaxBytes = 512 * 1024;
    public const int MaxLayers = 32;
    public const int MaxPaletteColors = 7;
    public const int MaxKeyGroups = KeyGroupRules.MaxGroups;
    public const float MaxSpeedMultiplier = 2.0f;
    public const float MaxDecaySpeedMultiplier = 5.0f;
    public const int MaxMetaNameLength = 80;
    public const int MaxMetaAuthorLength = 80;
    public const int MaxMetaDescriptionLength = 500;
    public const int MaxTags = 8;
    public const int MaxTagLength = 24;
    public const int MaxLayerIdLength = 64;
    public const int MaxMaskIndices = 1024;
    public const int MaxKeyColors = 512;

    private static readonly HashSet<string> ReactiveEffects = new(StringComparer.Ordinal)
    {
        "reactive-key", "reactive-zone", "ripple", "beam", "heatmap",
    };

    /// <summary>按图层实际效果汇总采集/交互依赖（screen、audio、reactive、telemetry）。</summary>
    public static List<string> ComputeUses(IEnumerable<LayerState>? layers)
    {
        bool screen = false, audio = false, reactive = false, telemetry = false;
        if (layers != null)
        {
            foreach (var layer in layers)
            {
                string id = layer?.Effect?.Trim() ?? "";
                if (id.Length == 0 || !EffectCatalog.Contains(id)) continue;
                var effect = EffectCatalog.Create(id);
                if (effect.RequiresScreen) screen = true;
                if (effect.RequiresAudio) audio = true;
                if (effect.RequiresTelemetry) telemetry = true;
                if (ReactiveEffects.Contains(id)) reactive = true;
            }
        }
        var uses = new List<string>(4);
        if (screen) uses.Add("screen");
        if (audio) uses.Add("audio");
        if (reactive) uses.Add("reactive");
        if (telemetry) uses.Add("telemetry");
        return uses;
    }
}

public sealed class EffectPackMeta
{
    public string Name { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Author { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Tags { get; set; }
}

/// <summary>可分享的纯声明式效果包：仅包含图层与键组配置，不包含任何可执行逻辑。</summary>
public sealed class EffectPack
{
    public string Format { get; set; } = "";
    public int SchemaVersion { get; set; }
    public EffectPackMeta Meta { get; set; } = new();
    public List<string> Uses { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<KeyGroup>? KeyGroups { get; set; }
    public List<LayerState> Layers { get; set; } = new();
}

public sealed class EffectPackValidationResult
{
    public EffectPack Pack { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}
