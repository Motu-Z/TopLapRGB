using System.Text.Json.Serialization;

namespace TopLapRgb.Diag;

internal sealed record DiagReport(
    [property: JsonPropertyName("collected_at")] string CollectedAt,
    [property: JsonPropertyName("devices")] IReadOnlyList<DiagDevice> Devices,
    [property: JsonPropertyName("matched_driver")] string? MatchedDriver,
    [property: JsonPropertyName("hid_counts")] HidCounts HidCounts,
    [property: JsonPropertyName("hid_message")] string? HidMessage,
    [property: JsonPropertyName("probe")] ProbeReport Probe,
    [property: JsonPropertyName("ec")] EcReport Ec,
    [property: JsonPropertyName("dmi")] DmiReport Dmi,
    [property: JsonPropertyName("layout")] LayoutReport Layout,
    [property: JsonPropertyName("whitelist")] WhitelistReport Whitelist,
    [property: JsonPropertyName("physical_params")] PhysicalParamsReport PhysicalParams,
    [property: JsonPropertyName("ec_logo")] EcLogoReport? EcLogo = null);

internal sealed record DiagDevice(
    [property: JsonPropertyName("vid")] string Vid,
    [property: JsonPropertyName("pid")] string Pid,
    [property: JsonPropertyName("bcd_device")] string BcdDevice,
    [property: JsonPropertyName("usage_page")] string UsagePage,
    [property: JsonPropertyName("usage")] string Usage,
    [property: JsonPropertyName("interface_number")] int InterfaceNumber,
    [property: JsonPropertyName("protocol")] string? Protocol,
    [property: JsonPropertyName("dmi_board")] string? DmiBoard,
    [property: JsonPropertyName("profile")] string? Profile,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("output_report_length")] ushort OutputReportLength,
    [property: JsonPropertyName("feature_report_length")] ushort FeatureReportLength,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("group")] string Group,
    [property: JsonPropertyName("note")] string? Note,
    [property: JsonPropertyName("lamp_array")] LampArrayReport? LampArray = null);

internal sealed record LampArrayReport(
    [property: JsonPropertyName("report_layout")] LampArrayReportLayout ReportLayout,
    [property: JsonPropertyName("array_attributes")] LampArrayAttributes? ArrayAttributes,
    [property: JsonPropertyName("control_state")] LampArrayControlState? ControlState,
    [property: JsonPropertyName("lamps")] IReadOnlyList<LampDescriptor> Lamps,
    [property: JsonPropertyName("summary_counts")] LampArraySummaryCounts SummaryCounts,
    [property: JsonPropertyName("error")] string? Error = null);

internal sealed record LampArrayReportLayout(
    [property: JsonPropertyName("reports")] IReadOnlyList<LampArrayReportEntry> Reports,
    [property: JsonPropertyName("max_multi_update_slots")] int? MaxMultiUpdateSlots,
    [property: JsonPropertyName("missing")] IReadOnlyList<string> Missing,
    [property: JsonPropertyName("unrecognized")] IReadOnlyList<string> Unrecognized);

internal sealed record LampArrayReportEntry(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("report_id")] string ReportId,
    [property: JsonPropertyName("byte_length")] int ByteLength);

internal sealed record LampArrayAttributes(
    [property: JsonPropertyName("lamp_count")] int LampCount,
    [property: JsonPropertyName("bbox_width_um")] long BboxWidthUm,
    [property: JsonPropertyName("bbox_height_um")] long BboxHeightUm,
    [property: JsonPropertyName("bbox_depth_um")] long BboxDepthUm,
    [property: JsonPropertyName("lamp_array_kind")] int LampArrayKind,
    [property: JsonPropertyName("min_update_interval_us")] long MinUpdateIntervalUs);

internal sealed record LampArrayControlState(
    [property: JsonPropertyName("autonomous_mode")] bool AutonomousMode);

internal sealed record LampDescriptor(
    [property: JsonPropertyName("lamp_id")] int LampId,
    [property: JsonPropertyName("x_um")] long XUm,
    [property: JsonPropertyName("y_um")] long YUm,
    [property: JsonPropertyName("z_um")] long ZUm,
    [property: JsonPropertyName("purposes")] string Purposes,
    [property: JsonPropertyName("update_latency_us")] long UpdateLatencyUs,
    [property: JsonPropertyName("r_levels")] int RLevels,
    [property: JsonPropertyName("g_levels")] int GLevels,
    [property: JsonPropertyName("b_levels")] int BLevels,
    [property: JsonPropertyName("i_levels")] int ILevels,
    [property: JsonPropertyName("is_programmable")] bool IsProgrammable,
    [property: JsonPropertyName("input_binding")] string InputBinding);

internal sealed record LampArraySummaryCounts(
    [property: JsonPropertyName("with_input_binding")] int WithInputBinding,
    [property: JsonPropertyName("by_purpose")] IReadOnlyDictionary<string, int> ByPurpose,
    [property: JsonPropertyName("non_programmable_count")] int NonProgrammableCount);

internal sealed record HidCounts(
    [property: JsonPropertyName("candidates")] int Candidates,
    [property: JsonPropertyName("auxiliary")] int Auxiliary,
    [property: JsonPropertyName("other")] int Other);

internal sealed record ProbeReport(
    [property: JsonPropertyName("driver")] string? Driver,
    [property: JsonPropertyName("found")] bool Found,
    [property: JsonPropertyName("led_capability")] string? LedCapability,
    [property: JsonPropertyName("capabilities")] ProbeCapabilities? Capabilities,
    [property: JsonPropertyName("firmware")] ProbeFirmware? Firmware,
    [property: JsonPropertyName("ite_capability_byte")] string? IteCapabilityByte,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("failure")] string? Failure,
    [property: JsonPropertyName("error")] string? Error);

internal sealed record ProbeCapabilities(
    [property: JsonPropertyName("led")] string Led,
    [property: JsonPropertyName("firmware_supported")] bool FirmwareSupported,
    [property: JsonPropertyName("can_read_current")] bool CanReadCurrent,
    [property: JsonPropertyName("can_switch_mode")] bool CanSwitchMode,
    [property: JsonPropertyName("can_write_persist")] bool CanWritePersist);

internal sealed record ProbeFirmware(
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("can_read")] bool CanRead,
    [property: JsonPropertyName("can_write_persist")] bool CanWritePersist,
    [property: JsonPropertyName("active_preset")] string? ActivePreset,
    [property: JsonPropertyName("presets")] IReadOnlyList<ProbePreset> Presets);

internal sealed record ProbePreset(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name);

internal sealed record EcReport(
    [property: JsonPropertyName("address")] string Address,
    [property: JsonPropertyName("readable")] bool Readable,
    [property: JsonPropertyName("capability_byte")] string? CapabilityByte,
    [property: JsonPropertyName("support_bit2")] bool? SupportBit2);

internal sealed record EcLogoReport(
    [property: JsonPropertyName("project_id")] string ProjectId,
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("brightness")] int Brightness,
    [property: JsonPropertyName("effect")] string Effect,
    [property: JsonPropertyName("breathing_color")] int BreathingColor,
    [property: JsonPropertyName("rgb_raw")] string RgbRaw);

internal sealed record DmiReport(
    [property: JsonPropertyName("board_manufacturer")] string? BoardManufacturer,
    [property: JsonPropertyName("board_product")] string? BoardProduct,
    [property: JsonPropertyName("system_manufacturer")] string? SystemManufacturer,
    [property: JsonPropertyName("system_model")] string? SystemModel,
    [property: JsonPropertyName("dmi_board")] string? DmiBoard,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("bios_version")] string? BiosVersion = null);

internal sealed record LayoutReport(
    [property: JsonPropertyName("requested_name")] string RequestedName,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("loaded")] bool Loaded,
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("raw_error")] string? RawError,
    [property: JsonPropertyName("key_count")] int? KeyCount,
    [property: JsonPropertyName("zones")] IReadOnlyList<ZoneReport> Zones,
    [property: JsonPropertyName("coordinates")] CoordinateRange? Coordinates,
    [property: JsonPropertyName("duplicate_indices")] IReadOnlyList<int> DuplicateIndices,
    [property: JsonPropertyName("out_of_range")] IReadOnlyList<string> OutOfRange,
    [property: JsonPropertyName("mapped_key_count")] int MappedKeyCount,
    [property: JsonPropertyName("unmapped_keys")] IReadOnlyList<string> UnmappedKeys,
    [property: JsonPropertyName("hid_offset_candidates")] IReadOnlyDictionary<string, int> HidOffsetCandidates);

internal sealed record ZoneReport(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("name")] string Name);

internal sealed record CoordinateRange(
    [property: JsonPropertyName("x_min")] float XMin,
    [property: JsonPropertyName("x_max")] float XMax,
    [property: JsonPropertyName("y_min")] float YMin,
    [property: JsonPropertyName("y_max")] float YMax);

internal sealed record WhitelistReport(
    [property: JsonPropertyName("configured")] bool Configured,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("entry_count")] int EntryCount,
    [property: JsonPropertyName("matches")] IReadOnlyList<WhitelistMatch> Matches);

internal sealed record WhitelistMatch(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("vid")] string Vid,
    [property: JsonPropertyName("pid")] string Pid,
    [property: JsonPropertyName("usage_page")] string UsagePage,
    [property: JsonPropertyName("interface_number")] int InterfaceNumber,
    [property: JsonPropertyName("dmi_board")] string? DmiBoard,
    [property: JsonPropertyName("profile")] string Profile,
    [property: JsonPropertyName("status")] string Status);

internal sealed record PhysicalParamsReport(
    [property: JsonPropertyName("present")] IReadOnlyList<string> Present,
    [property: JsonPropertyName("missing")] IReadOnlyList<string> Missing,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("hid_offset_candidates")] IReadOnlyDictionary<string, int> HidOffsetCandidates,
    [property: JsonPropertyName("notes")] IReadOnlyList<string> Notes);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DiagReport))]
internal sealed partial class DiagReportJsonContext : JsonSerializerContext;
