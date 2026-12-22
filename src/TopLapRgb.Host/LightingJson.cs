using System.Text.Json;
using System.Text.Json.Serialization;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

internal sealed class CamelCaseParamKindConverter() : JsonStringEnumConverter<ParamKind>(JsonNamingPolicy.CamelCase);
internal sealed class CamelCaseHotkeyActionConverter() : JsonStringEnumConverter<HotkeyAction>(JsonNamingPolicy.CamelCase);

internal sealed record VersionPayload(string Version);
internal sealed record ZonePayload(int Id, string Name);
internal sealed record LedPayload(int Index, string Id, string Label, float X, float Y, float Width, float Height, int Zone);
internal sealed record LayoutPayload(string Id, string Name, float Width, float Height, ZonePayload[] Zones, LedPayload[] Leds);
internal sealed record EffectPayload(string Id, string Name, string MinCap, IReadOnlyList<ParamDef> Schema);
internal sealed record DevicePayload(bool Attached, string DriverId, string Key, string LayoutId, string LayoutName);
internal sealed record CapabilitiesPayload(bool AudioAvailable, bool ScreenAvailable, bool TelemetryAvailable, bool FirmwareRead, bool FirmwarePersist, bool SupportsCalibration = false);
internal sealed record ServerPayload(int PreferredPort, int ActualPort, bool PortFallback);
internal sealed record StateResponsePayload(
    LayoutPayload Layout,
    EffectPayload[] Effects,
    FirmwareState Firmware,
    bool HardwareAttached,
    bool HardwareFaulted,
    string LeaseWarning,
    DevicePayload Device,
    CapabilitiesPayload Capabilities,
    ServerPayload Server,
    LightingState State);
internal sealed record FirmwarePresetPayload(string PresetId, bool Persist);
internal sealed record FirmwareSavePayload(bool Persist);
internal sealed record ControlErrorPayload(string Error, string Message);
internal sealed record StateDirtyEventPayload(string Type, string Reason);
internal sealed record HwEventPayload(string Type, string Level, string Message);
internal sealed record ShutdownEventPayload(string Type);
internal sealed record CalibrationStartRequest(string Mode);
internal sealed record CalibrationStepRequest(string Action, string? Mode = null, string? Label = null, int? Index = null);
internal sealed record CalibrationExportRequest(string? Note = null);
internal sealed record CalibrationExportResponse(string FileName, string Markdown, CalibrationDiff Diff);
internal sealed record CalibrationEventPayload(
    string Type,
    string Phase,
    string Mode,
    int Index,
    int Total,
    int? CurrentOffset,
    bool CapturePaused,
    int CapturedCount,
    IReadOnlyList<CalibrationRecentEntry> Recent,
    IReadOnlyList<CalibrationCapturedKey> UnlitKeys,
    string? VerifyInput = null,
    int? VerifyOffset = null,
    string? VerifyExpectedKeyId = null,
    string? VerifyError = null,
    IReadOnlyList<CalibrationVerifyEntry>? VerifyResults = null);

/// <summary>Host 源生成 JSON 上下文：camelCase、忽略大小写、4 个 PascalCase 枚举 + 2 个 camelCase 枚举，兼容 NativeAOT。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    Converters =
    [
        typeof(JsonStringEnumConverter<HwCapability>),
        typeof(JsonStringEnumConverter<RunMode>),
        typeof(JsonStringEnumConverter<PowerEnv>),
        typeof(JsonStringEnumConverter<DcPolicy>),
        typeof(CamelCaseParamKindConverter),
        typeof(CamelCaseHotkeyActionConverter),
    ])]
[JsonSerializable(typeof(LightingState))]
[JsonSerializable(typeof(LayerState))]
[JsonSerializable(typeof(List<LayerState>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<int, string>))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(HotkeyConfig))]
[JsonSerializable(typeof(HotkeyBinding))]
[JsonSerializable(typeof(List<HotkeyBinding>))]
[JsonSerializable(typeof(GlobalHotkeyBinding))]
[JsonSerializable(typeof(List<GlobalHotkeyBinding>))]
[JsonSerializable(typeof(HotkeyConfigJson.StateDocument))]
[JsonSerializable(typeof(FirmwareState))]
[JsonSerializable(typeof(FirmwarePreset))]
[JsonSerializable(typeof(IReadOnlyList<FirmwarePreset>))]
[JsonSerializable(typeof(ParamDef))]
[JsonSerializable(typeof(IReadOnlyList<ParamDef>))]
[JsonSerializable(typeof(ParamVisibleWhen))]
[JsonSerializable(typeof(VersionPayload))]
[JsonSerializable(typeof(StateResponsePayload))]
[JsonSerializable(typeof(FirmwarePresetPayload))]
[JsonSerializable(typeof(FirmwareSavePayload))]
[JsonSerializable(typeof(ControlErrorPayload))]
[JsonSerializable(typeof(StateDirtyEventPayload))]
[JsonSerializable(typeof(HwEventPayload))]
[JsonSerializable(typeof(ShutdownEventPayload))]
[JsonSerializable(typeof(CalibrationStartRequest))]
[JsonSerializable(typeof(CalibrationStepRequest))]
[JsonSerializable(typeof(CalibrationExportRequest))]
[JsonSerializable(typeof(CalibrationExportResponse))]
[JsonSerializable(typeof(CalibrationEventPayload))]
[JsonSerializable(typeof(CalibrationDiff))]
[JsonSerializable(typeof(CalibrationDiffAdded))]
[JsonSerializable(typeof(CalibrationDiffRemapped))]
[JsonSerializable(typeof(CalibrationDiffUnlitRef))]
[JsonSerializable(typeof(CalibrationCapturedKey))]
[JsonSerializable(typeof(CalibrationRecentEntry))]
[JsonSerializable(typeof(CalibrationVerifyEntry))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationDiffAdded>))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationDiffRemapped>))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationDiffUnlitRef>))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationCapturedKey>))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationRecentEntry>))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationVerifyEntry>))]
internal sealed partial class HostJsonContext : JsonSerializerContext;

/// <summary>Host 统一 JSON 选项（委托给源生成 <see cref="HostJsonContext"/>，零反射）。</summary>
public static class LightingJson
{
    public static readonly JsonSerializerOptions Options = HostJsonContext.Default.Options;
}
