using System.Text.Json;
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
        Bindings =
        [
            new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
            new HotkeyBinding { Code = 178, Action = HotkeyAction.BrightnessUp },
        ],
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
            return ReadHotkeysFromElement(document.RootElement, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            log?.Invoke("读取热键配置失败，使用默认值：" + ex.GetType().Name + " " + ex.Message);
            return HotkeyConfig.CreateDefault();
        }
    }

    /// <summary>读取整份状态文档（layoutId/state/hotkeys）；缺失或损坏的节点回退默认值，不抛异常。</summary>
    public static (LightingState State, HotkeyConfig Hotkeys) ReadStateDocument(string path, Action<string>? log = null)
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
            return (ReadStateFromElement(root, log), ReadHotkeysFromElement(root, log));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            log?.Invoke("读取状态配置失败，使用默认值：" + ex.GetType().Name + " " + ex.Message);
            return (DefaultState.Create(), HotkeyConfig.CreateDefault());
        }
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

    public static string SerializeStateDocument(string layoutId, LightingState state, HotkeyConfig? hotkeys)
    {
        var document = new StateDocument
        {
            LayoutId = layoutId,
            State = state,
            Hotkeys = hotkeys ?? HotkeyConfig.CreateDefault(),
        };
        return JsonSerializer.Serialize(document, HostJsonContext.Default.StateDocument);
    }

    public static void WriteHotkeysToStateFile(string path, HotkeyConfig? hotkeys, Action<string>? log = null)
    {
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(hotkeys ?? HotkeyConfig.CreateDefault(), HostJsonContext.Default.HotkeyConfig));
            System.Text.Json.Nodes.JsonObject root;
            if (File.Exists(path))
            {
                var existing = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path));
                root = existing as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            }
            else
            {
                root = new System.Text.Json.Nodes.JsonObject();
            }
            root["hotkeys"] = node;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            log?.Invoke("写入热键配置失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    internal sealed class StateDocument
    {
        public string LayoutId { get; set; } = "";
        public LightingState? State { get; set; }
        public HotkeyConfig? Hotkeys { get; set; }
    }
}
