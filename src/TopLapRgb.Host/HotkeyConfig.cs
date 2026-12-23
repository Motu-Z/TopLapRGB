using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

public enum HotkeyAction
{
    BrightnessDown,
    BrightnessUp,
    ToggleLighting,
    NextEffect,
    RestoreSoftware,
    RestoreAndNextEffect,
}

public sealed class HotkeyBinding
{
    public int Code { get; set; }
    public HotkeyAction Action { get; set; }
}

public sealed class GlobalHotkeyBinding
{
    public int Modifiers { get; set; }
    public int VirtualKey { get; set; }
    public HotkeyAction Action { get; set; }
}

public sealed class HotkeyConfig
{
    public const int DefaultBrightnessStepPercent = 25;

    public bool Enabled { get; set; } = true;
    public int BrightnessStepPercent { get; set; } = DefaultBrightnessStepPercent;
    public List<HotkeyBinding>? Bindings { get; set; } = new();
    public List<GlobalHotkeyBinding>? GlobalBindings { get; set; } = new();

    public static HotkeyConfig CreateDefault() => new()
    {
        Enabled = true,
        BrightnessStepPercent = DefaultBrightnessStepPercent,
        Bindings = [],
        GlobalBindings = [],
    };

    /// <summary>步长限定 1..100；ACPI 绑定仅亮度与恢复动作并按 code 去重，全局绑定仅开关/切灯效/恢复类动作、修饰键 1..15、虚拟键 1..254 并按组合去重；非法项丢弃。</summary>
    public HotkeyConfig Normalize()
    {
        int step = BrightnessStepPercent is >= 1 and <= 100 ? BrightnessStepPercent : DefaultBrightnessStepPercent;
        var seen = new HashSet<int>();
        var bindings = new List<HotkeyBinding>();
        foreach (var binding in Bindings ?? [])
        {
            if (binding is null) continue;
            if (binding.Code < 0 || binding.Code > ushort.MaxValue) continue;
            if (binding.Action is not (HotkeyAction.BrightnessDown or HotkeyAction.BrightnessUp
                or HotkeyAction.RestoreSoftware or HotkeyAction.RestoreAndNextEffect)) continue;
            if (!seen.Add(binding.Code)) continue;
            bindings.Add(new HotkeyBinding { Code = binding.Code, Action = binding.Action });
        }
        var seenGlobal = new HashSet<(int Modifiers, int VirtualKey)>();
        var globalBindings = new List<GlobalHotkeyBinding>();
        foreach (var binding in GlobalBindings ?? [])
        {
            if (binding is null) continue;
            // 修饰键位掩码 MOD_ALT|MOD_CONTROL|MOD_SHIFT|MOD_WIN，禁止 0（单键全局热键易误劫持）。
            if (binding.Modifiers is < 1 or > 15) continue;
            if (binding.VirtualKey is < 1 or > 254) continue;
            if (binding.Action is not (HotkeyAction.ToggleLighting or HotkeyAction.NextEffect
                or HotkeyAction.RestoreSoftware or HotkeyAction.RestoreAndNextEffect)) continue;
            if (!seenGlobal.Add((binding.Modifiers, binding.VirtualKey))) continue;
            globalBindings.Add(new GlobalHotkeyBinding
            {
                Modifiers = binding.Modifiers,
                VirtualKey = binding.VirtualKey,
                Action = binding.Action,
            });
        }
        return new HotkeyConfig
        {
            Enabled = Enabled,
            BrightnessStepPercent = step,
            Bindings = bindings,
            GlobalBindings = globalBindings,
        };
    }
}

public static class HotkeyConfigJson
{
    public const int CurrentVersion = 2;

    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    /// <summary>从状态文件读取 hotkeys 节点；缺失或损坏回退默认，不抛异常。</summary>
    public static HotkeyConfig ReadFromStateFile(string path, Action<string>? log = null)
    {
        try
        {
            if (!File.Exists(path))
            {
                log?.Invoke("未找到热键配置，使用默认值");
                return HotkeyConfig.CreateDefault();
            }
            string json = File.ReadAllText(path);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("global", out var global)
                && global.ValueKind == JsonValueKind.Object
                && global.TryGetProperty("hotkeys", out var node))
                return ParseOrDefault(node, log);
            return ReadHotkeysFromElement(root, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            log?.Invoke("读取热键配置失败，使用默认值：" + ex.GetType().Name + " " + ex.Message);
            return HotkeyConfig.CreateDefault();
        }
    }

    /// <summary>读取整份状态文档（v2 global/devices 或 v1 state/hotkeys 迁移）；缺失或损坏的节点回退默认值，不抛异常。</summary>
    public static (LightingState State, HotkeyConfig Hotkeys) ReadStateDocument(string path, Action<string>? log = null, string? preferredDeviceKey = null)
    {
        try
        {
            if (!File.Exists(path))
            {
                log?.Invoke("未找到状态配置，使用默认值");
                return (DefaultState.Create(), HotkeyConfig.CreateDefault());
            }
            string json = File.ReadAllText(path);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                log?.Invoke("状态配置无效，使用默认值");
                return (DefaultState.Create(), HotkeyConfig.CreateDefault());
            }
            int version = root.TryGetProperty("version", out var versionEl)
                && versionEl.ValueKind == JsonValueKind.Number
                && versionEl.TryGetInt32(out int parsedVersion)
                    ? parsedVersion
                    : 1;
            if (version >= CurrentVersion)
            {
                var result = ReadV2Document(root, preferredDeviceKey, log);
                return (result.State, result.Hotkeys.Normalize());
            }
            return (ReadStateFromElement(root, log), ReadHotkeysFromElement(root, log).Normalize());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            log?.Invoke("读取状态配置失败，使用默认值：" + ex.GetType().Name + " " + ex.Message);
            return (DefaultState.Create(), HotkeyConfig.CreateDefault());
        }
    }

    private static (LightingState State, HotkeyConfig Hotkeys) ReadV2Document(JsonElement root, string? preferredDeviceKey, Action<string>? log)
    {
        var state = DefaultState.Create();
        var hotkeys = HotkeyConfig.CreateDefault();
        if (root.TryGetProperty("global", out var global) && global.ValueKind == JsonValueKind.Object)
        {
            try
            {
                var g = global.Deserialize(HostJsonContext.Default.GlobalStateDocument);
                if (g != null)
                {
                    state.RunMode = g.RunMode;
                    state.Brightness = g.Brightness;
                    state.TargetFps = g.TargetFps;
                    state.GlobalSpeedScale = g.GlobalSpeedScale;
                    state.UseGlobalInput = g.UseGlobalInput;
                    state.IdleTimeoutSeconds = g.IdleTimeoutSeconds;
                    state.DcPolicy = g.DcPolicy;
                    state.DcMaxFps = g.DcMaxFps;
                    state.DcBrightnessCap = g.DcBrightnessCap;
                    state.DcSpeedScale = g.DcSpeedScale;
                    state.OpenInAppWindow = g.OpenInAppWindow;
                    state.PreferredPort = g.PreferredPort;
                    state.LastUsedPort = g.LastUsedPort;
                }
                else
                {
                    log?.Invoke("全局状态无效，使用默认值");
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                log?.Invoke("全局状态无效，使用默认值：" + ex.Message);
            }
            if (global.TryGetProperty("hotkeys", out var hkNode))
            {
                hotkeys = ParseOrDefault(hkNode, log);
            }
            else
            {
                log?.Invoke("热键配置缺失，使用默认值");
            }
        }
        else
        {
            log?.Invoke("全局状态缺失，使用默认值");
        }

        if (root.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Object)
        {
            JsonElement? selected = null;
            if (!string.IsNullOrEmpty(preferredDeviceKey)
                && devices.TryGetProperty(preferredDeviceKey, out var preferred)
                && preferred.ValueKind == JsonValueKind.Object)
            {
                selected = preferred;
            }
            else if (devices.TryGetProperty("default", out var fallback) && fallback.ValueKind == JsonValueKind.Object)
            {
                selected = fallback;
            }
            else
            {
                foreach (var prop in devices.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    selected = prop.Value;
                    break;
                }
            }
            if (selected is { } deviceNode)
            {
                try
                {
                    var device = deviceNode.Deserialize(HostJsonContext.Default.DeviceStateDocument);
                    if (device?.Layers != null)
                    {
                        state.Layers = device.Layers.Where(l => l != null).ToList();
                    }
                    else
                    {
                        log?.Invoke("设备灯效状态缺失，使用默认值");
                    }
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                {
                    log?.Invoke("设备灯效状态无效，使用默认值：" + ex.Message);
                }
            }
            else
            {
                log?.Invoke("设备状态缺失，使用默认值");
            }
        }
        else
        {
            log?.Invoke("设备状态缺失，使用默认值");
        }
        return (state, hotkeys);
    }

    private static LightingState ReadStateFromElement(JsonElement root, Action<string>? log)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("state", out var node))
        {
            log?.Invoke("灯效状态缺失，使用默认值");
            return DefaultState.Create();
        }
        if (node.ValueKind != JsonValueKind.Object)
        {
            log?.Invoke("灯效状态无效，使用默认值");
            return DefaultState.Create();
        }
        try
        {
            var state = node.Deserialize(HostJsonContext.Default.LightingState);
            if (state == null)
            {
                log?.Invoke("灯效状态无效，使用默认值");
                return DefaultState.Create();
            }
            return state;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            log?.Invoke("灯效状态无效，使用默认值：" + ex.Message);
            return DefaultState.Create();
        }
    }

    public static HotkeyConfig ReadHotkeysFromElement(JsonElement root, Action<string>? log = null)
    {
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("global", out var global)
            && global.ValueKind == JsonValueKind.Object
            && global.TryGetProperty("hotkeys", out var v2Node))
            return ParseOrDefault(v2Node, log);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("hotkeys", out var node))
        {
            log?.Invoke("热键配置缺失，使用默认值");
            return HotkeyConfig.CreateDefault();
        }
        return ParseOrDefault(node, log);
    }

    public static HotkeyConfig ParseOrDefault(JsonElement node, Action<string>? log = null)
    {
        try
        {
            var config = node.ValueKind == JsonValueKind.Object ? node.Deserialize(HostJsonContext.Default.HotkeyConfig) : null;
            if (config == null)
            {
                log?.Invoke("热键配置无效，使用默认值");
                return HotkeyConfig.CreateDefault();
            }
            return config.Normalize();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            log?.Invoke("热键配置无效，使用默认值：" + ex.Message);
            return HotkeyConfig.CreateDefault();
        }
    }

    public static string SerializeStateDocument(string layoutId, LightingState state, HotkeyConfig? hotkeys, string? deviceKey = null)
    {
        string key = string.IsNullOrWhiteSpace(deviceKey) ? "default" : deviceKey;
        var document = new StateDocumentV2
        {
            Version = CurrentVersion,
            Global = new GlobalStateDocument
            {
                RunMode = state.RunMode,
                Brightness = state.Brightness,
                TargetFps = state.TargetFps,
                GlobalSpeedScale = state.GlobalSpeedScale,
                UseGlobalInput = state.UseGlobalInput,
                IdleTimeoutSeconds = state.IdleTimeoutSeconds,
                DcPolicy = state.DcPolicy,
                DcMaxFps = state.DcMaxFps,
                DcBrightnessCap = state.DcBrightnessCap,
                DcSpeedScale = state.DcSpeedScale,
                OpenInAppWindow = state.OpenInAppWindow,
                PreferredPort = state.PreferredPort,
                LastUsedPort = state.LastUsedPort,
                Screen = new ScreenStateDocument(),
                Hotkeys = hotkeys ?? HotkeyConfig.CreateDefault(),
            },
            Devices = new Dictionary<string, DeviceStateDocument>(StringComparer.Ordinal)
            {
                [key] = new DeviceStateDocument
                {
                    LayoutId = layoutId,
                    SyncMode = "independent",
                    CoordRect = new RectDocument(),
                    Brightness = state.Brightness,
                    Layers = state.Layers ?? new List<LayerState>(),
                },
            },
        };
        return JsonSerializer.Serialize(document, HostJsonContext.Default.StateDocumentV2);
    }

    public static void WriteStateFile(string path, string layoutId, LightingState state, HotkeyConfig? hotkeys, string? deviceKey = null)
    {
        WriteAtomicText(path, SerializeStateDocument(layoutId, state, hotkeys, deviceKey));
    }

    public static void WriteHotkeysToStateFile(string path, HotkeyConfig? hotkeys, Action<string>? log = null)
    {
        try
        {
            var config = hotkeys ?? HotkeyConfig.CreateDefault();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            if (File.Exists(path))
            {
                string existingText = File.ReadAllText(path);
                JsonObject? root = null;
                try { root = JsonNode.Parse(existingText) as JsonObject; }
                catch (JsonException) { root = null; }
                if (root != null && IsVersion2(root))
                {
                    if (root["global"] is not JsonObject global)
                    {
                        global = new JsonObject();
                        root["global"] = global;
                    }
                    global["hotkeys"] = JsonSerializer.SerializeToNode(config, HostJsonContext.Default.HotkeyConfig);
                    WriteAtomicText(path, root.ToJsonString(IndentedJson));
                    return;
                }
                string? layoutId = TryReadV1LayoutId(existingText);
                var migrated = ReadStateDocument(path);
                WriteStateFile(path, layoutId ?? "", migrated.State, config, "default");
                return;
            }
            WriteStateFile(path, "", DefaultState.Create(), config, "default");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            log?.Invoke("写入热键配置失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static bool IsVersion2(JsonObject root) =>
        root.TryGetPropertyValue("version", out var versionNode)
        && versionNode is JsonValue value
        && value.TryGetValue<int>(out int version)
        && version >= CurrentVersion;

    private static string? TryReadV1LayoutId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("layoutId", out var layout)
                && layout.ValueKind == JsonValueKind.String)
                return layout.GetString();
        }
        catch (JsonException)
        {
        }
        return null;
    }

    internal static void WriteAtomicText(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    internal sealed class StateDocumentV2
    {
        public int Version { get; set; } = CurrentVersion;
        public GlobalStateDocument Global { get; set; } = new();
        public Dictionary<string, DeviceStateDocument> Devices { get; set; } = new();
    }

    internal sealed class GlobalStateDocument
    {
        public RunMode RunMode { get; set; } = RunMode.ActiveSoftware;
        public double Brightness { get; set; } = 1;
        public int TargetFps { get; set; } = 15;
        public double GlobalSpeedScale { get; set; } = 1;
        public bool UseGlobalInput { get; set; } = true;
        public int IdleTimeoutSeconds { get; set; }
        public DcPolicy DcPolicy { get; set; } = DcPolicy.Normal;
        public int DcMaxFps { get; set; } = 15;
        public double DcBrightnessCap { get; set; } = 0.5;
        public double DcSpeedScale { get; set; } = 0.7;
        public bool OpenInAppWindow { get; set; } = true;
        public int PreferredPort { get; set; }
        public int LastUsedPort { get; set; }
        public ScreenStateDocument Screen { get; set; } = new();
        public HotkeyConfig? Hotkeys { get; set; }
    }

    internal sealed class ScreenStateDocument
    {
        public string? DisplayId { get; set; }
        public JsonElement? Roi { get; set; }
    }

    internal sealed class DeviceStateDocument
    {
        public string LayoutId { get; set; } = "";
        public string SyncMode { get; set; } = "independent";
        public RectDocument CoordRect { get; set; } = new();
        public double Brightness { get; set; } = 1;
        public List<LayerState>? Layers { get; set; }
    }

    internal sealed class RectDocument
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float W { get; set; } = 1;
        public float H { get; set; } = 1;
    }
}
