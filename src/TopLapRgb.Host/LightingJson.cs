using System.Text.Json;
using System.Text.Json.Serialization;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>Host 统一 JSON 选项：camelCase、忽略大小写、5 个枚举转换器（顺序固定）。</summary>
public static class LightingJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new JsonStringEnumConverter<HwCapability>(),
            new JsonStringEnumConverter<RunMode>(),
            new JsonStringEnumConverter<PowerEnv>(),
            new JsonStringEnumConverter<DcPolicy>(),
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
        },
    };
}
