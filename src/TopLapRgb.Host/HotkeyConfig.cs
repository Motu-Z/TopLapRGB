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
    PeekSystemRule,
    ToggleSystemRule,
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
    public const int DefaultSystemPeekSeconds = 3;
    public const double DefaultSystemPeekDim = 0.15;

    public bool Enabled { get; set; } = true;
    public int BrightnessStepPercent { get; set; } = DefaultBrightnessStepPercent;
    /// <summary>系统状态速览热键点按后的保持秒数。</summary>
    public int SystemPeekSeconds { get; set; } = DefaultSystemPeekSeconds;
    /// <summary>速览内容：battery / cpu / memory / dashboard。</summary>
    public string SystemPeekContent { get; set; } = "battery";
    /// <summary>速览背景压暗度 0..1。</summary>
    public double SystemPeekDim { get; set; } = DefaultSystemPeekDim;
    public List<HotkeyBinding>? Bindings { get; set; } = new();
    public List<GlobalHotkeyBinding>? GlobalBindings { get; set; } = new();

    public static string NormalizePeekContent(string? value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        return v is "battery" or "cpu" or "memory" or "dashboard" ? v : "battery";
    }

    public static HotkeyConfig CreateDefault() => new()
    {
        Enabled = true,
        BrightnessStepPercent = DefaultBrightnessStepPercent,
        SystemPeekSeconds = DefaultSystemPeekSeconds,
        SystemPeekContent = "battery",
        SystemPeekDim = DefaultSystemPeekDim,
        Bindings = [],
        GlobalBindings = [],
    };

    /// <summary>步长限定 1..100；ACPI 绑定仅亮度与恢复动作并按 code 去重，全局绑定仅开关/切灯效/恢复类动作、修饰键 1..15、虚拟键 1..254 并按组合去重；非法项丢弃。</summary>
    public HotkeyConfig Normalize()
    {
        int step = BrightnessStepPercent is >= 1 and <= 100 ? BrightnessStepPercent : DefaultBrightnessStepPercent;
        int peekSeconds = SystemPeekSeconds is >= 1 and <= 60 ? SystemPeekSeconds : DefaultSystemPeekSeconds;
        double peekDim = double.IsFinite(SystemPeekDim) ? Math.Clamp(SystemPeekDim, 0.0, 1.0) : DefaultSystemPeekDim;
        string peekContent = NormalizePeekContent(SystemPeekContent);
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
                or HotkeyAction.RestoreSoftware or HotkeyAction.RestoreAndNextEffect
                or HotkeyAction.PeekSystemRule or HotkeyAction.ToggleSystemRule)) continue;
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
            SystemPeekSeconds = peekSeconds,
            SystemPeekContent = peekContent,
            SystemPeekDim = peekDim,
            Bindings = bindings,
            GlobalBindings = globalBindings,
        };
    }
}

/// <summary>旧状态迁移时按设备真实能力决定默认控制源。</summary>
public enum LegacyDeviceKind
{
    Software,
    Firmware,
    Native,
}

public static class HotkeyConfigJson
{
    public const int CurrentVersion = 2;

    private const string DefaultDeviceKey = "default";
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

    /// <summary>读取整份状态文档（v2 global + 全部 devices）；旧版本状态回退默认，单项损坏回退默认，不抛异常。</summary>
    public static LightingStateDocument ReadStateDocument(string path, Action<string>? log = null, IReadOnlyList<string>? attachedDeviceKeys = null,
        IReadOnlyDictionary<string, LegacyDeviceKind>? deviceKinds = null)
    {
        var fallback = CreateDefaultDocument(attachedDeviceKeys);
        try
        {
            if (!File.Exists(path))
            {
                log?.Invoke("未找到状态配置，使用默认值");
                return fallback;
            }
            string json = File.ReadAllText(path);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                log?.Invoke("状态配置无效，使用默认值");
                return fallback;
            }
            int version = root.TryGetProperty("version", out var versionEl)
                && versionEl.ValueKind == JsonValueKind.Number
                && versionEl.TryGetInt32(out int parsedVersion)
                    ? parsedVersion
                    : 1;
            if (version < CurrentVersion)
            {
                log?.Invoke($"状态配置版本 {version} 过旧，使用默认值");
                return fallback;
            }
            return ReadV2Document(root, log, attachedDeviceKeys, deviceKinds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            log?.Invoke("读取状态配置失败，使用默认值：" + ex.GetType().Name + " " + ex.Message);
            return fallback;
        }
    }

    private static LightingStateDocument CreateDefaultDocument(IReadOnlyList<string>? attachedDeviceKeys)
    {
        var doc = new LightingStateDocument();
        if (attachedDeviceKeys is { Count: > 0 })
            doc.Devices[attachedDeviceKeys[0]] = CreateDefaultDevice();
        return doc;
    }

    private static DeviceLightingState CreateDefaultDevice() => new()
    {
        Alias = null,
        Enabled = true,
        LayoutId = "",
        SyncMode = "independent",
        CoordRect = new CoordRect(),
        ZIndex = 0,
        Brightness = 1,
        Layers = CloneLayers(DefaultState.Create().Layers),
    };

    private static LightingStateDocument ReadV2Document(JsonElement root, Action<string>? log, IReadOnlyList<string>? attachedDeviceKeys,
        IReadOnlyDictionary<string, LegacyDeviceKind>? deviceKinds)
    {
        var doc = new LightingStateDocument();
        bool legacyFormat = false;
        string? legacyRunMode = null;
        int? legacyTargetFps = null;
        if (root.TryGetProperty("global", out var global) && global.ValueKind == JsonValueKind.Object)
        {
            legacyFormat = !global.TryGetProperty("lifecycle", out _);
            if (legacyFormat)
            {
                if (global.TryGetProperty("runMode", out var runModeEl) && runModeEl.ValueKind == JsonValueKind.String)
                    legacyRunMode = runModeEl.GetString();
                if (global.TryGetProperty("targetFps", out var fpsEl) && fpsEl.ValueKind == JsonValueKind.Number
                    && fpsEl.TryGetInt32(out int legacyFps))
                    legacyTargetFps = Math.Clamp(legacyFps <= 0 ? 15 : legacyFps, 1, 60);
            }
            try
            {
                var g = global.Deserialize(HostJsonContext.Default.GlobalStateDocument);
                if (g != null) doc.Global = g.ToState();
                else log?.Invoke("全局状态无效，使用默认值");
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                log?.Invoke("全局状态无效，使用默认值：" + ex.Message);
            }
        }
        else
        {
            log?.Invoke("全局状态缺失，使用默认值");
        }

        if (root.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in devices.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                try
                {
                    var state = prop.Value.Deserialize(HostJsonContext.Default.DeviceLightingState);
                    if (state == null) continue;
                    // 旧状态用 None 表示“不随空闲熄灯”，等价于新模型的超时=从不。
                    if (state.IdleOverride is { } legacyOverride
                        && prop.Value.TryGetProperty("idleOverride", out var overrideEl)
                        && overrideEl.ValueKind == JsonValueKind.Object
                        && overrideEl.TryGetProperty("behavior", out var legacyBehaviorEl)
                        && legacyBehaviorEl.ValueKind == JsonValueKind.String
                        && string.Equals(legacyBehaviorEl.GetString(), "None", StringComparison.OrdinalIgnoreCase))
                        legacyOverride.TimeoutSeconds = 0;
                    LightingStateNormalizer.NormalizeDevice(state);
                    doc.Devices[prop.Name] = state;
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                {
                    log?.Invoke($"设备状态 {prop.Name} 无效，已跳过：" + ex.Message);
                }
            }
        }
        else
        {
            log?.Invoke("设备状态缺失，使用默认值");
        }

        ClaimDefaultDevice(doc, attachedDeviceKeys, log);
        if (legacyFormat)
        {
            if (string.Equals(legacyRunMode, "Idle", StringComparison.Ordinal))
                doc.Global.Lifecycle = AppLifecycle.Idle;
            foreach (var (key, state) in doc.Devices)
            {
                if (string.Equals(legacyRunMode, "FirmwareNative", StringComparison.Ordinal))
                {
                    state.ControlSource = deviceKinds != null && deviceKinds.TryGetValue(key, out var kind)
                        ? kind switch
                        {
                            LegacyDeviceKind.Native => DeviceControlSource.Native,
                            LegacyDeviceKind.Firmware => DeviceControlSource.Firmware,
                            _ => DeviceControlSource.Software,
                        }
                        : DeviceControlSource.Software;
                }
                if (legacyTargetFps is { } fps) state.TargetFps = fps;
            }
        }
        return doc;
    }

    /// <summary>未挂载硬件时暂存的 devices["default"] 由首个接入设备认领并移除；缺失的接入设备补默认条目。</summary>
    private static void ClaimDefaultDevice(LightingStateDocument doc, IReadOnlyList<string>? attachedDeviceKeys, Action<string>? log)
    {
        if (attachedDeviceKeys is not { Count: > 0 }) return;
        string first = attachedDeviceKeys[0];
        if (!doc.Devices.ContainsKey(first))
        {
            if (doc.Devices.TryGetValue(DefaultDeviceKey, out var template))
            {
                doc.Devices[first] = CloneDevice(template);
                log?.Invoke($"默认设备配置已由 {first} 认领");
            }
            else
            {
                doc.Devices[first] = CreateDefaultDevice();
            }
        }
        if (!string.Equals(first, DefaultDeviceKey)) doc.Devices.Remove(DefaultDeviceKey);
        for (int i = 1; i < attachedDeviceKeys.Count; i++)
        {
            string key = attachedDeviceKeys[i];
            if (!string.IsNullOrWhiteSpace(key)) doc.Devices.TryAdd(key, CreateDefaultDevice());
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

    public static string SerializeStateDocument(LightingStateDocument document, HotkeyConfig? hotkeys)
    {
        var devices = new Dictionary<string, DeviceLightingState>(StringComparer.Ordinal);
        foreach (var (key, state) in document.Devices)
        {
            if (string.IsNullOrWhiteSpace(key) || state == null) continue;
            devices[key] = CloneDevice(state);
        }
        var global = GlobalStateDocument.From(document.Global, hotkeys ?? HotkeyConfig.CreateDefault());
        var v2 = new StateDocumentV2
        {
            Version = CurrentVersion,
            Global = global,
            Devices = devices,
        };
        return JsonSerializer.Serialize(v2, HostJsonContext.Default.StateDocumentV2);
    }

    public static void WriteStateFile(string path, LightingStateDocument document, HotkeyConfig? hotkeys)
    {
        WriteAtomicText(path, SerializeStateDocument(document, hotkeys));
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
                var doc = ReadStateDocument(path, log);
                WriteStateFile(path, doc, config);
                return;
            }
            WriteStateFile(path, CreateDefaultDocument(new[] { DefaultDeviceKey }), config);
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

    internal static string NormalizeSyncMode(string? mode)
    {
        string value = mode?.Trim() ?? "";
        if (string.Equals(value, "linked", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "follow", StringComparison.OrdinalIgnoreCase)) return "linked";
        if (string.Equals(value, "canvas", StringComparison.OrdinalIgnoreCase)) return "canvas";
        return "independent";
    }

    internal static List<LayerState> CloneLayers(List<LayerState>? layers) =>
        (layers ?? []).Where(l => l != null).Select(l => new LayerState
        {
            Id = l.Id ?? "",
            Effect = l.Effect ?? "",
            Visible = l.Visible,
            Blend = l.Blend ?? "Normal",
            Opacity = l.Opacity,
            LumaKey = l.LumaKey,
            Params = l.Params == null ? null : new Dictionary<string, string>(l.Params),
            Mask = l.Mask == null ? null : (int[])l.Mask.Clone(),
            KeyColors = l.KeyColors == null ? null : new Dictionary<int, string>(l.KeyColors),
        }).ToList();

    internal static DeviceLightingState CloneDevice(DeviceLightingState s) => new()
    {
        Alias = string.IsNullOrWhiteSpace(s.Alias) ? null : s.Alias.Trim(),
        Enabled = s.Enabled,
        LayoutId = s.LayoutId ?? "",
        SyncMode = NormalizeSyncMode(s.SyncMode),
        CoordRect = s.CoordRect is { } r ? new CoordRect(r.X, r.Y, r.W, r.H) : new CoordRect(),
        ZIndex = s.ZIndex,
        Brightness = Math.Clamp(s.Brightness, 0, 1),
        ControlSource = s.ControlSource,
        TargetFps = s.TargetFps,
        IdleOverride = s.IdleOverride is { } idle ? new DeviceIdleOverride
        {
            TimeoutSeconds = idle.TimeoutSeconds,
            Behavior = idle.Behavior,
            IdleFadeSeconds = idle.IdleFadeSeconds,
            WakeFadeSeconds = idle.WakeFadeSeconds,
            IdleEcoMaxFps = idle.IdleEcoMaxFps,
            IdleEcoBrightnessCap = idle.IdleEcoBrightnessCap,
            IdleEcoSpeedScale = idle.IdleEcoSpeedScale,
        } : null,
        Layers = CloneLayers(s.Layers),
    };

    internal static GlobalLightingState CloneGlobal(GlobalLightingState g) => new()
    {
        Lifecycle = g.Lifecycle,
        UseGlobalInput = g.UseGlobalInput,
        IdleTimeoutSeconds = g.IdleTimeoutSeconds,
        IdleFadeSeconds = g.IdleFadeSeconds,
        WakeFadeSeconds = g.WakeFadeSeconds,
        IdleAction = g.IdleAction,
        IdleEcoMaxFps = g.IdleEcoMaxFps,
        IdleEcoBrightnessCap = g.IdleEcoBrightnessCap,
        IdleEcoSpeedScale = g.IdleEcoSpeedScale,
        DcPolicy = g.DcPolicy,
        DcMaxFps = g.DcMaxFps,
        DcBrightnessCap = g.DcBrightnessCap,
        DcSpeedScale = g.DcSpeedScale,
        OpenInAppWindow = g.OpenInAppWindow,
        PreferredPort = g.PreferredPort,
        LastUsedPort = g.LastUsedPort,
        MasterBrightness = g.MasterBrightness,
        PrimaryDeviceKey = string.IsNullOrWhiteSpace(g.PrimaryDeviceKey) ? null : g.PrimaryDeviceKey,
        SyncCanvasAspect = g.SyncCanvasAspect,
        ScreenBackendPref = g.ScreenBackendPref,
        LogLevel = g.LogLevel,
        Screen = g.Screen?.Clone() ?? new ScreenSettings(),
        Window = CloneWindowPlacement(g.Window),
        KeyGroups = KeyGroupRules.Clone(g.KeyGroups),
        SystemRules = SystemRuleNormalizer.Clone(g.SystemRules),
    };

    internal static WindowPlacementState? CloneWindowPlacement(WindowPlacementState? p) => p == null ? null : new WindowPlacementState
    {
        X = p.X,
        Y = p.Y,
        Width = p.Width,
        Height = p.Height,
        Maximized = p.Maximized,
    };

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
        public Dictionary<string, DeviceLightingState> Devices { get; set; } = new();
    }

    internal sealed class GlobalStateDocument
    {
        public AppLifecycle Lifecycle { get; set; } = AppLifecycle.Active;
        public double GlobalSpeedScale { get; set; } = 1;
        public bool UseGlobalInput { get; set; } = true;
        public int IdleTimeoutSeconds { get; set; }
        public int IdleFadeSeconds { get; set; } = 2;
        public int WakeFadeSeconds { get; set; } = 2;
        public string IdleAction { get; set; } = LightingOptions.IdleActionEco;
        public int IdleEcoMaxFps { get; set; } = 8;
        public double IdleEcoBrightnessCap { get; set; } = 0.30;
        public double IdleEcoSpeedScale { get; set; } = 0.8;
        public DcPolicy DcPolicy { get; set; } = DcPolicy.PowerSave;
        public int DcMaxFps { get; set; } = 8;
        public double DcBrightnessCap { get; set; } = 0.30;
        public double DcSpeedScale { get; set; } = 0.8;
        public bool OpenInAppWindow { get; set; } = true;
        public int PreferredPort { get; set; }
        public int LastUsedPort { get; set; }
        public int MasterBrightness { get; set; } = 100;
        public string? PrimaryDeviceKey { get; set; }
        public double SyncCanvasAspect { get; set; } = 16.0 / 9.0;
        public string ScreenBackendPref { get; set; } = LightingOptions.ScreenBackendAuto;
        public string LogLevel { get; set; } = LightingOptions.LogLevelInfo;
        public ScreenStateDocument Screen { get; set; } = new();
        public WindowPlacementState? Window { get; set; }
        public List<KeyGroup> KeyGroups { get; set; } = new();
        public List<SystemRule> SystemRules { get; set; } = new();
        public HotkeyConfig? Hotkeys { get; set; }

        public static GlobalStateDocument From(GlobalLightingState g, HotkeyConfig hotkeys) => new()
        {
            Lifecycle = g.Lifecycle,
            GlobalSpeedScale = g.GlobalSpeedScale,
            UseGlobalInput = g.UseGlobalInput,
            IdleTimeoutSeconds = g.IdleTimeoutSeconds,
            IdleFadeSeconds = g.IdleFadeSeconds,
            WakeFadeSeconds = g.WakeFadeSeconds,
            IdleAction = g.IdleAction,
            IdleEcoMaxFps = g.IdleEcoMaxFps,
            IdleEcoBrightnessCap = g.IdleEcoBrightnessCap,
            IdleEcoSpeedScale = g.IdleEcoSpeedScale,
            DcPolicy = g.DcPolicy,
            DcMaxFps = g.DcMaxFps,
            DcBrightnessCap = g.DcBrightnessCap,
            DcSpeedScale = g.DcSpeedScale,
            OpenInAppWindow = g.OpenInAppWindow,
            PreferredPort = g.PreferredPort,
            LastUsedPort = g.LastUsedPort,
            MasterBrightness = g.MasterBrightness,
            PrimaryDeviceKey = g.PrimaryDeviceKey,
            SyncCanvasAspect = g.SyncCanvasAspect,
            ScreenBackendPref = g.ScreenBackendPref,
            LogLevel = g.LogLevel,
            Screen = CloneScreenState(g.Screen),
            Window = CloneWindowPlacement(g.Window),
            KeyGroups = KeyGroupRules.Clone(g.KeyGroups),
            SystemRules = SystemRuleNormalizer.Clone(g.SystemRules),
            Hotkeys = hotkeys,
        };

        public GlobalLightingState ToState() => new()
        {
            Lifecycle = Lifecycle,
            GlobalSpeedScale = GlobalSpeedScale,
            UseGlobalInput = UseGlobalInput,
            IdleTimeoutSeconds = IdleTimeoutSeconds,
            IdleFadeSeconds = IdleFadeSeconds,
            WakeFadeSeconds = WakeFadeSeconds,
            IdleAction = IdleAction,
            IdleEcoMaxFps = IdleEcoMaxFps,
            IdleEcoBrightnessCap = IdleEcoBrightnessCap,
            IdleEcoSpeedScale = IdleEcoSpeedScale,
            DcPolicy = DcPolicy,
            DcMaxFps = DcMaxFps,
            DcBrightnessCap = DcBrightnessCap,
            DcSpeedScale = DcSpeedScale,
            OpenInAppWindow = OpenInAppWindow,
            PreferredPort = PreferredPort,
            LastUsedPort = LastUsedPort,
            MasterBrightness = MasterBrightness,
            PrimaryDeviceKey = PrimaryDeviceKey,
            SyncCanvasAspect = SyncCanvasAspect,
            ScreenBackendPref = ScreenBackendPref,
            LogLevel = LogLevel,
            Screen = new ScreenSettings
            {
                Mode = Screen?.Mode ?? LightingOptions.ScreenModeFullscreen,
                DisplayId = Screen?.DisplayId,
                Roi = Screen?.Roi?.Clone(),
                WindowHandle = Screen?.WindowHandle,
                WindowTitle = Screen?.WindowTitle,
            },
            Window = CloneWindowPlacement(Window),
            KeyGroups = KeyGroupRules.Clone(KeyGroups),
            SystemRules = SystemRuleNormalizer.Clone(SystemRules),
        };
    }

    internal sealed class ScreenStateDocument
    {
        public string Mode { get; set; } = LightingOptions.ScreenModeFullscreen;
        public string? DisplayId { get; set; }
        public ScreenRoi? Roi { get; set; }
        public long? WindowHandle { get; set; }
        public string? WindowTitle { get; set; }
    }

    private static ScreenStateDocument CloneScreenState(ScreenSettings? screen) => new()
    {
        Mode = screen?.Mode ?? LightingOptions.ScreenModeFullscreen,
        DisplayId = screen?.DisplayId,
        Roi = screen?.Roi?.Clone(),
        WindowHandle = screen?.WindowHandle,
        WindowTitle = screen?.WindowTitle,
    };
}
