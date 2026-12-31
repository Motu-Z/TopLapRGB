using System.Net;
using System.Text;
using System.Text.Json;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class EffectPackTests
{
    private static string PackJson(string layers, string uses = "[]", string keyGroups = "null") =>
        $"{{\"format\":\"{EffectPackRules.Format}\",\"schemaVersion\":1,\"meta\":{{\"name\":\"示例包\"}},\"uses\":{uses},\"keyGroups\":{keyGroups},\"layers\":{layers}}}";

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static EffectPackValidationResult RequireValid(string json)
    {
        Assert.True(EffectPackValidator.TryValidate(Utf8(json), out EffectPackValidationResult? result, out string code, out string message),
            $"expected valid, got {code}: {message}");
        return result!;
    }

    [Fact]
    public void Validator_Roundtrip_PreservesLayersKeyGroupsAndUses()
    {
        var pack = new EffectPack
        {
            Format = EffectPackRules.Format,
            SchemaVersion = EffectPackRules.SchemaVersion,
            Meta = new EffectPackMeta { Name = "雾蓝夜色", Author = "测试作者", Description = "演示", Tags = ["冷色", "夜间"] },
            Uses = [],
            KeyGroups =
            [
                new KeyGroup { Id = "kg-wasd", Name = "WASD", KeyIds = ["w", "a", "s", "d"] },
                new KeyGroup { Id = "kg-space", Name = "空格", KeyIds = ["space"] },
            ],
            Layers =
            [
                new LayerState
                {
                    Id = "base",
                    Effect = "static-gradient",
                    Visible = true,
                    Blend = "Normal",
                    Opacity = 1,
                    Params = new Dictionary<string, string> { ["palette"] = "#ff7a1a,#ffd23f,#38d996" },
                },
                new LayerState
                {
                    Id = "top",
                    Effect = "screen-ambient",
                    Visible = true,
                    Blend = "Screen",
                    Opacity = 0.6,
                    Mask = [3, 1, 2],
                    KeyColors = new Dictionary<int, string> { [0] = "#9bc0c9" },
                    Params = new Dictionary<string, string>(),
                },
            ],
        };
        pack.Uses = EffectPackRules.ComputeUses(pack.Layers);
        Assert.Equal(["screen"], pack.Uses);

        byte[] exported = JsonSerializer.SerializeToUtf8Bytes(pack, HostJsonContext.Default.EffectPack);
        Assert.True(EffectPackValidator.TryValidate(exported, out EffectPackValidationResult? result, out string code, out string message),
            $"{code}: {message}");
        Assert.NotNull(result);
        Assert.Empty(result!.Warnings);

        var round = result.Pack;
        Assert.Equal(pack.Meta.Name, round.Meta.Name);
        Assert.Equal(pack.Meta.Author, round.Meta.Author);
        Assert.Equal(pack.Meta.Tags, round.Meta.Tags);
        Assert.Equal(["screen"], round.Uses);
        Assert.Equal(2, round.Layers.Count);
        Assert.Equal("base", round.Layers[0].Id);
        Assert.Equal("static-gradient", round.Layers[0].Effect);
        Assert.Equal("#ff7a1a,#ffd23f,#38d996", round.Layers[0].Params!["palette"]);
        Assert.Equal("top", round.Layers[1].Id);
        Assert.Equal("screen-ambient", round.Layers[1].Effect);
        Assert.Equal("Screen", round.Layers[1].Blend);
        Assert.Equal(0.6, round.Layers[1].Opacity);
        Assert.Equal("1,2,3", string.Join(',', round.Layers[1].Mask!));
        Assert.Equal("#9bc0c9", round.Layers[1].KeyColors![0]);
        Assert.Equal(2, round.KeyGroups!.Count);
        Assert.Equal("WASD", round.KeyGroups[0].Name);
        Assert.Equal(["w", "a", "s", "d"], round.KeyGroups[0].KeyIds);
        Assert.Equal("kg-space", round.KeyGroups[1].Id);
    }

    [Fact]
    public void Validator_RejectsInvalidJson()
    {
        Assert.False(EffectPackValidator.TryValidate(Utf8("{not json"), out _, out string code, out _));
        Assert.Equal("invalid_json", code);
        Assert.False(EffectPackValidator.TryValidate([], out _, out code, out _));
        Assert.Equal("invalid_json", code);
    }

    [Fact]
    public void Validator_RejectsWrongFormat()
    {
        string json = PackJson("[{\"id\":\"a\",\"effect\":\"static-solid\"}]").Replace(EffectPackRules.Format, "other-pack");
        Assert.False(EffectPackValidator.TryValidate(Utf8(json), out _, out string code, out _));
        Assert.Equal("invalid_format", code);
    }

    [Fact]
    public void Validator_RejectsHigherSchemaVersion()
    {
        string json = PackJson("[{\"id\":\"a\",\"effect\":\"static-solid\"}]").Replace("\"schemaVersion\":1", "\"schemaVersion\":9");
        Assert.False(EffectPackValidator.TryValidate(Utf8(json), out _, out string code, out string message));
        Assert.Equal("unsupported_schema", code);
        Assert.Contains("9", message);
    }

    [Fact]
    public void Validator_RejectsOversizedPack()
    {
        string padding = new(' ', EffectPackRules.MaxBytes + 64);
        string json = PackJson("[{\"id\":\"a\",\"effect\":\"static-solid\",\"params\":{\"pad\":\"" + padding + "\"}}]");
        Assert.False(EffectPackValidator.TryValidate(Utf8(json), out _, out string code, out _));
        Assert.Equal("pack_too_large", code);
    }

    [Fact]
    public void Validator_ClampsPaletteToSevenColors()
    {
        const string nine = "#010101,#020202,#030303,#040404,#050505,#060606,#070707,#080808,#090909";
        string json = PackJson("[{\"id\":\"a\",\"effect\":\"static-gradient\",\"params\":{\"palette\":\"" + nine + "\"}}]");
        var result = RequireValid(json);
        string[] colors = result.Pack.Layers[0].Params!["palette"].Split(',');
        Assert.Equal(EffectPackRules.MaxPaletteColors, colors.Length);
        Assert.Equal(["#010101", "#020202", "#030303", "#040404", "#050505", "#060606", "#070707"], colors);
    }

    [Fact]
    public void Validator_SkipsUnknownEffectWithWarning()
    {
        string json = PackJson(
            "[{\"id\":\"ghost\",\"effect\":\"does-not-exist\"},{\"id\":\"ok\",\"effect\":\"static-solid\"}]");
        var result = RequireValid(json);
        Assert.Single(result.Pack.Layers);
        Assert.Equal("ok", result.Pack.Layers[0].Id);
        Assert.Contains(result.Warnings, w => w.Contains("does-not-exist"));
    }

    [Fact]
    public void Validator_AllUnknownEffects_RejectedAsNoValidLayers()
    {
        string json = PackJson("[{\"id\":\"ghost\",\"effect\":\"does-not-exist\"}]");
        Assert.False(EffectPackValidator.TryValidate(Utf8(json), out _, out string code, out _));
        Assert.Equal("no_valid_layers", code);
    }

    [Fact]
    public void Validator_ClampsRiskParametersAndNormalizesFields()
    {
        string json = PackJson(
            "[{\"id\":\"a\",\"effect\":\"breathing\",\"visible\":true,\"blend\":\"add\",\"opacity\":3.5,\"lumaKey\":true," +
            "\"params\":{\"speed\":\"9.0\",\"color\":\"#abc\",\"unknownKey\":\"x\"},\"mask\":[5,5,-1,2]}," +
            "{\"id\":\"b\",\"effect\":\"static-gradient\",\"params\":{\"direction\":\"999\"}}]");
        var result = RequireValid(json);
        var layer = result.Pack.Layers[0];
        Assert.Equal("Add", layer.Blend);
        Assert.Equal(1.0, layer.Opacity);
        Assert.True(layer.Visible);
        Assert.True(layer.LumaKey);
        Assert.Equal("2", layer.Params!["speed"]);
        Assert.Equal("#aabbcc", layer.Params!["color"]);
        Assert.False(layer.Params!.ContainsKey("unknownKey"));
        Assert.Equal("2,5", string.Join(',', layer.Mask!));
        Assert.Equal(360.0, double.Parse(result.Pack.Layers[1].Params!["direction"], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Validator_FixesUsesMismatchWithWarning()
    {
        string json = PackJson(
            "[{\"id\":\"a\",\"effect\":\"audio-viz\"},{\"id\":\"b\",\"effect\":\"reactive-key\"}]",
            uses: "[\"screen\"]");
        var result = RequireValid(json);
        Assert.Equal(["audio", "reactive"], result.Pack.Uses);
        Assert.Contains(result.Warnings, w => w.Contains("uses"));
    }

    [Fact]
    public async Task Server_PacksValidate_ValidPackReturnsNormalizedPayload()
    {
        await using var server = CreateServer();
        await server.StartAsync();
        using var http = new HttpClient();
        string json = PackJson(
            "[{\"id\":\"a\",\"effect\":\"static-gradient\",\"params\":{\"palette\":\"#111111,#222222,#333333,#444444,#555555,#666666,#777777,#888888\"}}]");

        using var resp = await PostPackAsync(http, server.Url, "test-token", json);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var pack = doc.RootElement.GetProperty("pack");
        Assert.Equal(EffectPackRules.Format, pack.GetProperty("format").GetString());
        var layers = pack.GetProperty("layers");
        Assert.Equal(1, layers.GetArrayLength());
        string palette = layers[0].GetProperty("params").GetProperty("palette").GetString()!;
        Assert.Equal(7, palette.Split(',').Length);
        Assert.Equal(0, doc.RootElement.GetProperty("warnings").GetArrayLength());
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_PacksValidate_ErrorsAndAuth()
    {
        await using var server = CreateServer();
        await server.StartAsync();
        using var http = new HttpClient();

        using (var unauth = await PostPackAsync(http, server.Url, "wrong-token", PackJson("[{\"id\":\"a\",\"effect\":\"static-solid\"}]")))
            Assert.Equal(HttpStatusCode.Forbidden, unauth.StatusCode);

        using (var bad = await PostPackAsync(http, server.Url, "test-token", "{oops"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            using var doc = JsonDocument.Parse(await bad.Content.ReadAsStringAsync());
            Assert.Equal("invalid_json", doc.RootElement.GetProperty("error").GetString());
        }

        using (var unknown = await PostPackAsync(http, server.Url, "test-token", PackJson("[{\"id\":\"a\",\"effect\":\"nope\"}]")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            using var doc = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
            Assert.Equal("no_valid_layers", doc.RootElement.GetProperty("error").GetString());
        }

        string huge = PackJson("[{\"id\":\"a\",\"effect\":\"static-solid\",\"note\":\"" + new string('x', EffectPackRules.MaxBytes + 64) + "\"}]");
        using (var big = await PostPackAsync(http, server.Url, "test-token", huge))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
            using var doc = JsonDocument.Parse(await big.Content.ReadAsStringAsync());
            Assert.Equal("pack_too_large", doc.RootElement.GetProperty("error").GetString());
        }
        await server.StopAsync();
    }

    private static TopLapRgbServer CreateServer() => new(new TopLapRgbServerOptions
    {
        State = new LightingStateDocument { Global = new GlobalLightingState(), Devices = new Dictionary<string, DeviceLightingState>() },
        Token = "test-token",
        ServeEmbeddedUi = false,
    });

    private static async Task<HttpResponseMessage> PostPackAsync(HttpClient http, string baseUrl, string? token, string body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/packs/validate")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (token != null) req.Headers.TryAddWithoutValidation("X-Token", token);
        return await http.SendAsync(req);
    }
}
