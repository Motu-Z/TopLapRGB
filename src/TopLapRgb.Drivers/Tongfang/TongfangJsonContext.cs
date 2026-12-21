using System.Text.Json.Serialization;

namespace TopLapRgb.Drivers.Tongfang;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(MarkerSnapshot))]
[JsonSerializable(typeof(TongfangRestoreMarkerStore.StoredSnapshot))]
[JsonSerializable(typeof(TongfangRestoreMarkerStore.LegacyPayload))]
internal sealed partial class TongfangJsonContext : JsonSerializerContext;
