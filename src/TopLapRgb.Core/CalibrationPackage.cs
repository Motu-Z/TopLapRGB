using System.Text.Json;
using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

public static class CalibrationPackageFormat
{
    public const string Id = "toplaprgb.calibration";
    public const int Version = 1;
    public const string Source = "calibration";
    public const string Status = "experimental";
}

public static class KeySlotValidation
{
    public static bool IsValidSlotOffset(int offset, int frameSize, int slotStride, int firstSlotOffset)
    {
        if (frameSize < 3 || slotStride <= 0 || firstSlotOffset < 0 || firstSlotOffset > frameSize - 3) return false;
        if (offset < firstSlotOffset || offset > frameSize - 3) return false;
        return (offset - firstSlotOffset) % slotStride == 0;
    }
}

public sealed class CalibrationPackage
{
    [JsonPropertyName("format")] public string? Format { get; init; }
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("source")] public string? Source { get; init; }
    [JsonPropertyName("status")] public string? Status { get; init; }
    [JsonPropertyName("layout_id")] public string? LayoutId { get; init; }
    [JsonPropertyName("frame_size")] public int FrameSize { get; init; }
    [JsonPropertyName("slot_stride")] public int SlotStride { get; init; }
    [JsonPropertyName("first_slot_offset")] public int FirstSlotOffset { get; init; }
    [JsonPropertyName("slot_overrides")] public Dictionary<string, int>? SlotOverrides { get; init; }
    [JsonPropertyName("unlit_keys")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? UnlitKeys { get; init; }
    [JsonPropertyName("diagnostics")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CalibrationDiagnostics? Diagnostics { get; init; }
}

public sealed class CalibrationDiagnostics
{
    [JsonPropertyName("dmi_board")] public string? DmiBoard { get; init; }
    [JsonPropertyName("system_model")] public string? SystemModel { get; init; }
    [JsonPropertyName("bios_version")] public string? BiosVersion { get; init; }
}

public sealed record CalibrationImportValidationResult(
    bool Ok,
    IReadOnlyDictionary<string, int>? SlotOverrides,
    IReadOnlyDictionary<string, int>? MergedOverrides,
    IReadOnlyList<string> Errors)
{
    public string ErrorText => string.Join("；", Errors);
}

public static class CalibrationPackageCodec
{
    public static string Serialize(CalibrationPackage package) =>
        JsonSerializer.Serialize(package, CalibrationPackageJsonContext.Default.CalibrationPackage);

    public static CalibrationImportValidationResult Validate(
        string? json,
        KeyboardLayout layout,
        int frameSize,
        int slotStride,
        int firstSlotOffset,
        IReadOnlyDictionary<string, int>? existingOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(json))
            return Fail("校准 JSON 为空");

        CalibrationPackage? package;
        try
        {
            package = JsonSerializer.Deserialize(json, CalibrationPackageJsonContext.Default.CalibrationPackage);
        }
        catch (JsonException ex)
        {
            return Fail("校准 JSON 语法错误：" + ex.Message);
        }
        if (package == null) return Fail("校准 JSON 内容为空");

        if (!string.Equals(package.Format, CalibrationPackageFormat.Id, StringComparison.Ordinal))
            errors.Add($"format 必须为 {CalibrationPackageFormat.Id}");
        if (package.Version != CalibrationPackageFormat.Version)
            errors.Add($"不支持的校准 JSON 版本：{package.Version}（当前仅支持 version {CalibrationPackageFormat.Version}）");
        if (!string.Equals(package.Source, CalibrationPackageFormat.Source, StringComparison.Ordinal))
            errors.Add($"source 必须为 {CalibrationPackageFormat.Source}");
        if (!string.Equals(package.Status, CalibrationPackageFormat.Status, StringComparison.Ordinal))
            errors.Add($"status 必须为 {CalibrationPackageFormat.Status}");
        if (!KeySlotValidation.IsValidSlotOffset(firstSlotOffset, frameSize, slotStride, firstSlotOffset))
            errors.Add($"设备帧参数无效（frameSize={frameSize}，stride={slotStride}，first={firstSlotOffset}）");
        if (package.FrameSize != frameSize || package.SlotStride != slotStride || package.FirstSlotOffset != firstSlotOffset)
            errors.Add($"帧参数不匹配：文件（size={package.FrameSize}，stride={package.SlotStride}，first={package.FirstSlotOffset}），当前设备（size={frameSize}，stride={slotStride}，first={firstSlotOffset}）");
        if (string.IsNullOrWhiteSpace(package.LayoutId) || !string.Equals(package.LayoutId.Trim(), layout.Id, StringComparison.OrdinalIgnoreCase))
            errors.Add($"布局不匹配：校准文件为 {package.LayoutId ?? "(空)"}，当前设备布局为 {layout.Id}");

        var layoutIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var led in layout.Leds)
        {
            if (string.IsNullOrWhiteSpace(led.Id)) continue;
            layoutIds.TryAdd(led.Id.Trim(), led.Id.Trim());
        }

        var imported = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (package.SlotOverrides == null || package.SlotOverrides.Count == 0)
        {
            errors.Add("slot_overrides 为空，没有可导入的键位");
        }
        else
        {
            foreach (var pair in package.SlotOverrides.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                string rawKey = pair.Key?.Trim() ?? string.Empty;
                if (rawKey.Length == 0)
                {
                    errors.Add("slot_overrides 包含空键 id");
                    continue;
                }
                if (!layoutIds.TryGetValue(rawKey, out string? keyId))
                {
                    errors.Add($"布局 {layout.Id} 中不存在按键：{rawKey}");
                    continue;
                }
                if (imported.ContainsKey(keyId))
                {
                    errors.Add($"slot_overrides 中按键 id 重复：{keyId}");
                    continue;
                }
                if (!KeySlotValidation.IsValidSlotOffset(pair.Value, frameSize, slotStride, firstSlotOffset))
                    errors.Add($"按键 {keyId} 的槽位 {pair.Value} 未对齐或超出帧范围（起点 {firstSlotOffset}，步长 {slotStride}，帧长 {frameSize}）");
                imported[keyId] = pair.Value;
            }
        }

        if (package.UnlitKeys != null)
        {
            foreach (string raw in package.UnlitKeys)
            {
                string id = raw?.Trim() ?? string.Empty;
                if (id.Length == 0 || !layoutIds.ContainsKey(id))
                    errors.Add($"unlit_keys 引用了布局 {layout.Id} 中不存在的按键：{(id.Length == 0 ? "(空)" : id)}");
            }
        }

        var merged = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (existingOverrides != null)
        {
            foreach (var (rawKey, offset) in existingOverrides)
            {
                string key = rawKey?.Trim() ?? string.Empty;
                if (key.Length == 0 || !layoutIds.TryGetValue(key, out string? canonical)) continue;
                if (!KeySlotValidation.IsValidSlotOffset(offset, frameSize, slotStride, firstSlotOffset)) continue;
                merged[canonical] = offset;
            }
        }
        foreach (var (key, offset) in imported) merged[key] = offset;

        foreach (var group in merged.GroupBy(p => p.Value).OrderBy(g => g.Key))
        {
            string[] keys = group.Select(p => p.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
            if (keys.Length <= 1) continue;
            errors.Add($"重复绑定：槽位 {group.Key} 同时映射到 {string.Join(" / ", keys)}");
        }

        if (errors.Count > 0)
            return new CalibrationImportValidationResult(false, null, null, errors.Distinct().ToArray());
        return new CalibrationImportValidationResult(true, imported, merged, Array.Empty<string>());
    }

    private static CalibrationImportValidationResult Fail(string error) =>
        new(false, null, null, [error]);
}

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    WriteIndented = true)]
[JsonSerializable(typeof(CalibrationPackage))]
internal sealed partial class CalibrationPackageJsonContext : JsonSerializerContext;
