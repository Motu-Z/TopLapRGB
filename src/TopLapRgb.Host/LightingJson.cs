using System.Text.Json;
using System.Text.Json.Serialization;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

internal sealed class CamelCaseParamKindConverter() : JsonStringEnumConverter<ParamKind>(JsonNamingPolicy.CamelCase);

/// <summary>超时行为仅保留熄灯/省电；旧状态里的 HandBack/None 一律按熄灯读取。</summary>
internal sealed class DeviceIdleBehaviorConverter : JsonConverter<DeviceIdleBehavior>
{
    public override DeviceIdleBehavior Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return string.Equals(reader.GetString(), nameof(DeviceIdleBehavior.Eco), StringComparison.OrdinalIgnoreCase)
                ? DeviceIdleBehavior.Eco
                : DeviceIdleBehavior.Blackout;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value) && value == (int)DeviceIdleBehavior.Eco)
            return DeviceIdleBehavior.Eco;
        throw new JsonException("Invalid DeviceIdleBehavior value.");
    }

    public override void Write(Utf8JsonWriter writer, DeviceIdleBehavior value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == DeviceIdleBehavior.Eco ? nameof(DeviceIdleBehavior.Eco) : nameof(DeviceIdleBehavior.Blackout));
}
internal sealed class CamelCaseHotkeyActionConverter() : JsonStringEnumConverter<HotkeyAction>(JsonNamingPolicy.CamelCase);

internal sealed record VersionPayload(string Version);
internal sealed record SystemStatusPayload(bool PeekActive);
internal sealed record LogDirectoryPayload(bool Ok, string Directory);
internal sealed record StartupPayload(bool Supported, bool Enabled);
internal sealed record StartupRequest(bool Enabled);
internal sealed record ZonePayload(int Id, string Name);
internal sealed record LedPayload(int Index, string Id, string Label, float X, float Y, float Width, float Height, int Zone);
internal sealed record LayoutPayload(string Id, string Name, float Width, float Height, ZonePayload[] Zones, LedPayload[] Leds);
internal sealed record EffectPayload(string Id, string Name, string MinCap, IReadOnlyList<ParamDef> Schema);
internal sealed record CapabilitiesPayload(
    bool AudioAvailable,
    bool ScreenAvailable,
    bool TelemetryAvailable,
    string ScreenBackend,
    int[] AcpiKeys,
    bool ScreenWgcAvailable,
    string? ScreenWgcReason,
    bool ScreenDxgiAvailable,
    string? ScreenDxgiReason);
internal sealed record ScreenWindowPayload(long Handle, string Title);
internal sealed record ServerPayload(int PreferredPort, int ActualPort, bool PortFallback);
internal sealed record DeviceStateResponsePayload(
    int DevIdx,
    string DeviceKey,
    string DriverId,
    bool Attached,
    bool Faulted,
    string LeaseWarning,
    DeviceCapabilities Capabilities,
    FirmwareState Firmware,
    LayoutPayload Layout,
    DeviceLightingState State,
    string? NativeColor,
    string? NativeEffect);
internal sealed record UnadaptedDevicePayload(string Name, string VendorId, string ProductId);
internal sealed record StateResponsePayload(
    int TopologyEpoch,
    string PowerEnv,
    ServerPayload Server,
    CapabilitiesPayload Capabilities,
    GlobalLightingState Global,
    EffectPayload[] Effects,
    DeviceStateResponsePayload[] Devices,
    UnadaptedDevicePayload[] UnadaptedDevices);
internal sealed record FirmwarePresetPayload(string PresetId, bool Persist, FirmwareEffectParams? Params = null);
internal sealed record FirmwareSavePayload(bool Persist);
internal sealed record ControlErrorPayload(string Error, string Message);
internal sealed record StateDirtyEventPayload(string Type, string Reason);
internal sealed record HwEventPayload(string Type, string Level, string Message);
internal sealed record ShutdownEventPayload(string Type);
internal sealed record DevicesChangedEventPayload(string Type, int TopologyEpoch);
internal sealed record DeviceStateEventPayload(string Type, string DeviceKey, bool Attached, bool Faulted, string Reason);
internal sealed record NativeColorEventPayload(string Type, string DeviceKey, string Color, string? Effect);
internal sealed record CalibrationStartRequest(string Mode, string? DeviceKey = null);
internal sealed record CalibrationStepRequest(string Action, string? Mode = null, string? Label = null, int? Index = null, string? DeviceKey = null);
internal sealed record CalibrationExportRequest(string? Note = null, string? DeviceKey = null, bool IncludeDiagnostics = false);
internal sealed record CalibrationStopRequest(string? DeviceKey = null);
internal sealed record CalibrationImportRequest(string? CalibrationJson = null, string? DeviceKey = null);
internal sealed record CalibrationExportResponse(string FileName, string Markdown, CalibrationDiff Diff, string LayoutPatch, string CalibrationJson);
internal sealed record CalibrationImportResponse(int ImportedCount, int TotalCount, CalibrationEventPayload Event);
internal sealed record CalibrationLayoutSummaryPayload(string Id, string Name);
internal sealed record CalibrationLayoutRequest(string? LayoutId = null, string? LayoutJson = null, string? DeviceKey = null);
internal sealed record CalibrationLayoutResponse(LayoutPayload Layout, CalibrationEventPayload Event);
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
    IReadOnlyList<CalibrationVerifyEntry>? VerifyResults = null,
    string? LayoutId = null,
    string? LayoutName = null,
    string? CurrentKeyId = null,
    string? CurrentKeyLabel = null,
    Dictionary<string, int>? KeyOverrides = null,
    IReadOnlyList<CalibrationConflict>? Conflicts = null,
    IReadOnlyList<CalibrationUnlitKey>? UnlitLayoutKeys = null,
    Dictionary<string, int>? LocalOverrides = null,
    string? DeviceKey = null);

/// <summary>Host 源生成 JSON 上下文：camelCase、忽略大小写，枚举以字符串输出，兼容 NativeAOT。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    Converters =
    [
        typeof(JsonStringEnumConverter<HwCapability>),
        typeof(JsonStringEnumConverter<AppLifecycle>),
        typeof(JsonStringEnumConverter<DeviceControlSource>),
        typeof(JsonStringEnumConverter<RunMode>),
        typeof(DeviceIdleBehaviorConverter),
        typeof(JsonStringEnumConverter<PowerEnv>),
        typeof(JsonStringEnumConverter<DcPolicy>),
        typeof(JsonStringEnumConverter<FirmwareColorBehavior>),
        typeof(JsonStringEnumConverter<FirmwareDirectionKind>),
        typeof(CamelCaseParamKindConverter),
        typeof(CamelCaseHotkeyActionConverter),
    ])]
[JsonSerializable(typeof(LightingState))]
[JsonSerializable(typeof(GlobalLightingState))]
[JsonSerializable(typeof(DeviceLightingState))]
[JsonSerializable(typeof(DeviceIdleOverride))]
[JsonSerializable(typeof(DeviceIdleBehavior))]
[JsonSerializable(typeof(LightingStateDocument))]
[JsonSerializable(typeof(Dictionary<string, DeviceLightingState>))]
[JsonSerializable(typeof(CoordRect))]
[JsonSerializable(typeof(ScreenRoi))]
[JsonSerializable(typeof(ScreenSettings))]
[JsonSerializable(typeof(ScreenWindowPayload))]
[JsonSerializable(typeof(ScreenWindowPayload[]))]
[JsonSerializable(typeof(WindowPlacementState))]
[JsonSerializable(typeof(KeyGroup))]
[JsonSerializable(typeof(EffectPack))]
[JsonSerializable(typeof(EffectPackMeta))]
[JsonSerializable(typeof(EffectPackValidationResult))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<KeyGroup>))]
[JsonSerializable(typeof(SystemRule))]
[JsonSerializable(typeof(List<SystemRule>))]
[JsonSerializable(typeof(MetricDescriptor))]
[JsonSerializable(typeof(MetricDescriptor[]))]
[JsonSerializable(typeof(SignalEventDescriptor))]
[JsonSerializable(typeof(SignalEventDescriptor[]))]
[JsonSerializable(typeof(SystemStatusPayload))]
[JsonSerializable(typeof(DeviceCapabilities))]
[JsonSerializable(typeof(EffectParamSupport))]
[JsonSerializable(typeof(Dictionary<string, EffectParamSupport>))]
[JsonSerializable(typeof(LayerState))]
[JsonSerializable(typeof(List<LayerState>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<int, string>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, int>))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(HotkeyConfig))]
[JsonSerializable(typeof(HotkeyBinding))]
[JsonSerializable(typeof(List<HotkeyBinding>))]
[JsonSerializable(typeof(GlobalHotkeyBinding))]
[JsonSerializable(typeof(List<GlobalHotkeyBinding>))]
[JsonSerializable(typeof(HotkeyConfigJson.StateDocumentV2))]
[JsonSerializable(typeof(HotkeyConfigJson.GlobalStateDocument))]
[JsonSerializable(typeof(HotkeyConfigJson.ScreenStateDocument))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(FirmwareState))]
[JsonSerializable(typeof(FirmwarePreset))]
[JsonSerializable(typeof(IReadOnlyList<FirmwarePreset>))]
[JsonSerializable(typeof(FirmwareEffectParams))]
[JsonSerializable(typeof(RgbColor))]
[JsonSerializable(typeof(IReadOnlyList<RgbColor>))]
[JsonSerializable(typeof(List<RgbColor>))]
[JsonSerializable(typeof(RgbColor[]))]
[JsonSerializable(typeof(ParamDef))]
[JsonSerializable(typeof(IReadOnlyList<ParamDef>))]
[JsonSerializable(typeof(ParamVisibleWhen))]
[JsonSerializable(typeof(VersionPayload))]
[JsonSerializable(typeof(LogDirectoryPayload))]
[JsonSerializable(typeof(StartupPayload))]
[JsonSerializable(typeof(StartupRequest))]
[JsonSerializable(typeof(DeviceStateResponsePayload))]
[JsonSerializable(typeof(DeviceStateResponsePayload[]))]
[JsonSerializable(typeof(StateResponsePayload))]
[JsonSerializable(typeof(FirmwarePresetPayload))]
[JsonSerializable(typeof(FirmwareSavePayload))]
[JsonSerializable(typeof(ControlErrorPayload))]
[JsonSerializable(typeof(StateDirtyEventPayload))]
[JsonSerializable(typeof(HwEventPayload))]
[JsonSerializable(typeof(ShutdownEventPayload))]
[JsonSerializable(typeof(DevicesChangedEventPayload))]
[JsonSerializable(typeof(DeviceStateEventPayload))]
[JsonSerializable(typeof(NativeColorEventPayload))]
[JsonSerializable(typeof(CalibrationStartRequest))]
[JsonSerializable(typeof(CalibrationStepRequest))]
[JsonSerializable(typeof(CalibrationExportRequest))]
[JsonSerializable(typeof(CalibrationStopRequest))]
[JsonSerializable(typeof(CalibrationImportRequest))]
[JsonSerializable(typeof(CalibrationExportResponse))]
[JsonSerializable(typeof(CalibrationImportResponse))]
[JsonSerializable(typeof(CalibrationLayoutSummaryPayload))]
[JsonSerializable(typeof(List<CalibrationLayoutSummaryPayload>))]
[JsonSerializable(typeof(CalibrationLayoutRequest))]
[JsonSerializable(typeof(CalibrationLayoutResponse))]
[JsonSerializable(typeof(CalibrationEventPayload))]
[JsonSerializable(typeof(CalibrationConflict))]
[JsonSerializable(typeof(CalibrationUnlitKey))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationConflict>))]
[JsonSerializable(typeof(IReadOnlyList<CalibrationUnlitKey>))]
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
