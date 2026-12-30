namespace TopLapRgb.Core;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<DeviceFormFactor>))]
public enum DeviceFormFactor
{
    Keyboard,
    LightBar,
    Logo,
    LampArray,
    Other,
}

/// <summary>跨设备联动归一化矩形，范围 [0..1]。</summary>
public sealed record CoordRect(float X = 0f, float Y = 0f, float W = 1f, float H = 1f);

/// <summary>单个效果的参数能力；未在 effectParams 中列出的效果按默认 rgb/true/true/false 处理。</summary>
public sealed record EffectParamSupport(
    string Color = "rgb",
    bool Speed = true,
    bool Brightness = true,
    bool Direction = false);

/// <summary>其他灯光原厂效果请求：Effect 为稳定英文效果 id，Color 为 #rrggbb（Color=none 时忽略），Speed/Brightness 为 0..1。</summary>
public sealed record NativeEffectRequest(string Effect, string Color, float Speed, float Brightness, bool Enabled)
{
    public static NativeEffectRequest Off { get; } = new("static", "#000000", 0f, 0f, false);
}

/// <summary>可选：其他灯光设备原厂效果直控。实现后 Host 不走逐帧 SubmitFrame，只在状态变化时下发参数；交还 / 退出保持最后下发的效果，不写默认值。</summary>
public interface INativeEffectDevice
{
    bool ApplyNativeEffect(NativeEffectRequest request);
}

/// <summary>
/// 扁平设备能力：主能力/分区数/物理形态与校准、固件、空闲、图层能力。
/// SupportedEffects 为驱动声明的效果白名单（null = 按 MinCap 计算），对外下发时由服务端替换为最终可用列表。
/// NativeEffects 非空表示设备走 INativeEffectDevice 原厂直控，值为稳定效果 ID → 厂商显示名。
/// </summary>
public sealed record DeviceCapabilities(
    HwCapability Primary,
    int ZoneCount,
    DeviceFormFactor FormFactor,
    bool IsBuiltIn = false,
    bool SupportsCalibration = false,
    bool SupportsFirmwareRead = false,
    bool SupportsFirmwarePersist = false,
    bool SupportsIdleControl = false,
    bool SupportsLayers = true,
    bool SupportsMask = false,
    CoordRect? DefaultCoordRect = null,
    string? DefaultName = null,
    string[]? SupportedEffects = null,
    Dictionary<string, EffectParamSupport>? EffectParams = null,
    int? BrightnessSteps = null,
    Dictionary<string, string>? NativeEffects = null,
    int? MaxFps = null)
{
    public static DeviceCapabilities PerKey { get; } = new(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsMask: true);
    public static DeviceCapabilities FourZone { get; } = new(HwCapability.FourZone, 4, DeviceFormFactor.Keyboard, SupportsMask: true);
    public static DeviceCapabilities OneZone { get; } = new(HwCapability.OneZone, 1, DeviceFormFactor.Keyboard, SupportsMask: true);

    public static DeviceCapabilities For(HwCapability primary) => primary switch
    {
        HwCapability.None => new(HwCapability.None, 0, DeviceFormFactor.Other),
        HwCapability.FourZone => FourZone,
        HwCapability.OneZone => OneZone,
        _ => PerKey,
    };
}

/// <summary>可选：弱链路（无线 / 低带宽 HID）帧写入去重策略。容差为 sRGB 通道差 0..255，心跳周期内至少整帧重发一次。</summary>
public interface IFrameWritePolicy
{
    int FrameToleranceRgb { get; }
    int FrameHeartbeatSeconds { get; }
}

/// <summary>通用灯光设备运行时契约。协议帧编码与分区降采样由驱动实现封装。</summary>
public interface ILightingDevice : IDisposable
{
    DeviceKey Key { get; }
    string DriverId { get; }
    bool SoftwareStreaming { get; }
    bool Faulted { get; }
    DeviceCapabilities Capabilities => DeviceCapabilities.PerKey;
    Func<string, bool>? InterfacePathFilter => null;
    bool BeginSoftwareStreaming();
    bool ReenterSoftwareStreaming();
    void StopSoftwareStreaming();
    bool HandBackToFirmware();
    bool HandBackBestEffort() => false;
    bool SubmitFrame(ReadOnlySpan<LinearRgba> frame);
    IFirmwareController? Firmware => null;
    bool SaveStaticFrame(ReadOnlySpan<LinearRgba> frame, bool persist) => false;
    void ApplyKeyOverrides(IReadOnlyDictionary<string, int> overrides) { }
}

/// <summary>可选原始槽位写入接口（用于键位校准 / 未知槽位盲测）。严禁经过硬编码镜像逻辑。</summary>
public interface IRawSlotTestable
{
    int RawFrameSize { get; }
    int RawSlotStride { get; }
    int RawFirstSlotOffset { get; }
    byte? FirmwareVersion => null;
    bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame);
    IReadOnlyDictionary<string, int> GetReferenceKeyMap();
    IReadOnlySet<int> GetReferenceMirrorOffsets();
    IReadOnlyDictionary<string, int> GetKeyMapForLayout(KeyboardLayout layout) => GetReferenceKeyMap();
    IReadOnlySet<int> GetMirrorOffsetsForLayout(KeyboardLayout layout) => GetReferenceMirrorOffsets();
}

public sealed record HardwareRecoveryResult(ILightingDevice Device);

public interface IDeviceDriverEntry
{
    string DriverId { get; }
    string DefaultLayoutId { get; }
    bool UsesFixedLayout => false;
    Func<string, bool> InterfacePathFilter { get; }
    string? LeaseWarning => null;
    /// <summary>本驱动已知的 ACPI 亮度键码（未知时为空；宿主负责升序去重）。</summary>
    IReadOnlyList<int> KnownAcpiBrightnessKeys => [];
    /// <summary>打开本驱动可提供的全部设备并追加到 devices；返回是否至少追加了一个设备。</summary>
    bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail);
}
