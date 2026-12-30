using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public enum FirmwareOperationStatus
{
    Ok,
    Unavailable,
    PresetNotFound,
    PersistUnavailable,
    Failed,
    DeviceNotFound,
}

/// <summary>单个设备的运行参数；布局与初始灯光状态由调用方提供。Device 为 null 表示虚拟画布槽。</summary>
public sealed class RuntimeDeviceOptions
{
    public ILightingDevice? Device { get; init; }
    public required KeyboardLayout Layout { get; init; }
    public IFirmwareController? Firmware { get; init; }
    public string LeaseWarning { get; init; } = "";
}

public sealed class TopLapRgbRuntimeOptions
{
    public required LightingStateDocument State { get; init; }
    public IReadOnlyList<RuntimeDeviceOptions> Devices { get; init; } = [];
    public IAudioSpectrumSource? Audio { get; init; }
    public IScreenSampleSource? Screen { get; init; }
    public string? ScreenBackend { get; init; }
    public ITelemetryProvider? Telemetry { get; init; }
    public SystemPowerStatusMonitor? Power { get; init; }
    public GlobalIdleMonitor? Idle { get; init; }
    public RawInputKeyboard? RawInput { get; init; }
    public IInputDeviceStatus? InputStatus { get; init; }
    public IAcpiKeyEventSource? AcpiKeyEvents { get; init; }
    public IReadOnlyList<int>? AcpiKeys { get; init; }
    public IGlobalHotkeySource? GlobalHotkeyEvents { get; init; }
    public HotkeyConfig? Hotkeys { get; init; }
    public Action<string>? Log { get; init; }
    /// <summary>global.logLevel 变化时回调（构造时不触发）。</summary>
    public Action<string>? LogLevelChanged { get; init; }
    public Func<bool>? FrameDemand { get; init; }
    public Func<ILightingDevice, HardwareRecoveryResult?>? HardwareRecoverer { get; init; }
    /// <summary>运行期新到达设备发现回调：返回当前可挂载的设备列表（已存在/已连接的由运行时过滤）。</summary>
    public Func<string?, IReadOnlyList<RuntimeDeviceOptions>>? DeviceDiscoverer { get; init; }
    /// <summary>热插拔到达过滤谓词（入参为 HID 接口路径）；null 时接受全部。</summary>
    public Func<string, bool>? InterfacePathFilter { get; init; }
    public Func<LightingStateDocument, CancellationToken, Task>? StatePersistAsync { get; init; }
    public KeyOverrideStore? KeyOverrideStore { get; init; }
}

public sealed record RuntimeDeviceView(
    int DevIdx,
    string DeviceKey,
    string DriverId,
    bool Attached,
    bool Faulted,
    string LeaseWarning,
    DeviceCapabilities Capabilities,
    KeyboardLayout Layout,
    IFirmwareController Firmware,
    DeviceLightingState State,
    string? NativeColor,
    string? NativeEffect);

public sealed record RuntimeDeviceStateChange(string DeviceKey, bool Attached, bool Faulted, string Reason);

/// <summary>无头运行时：管理多设备引擎、帧循环、硬件与信号源安全交接，不依赖 ASP.NET Core。</summary>
public sealed partial class TopLapRgbRuntime : IAsyncDisposable
{
    private const double PollIntervalSeconds = 0.25;
    private const double MaxScheduleLagIntervals = 2.0;
    private const int MaxRecoveryAttempts = 5;
    private const int StatePersistShutdownTimeoutMs = 2000;
    private const string DefaultDeviceKey = "default";
    private static readonly TimeSpan[] RecoveryBackoff =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(16),
        TimeSpan.FromSeconds(30),
    ];
    private static readonly TimeSpan ArrivalFirstProbeDelay = TimeSpan.FromMilliseconds(150);
    private const int InputActivityOnly = -1;
    private const int InputReleaseAll = -2;

    private sealed class DeviceSlot
    {
        public string Key = "";
        public ILightingDevice? Device;
        public KeyboardLayout Layout = null!;
        public KeyboardLayout CalibrationLayout = null!;
        public LightingEngine Engine = null!;
        public IFirmwareController Firmware = NullFirmwareController.Instance;
        public DeviceCapabilities Capabilities = DeviceCapabilities.PerKey;
        public string DriverId = "";
        public string LeaseWarning = "";
        public DeviceLightingState State = new();

        // 以下硬件字段由 HwGate 保护（锁顺序：禁持 _gate 取 HwGate；禁持 A 槽 HwGate 取 B 槽 HwGate）
        public readonly object HwGate = new();
        public bool Faulted;
        public bool StartFailLogged;
        public bool SoftwareOutput;
        public bool RecoveryNeeded;
        public bool RecoveryImmediate;
        public bool RecoveryRunning;
        public Task? RecoveryTask;
        public int HardwareGeneration;
        public int HardwareEpoch;
        public bool HasSubmittedFrame;
        public NativeEffectRequest? LastNativeRequest;
        public double LastSubmitTime;
        public int HwPending;
        public readonly object IoGate = new();
        public SlotOutputPump? Pump;
        public int OutputEpoch;
        public int LastHardwareEpoch;
        public bool ForceFrame;
        public bool HasLastFrame;
        public RgbColor[] Frame = [];
        public LinearRgba[] LinearFrame = [];
        public LinearRgba[] LastLinearFrame = [];
        public LinearRgba[] HwFrame = [];
        public LinearRgba[] LastSubmittedFrame = [];
    }

    private readonly KeyOverrideStore _keyOverrideStore;
    private readonly SystemPowerStatusMonitor? _power;
    private readonly GlobalIdleMonitor? _idle;
    private readonly RawInputKeyboard? _rawInput;
    private readonly IInputDeviceStatus? _inputStatus;
    private readonly IAcpiKeyEventSource? _injectedKeySource;
    private readonly Action<string>? _logLevelChanged;
    private int _logThreshold = (int)LogSeverity.Info;
    private readonly IGlobalHotkeySource? _injectedGlobalHotkeySource;
    private volatile HotkeyConfig? _hotkeyConfig;
    private volatile Dictionary<int, HotkeyAction> _hotkeyActions = new();
    private readonly List<IDisposable> _hotkeySubscriptions = new();
    private readonly List<IDisposable> _globalHotkeySubscriptions = new();
    private readonly SemaphoreSlim _hotkeyGate = new(1, 1);
    private WmiAcpiKeyEventSource? _ownedKeySource;
    private Win32GlobalHotkeySource? _ownedGlobalHotkeySource;
    private readonly object _frameDemandGate = new();
    private Func<bool>[] _frameDemands = [];
    private readonly Func<ILightingDevice, HardwareRecoveryResult?>? _hardwareRecoverer;
    private readonly Func<string?, IReadOnlyList<RuntimeDeviceOptions>>? _deviceDiscoverer;
    private readonly Func<string, bool>? _interfacePathFilter;
    private HidDeviceChangeMonitor? _deviceChanges; // _gate
    private readonly SemaphoreSlim _deviceAccessGate = new(1, 1);
    private readonly FrameCachedAudioSource? _audioCache;
    private readonly FrameCachedScreenSource? _screenCache;
    private readonly IScreenBackendInfo? _screenBackendInfo;
    private readonly string? _screenBackendOption;
    private readonly IAudioCaptureControl? _audioControl;
    private readonly IScreenCaptureControl? _screenControl;
    private readonly IScreenBackendPreference? _screenBackendPref;
    private readonly ITelemetryProvider? _telemetry;
    private readonly DemandGate _audioDemand;
    private readonly DemandGate _screenDemand;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConcurrentQueue<(int Led, bool Pressed, double Time)> _inputQueue = new();
    private readonly ConcurrentQueue<RuntimeDeviceStateChange> _deviceStateEvents = new();
    private readonly object _firmwareGate = new();
    private readonly Channel<LightingStateDocument>? _statePersist;
    private readonly Task? _statePersistTask;
    private readonly CancellationTokenSource? _persistCts;
    private readonly object _gate = new(); // 仅内存态：状态文档、槽位列表、引擎、帧调度标志
    private readonly object _calibrationFlashGate = new();
    private readonly PrecisionWaiter _wake = new();
    private readonly CancellationTokenSource _loopCts = new();
    private readonly FrameBudgetSampler _frameBudget = new();
    private readonly PowerStateDebouncer _powerDebounce = new(8.0);
    private bool _inputBlocked;
    private readonly KeyCalibrationSession _calibration = new();
    private int _calibrationGeneration;
    private Task? _calibrationFlashTask;
    private DeviceSlot? _calibrationSlot; // _gate

    private readonly List<DeviceSlot> _slots = new(); // _gate
    private LightingStateDocument _document; // _gate
    private PowerEnv _powerEnv = PowerEnv.AC; // _gate
    private int _topologyEpoch; // _gate，u8 回绕
    private bool _discoveryPending; // _gate
    private bool _discoveryRunning; // _gate
    private string? _discoveryPath; // _gate
    private Task? _discoveryTask; // _gate
    private Thread? _loopThread;
    private volatile bool _started;
    private const long SlowFrameReportMinIntervalMs = 5000;
    private double _lastWakeLateMs;
    private double _lastRenderStartMs;
    private double _lastFrameWorkMs;
    private long _lastSlowFrameReportMs;
    private int _slowFrameSuppressed;
    private double _nextFrame; // _gate
    private volatile bool _hardwareSuspended; // 由全局生命周��方法在 _gate 内设置；硬件路径只读
    private int _frameNowRequested;
    private bool _forceFrameAll; // _gate
    private bool _demandActive; // _gate
    private volatile bool _runModeSnapshot;
    private volatile bool _hardwareOutputEnabled;
    private volatile bool _useGlobalInputSnapshot;
    private volatile bool _stopping;
    private bool _idleActive; // _gate
    private bool _idleSettled; // _gate，空闲渐暗完成帧已渲染

    public TopLapRgbRuntime(TopLapRgbRuntimeOptions options)
    {
        _document = NormalizeDocument(options.State ?? new LightingStateDocument());
        KnownAcpiKeys = NormalizeAcpiKeys(options.AcpiKeys);
        _logThreshold = LogLevels.Threshold(_document.Global.LogLevel);
        _logLevelChanged = options.LogLevelChanged;
        _keyOverrideStore = options.KeyOverrideStore ?? KeyOverrideStore.Default;
        _rawInput = options.RawInput;
        _inputStatus = options.InputStatus ?? options.RawInput;
        _injectedKeySource = options.AcpiKeyEvents;
        _injectedGlobalHotkeySource = options.GlobalHotkeyEvents;
        var hotkeyConfig = options.Hotkeys is null ? null : ApplyDefaultHotkeyBindings(options.Hotkeys.Normalize());
        _hotkeyConfig = hotkeyConfig;
        if (hotkeyConfig is { Enabled: true })
        {
            var actions = new Dictionary<int, HotkeyAction>();
            foreach (var binding in hotkeyConfig.Bindings ?? [])
                actions.TryAdd(binding.Code, binding.Action);
            _hotkeyActions = actions;
        }
        _power = options.Power;
        _idle = options.Idle;
        if (options.Log != null) Log += options.Log;
        var weakSelf = new WeakReference<TopLapRgbRuntime>(this);
        EffectCatalog.OnUnknownEffect = msg =>
        {
            if (weakSelf.TryGetTarget(out var runtime)) runtime.Report(LogSeverity.Warn, msg);
        };
        _frameDemands = options.FrameDemand != null ? [options.FrameDemand] : [];
        _hardwareRecoverer = options.HardwareRecoverer;
        _deviceDiscoverer = options.DeviceDiscoverer;
        _interfacePathFilter = options.InterfacePathFilter;
        _screenBackendInfo = options.Screen as IScreenBackendInfo;
        _screenBackendOption = options.ScreenBackend;
        _telemetry = options.Telemetry;
        _audioCache = options.Audio != null ? new FrameCachedAudioSource(options.Audio) : null;
        _screenCache = options.Screen != null ? new FrameCachedScreenSource(options.Screen) : null;
        _audioControl = options.Audio as IAudioCaptureControl;
        _screenControl = options.Screen as IScreenCaptureControl;
        _screenBackendPref = options.Screen as IScreenBackendPreference;
        _powerEnv = _power?.Current ?? PowerEnv.AC;
        _runModeSnapshot = _document.Global.RunMode == RunMode.ActiveSoftware;
        _hardwareOutputEnabled = HardwareOutputEnabled(_document.Global.RunMode, _document.Global.IdleBehavior);
        _useGlobalInputSnapshot = _document.Global.UseGlobalInput;
        _audioDemand = new DemandGate("音频采集", () => _audioControl!.StartRecording(), () => _audioControl!.StopRecording(), Report, () => SignalSourceReleaseGrace);
        _screenDemand = new DemandGate("屏幕采样", () => _screenControl!.StartSampling(), () => _screenControl!.StopSampling(), Report, () => SignalSourceReleaseGrace);
        foreach (var deviceOption in options.Devices)
            _slots.Add(CreateSlotLocked(deviceOption, _slots.Count));
        foreach (var slot in _slots)
            slot.State = AssignStateLocked(slot);
        bool primaryBackfilled = EnsurePrimaryDeviceKeyLocked();
        foreach (var slot in _slots)
            ApplyEngineToSlotLocked(slot);
        if (options.StatePersistAsync is { } persist)
        {
            _statePersist = Channel.CreateUnbounded<LightingStateDocument>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
            });
            _persistCts = new CancellationTokenSource();
            var reader = _statePersist.Reader;
            var token = _persistCts.Token;
            _statePersistTask = Task.Run(() => PersistStateLoopAsync(reader, persist, token));
        }
        if (primaryBackfilled && _statePersist != null) EnqueueStatePersist(CloneDocumentLocked());
        _screenBackendPref?.SetBackendPreference(_document.Global.ScreenBackendPref);
        SyncSignalSources();
    }

    public IReadOnlyList<int> KnownAcpiKeys { get; }
    public string ScreenBackend =>
        _screenBackendInfo != null ? _screenBackendInfo.Backend
        : _screenBackendOption ?? (_screenCache != null ? "DXGI" : "None");
    public bool AudioAvailable => _audioCache != null;
    public bool ScreenAvailable => _screenCache != null;
    public bool TelemetryAvailable => _telemetry != null;

    private static int[] NormalizeAcpiKeys(IReadOnlyList<int>? keys) =>
        keys is null or { Count: 0 }
            ? []
            : keys.Where(k => k is >= 0 and <= ushort.MaxValue).Distinct().OrderBy(k => k).ToArray();

    private HotkeyConfig ApplyDefaultHotkeyBindings(HotkeyConfig config)
    {
        if (config.Bindings is { Count: > 0 } || KnownAcpiKeys.Count == 0) return config;
        var bindings = new List<HotkeyBinding>
        {
            new() { Code = KnownAcpiKeys[0], Action = HotkeyAction.BrightnessDown },
        };
        if (KnownAcpiKeys.Count > 1)
            bindings.Add(new HotkeyBinding { Code = KnownAcpiKeys[1], Action = HotkeyAction.BrightnessUp });
        return new HotkeyConfig
        {
            Enabled = config.Enabled,
            BrightnessStepPercent = config.BrightnessStepPercent,
            Bindings = bindings,
            GlobalBindings = config.GlobalBindings,
        };
    }

    public KeyboardLayout Layout => SnapshotFirstSlot()?.Layout!;
    public IFirmwareController Firmware => SnapshotFirstSlot()?.Firmware ?? NullFirmwareController.Instance;
    public IReadOnlyList<LightEffect> Effects { get; } = EffectCatalog.CreateAll();
    internal Func<TimeSpan, CancellationToken, Task>? RecoveryDelay { get; set; }
    internal TimeSpan SignalSourceReleaseGrace { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>像素帧回调：第一个参数为 devices[] 下标（devIdx）。</summary>
    public event Action<int, int, ReadOnlyMemory<RgbColor>>? FrameRendered;
    public event Action<LightingStateDocument>? StateChanged;
    public event Action<string>? StateDirty;
    public event Action<CalibrationEventSnapshot>? CalibrationChanged;
    public event Action<bool>? SoftwareOutputChanged;
    public event Action<int>? HardwareBrightnessChanged;
    public event Action? ExternalControlDetected;
    public event Action<int>? DevicesChanged;
    public event Action<RuntimeDeviceStateChange>? DeviceStateChanged;
    /// <summary>原厂直控设备实际下发请求变化（deviceKey, #rrggbb, 效果 id）。</summary>
    public event Action<string, string, string?>? NativeRequestChanged;
    /// <summary>任意 HID 接口到达（不受 InterfacePathFilter 限制），入参为接口路径（可能为空串）。</summary>
    public event Action<string>? HardwareInterfaceArrived;
    public event Action<string>? Log;

    public bool HardwareAttached
    {
        get
        {
            var slot = SnapshotFirstSlot();
            if (slot == null) return false;
            lock (slot.HwGate) return slot.Device != null;
        }
    }

    public bool HardwareFaulted
    {
        get
        {
            var slot = SnapshotFirstSlot();
            if (slot == null) return false;
            lock (slot.HwGate) return slot.Faulted;
        }
    }

    public string? DeviceDriverId
    {
        get
        {
            var slot = SnapshotFirstSlot();
            if (slot == null) return null;
            lock (slot.HwGate) return slot.Device?.DriverId ?? slot.DriverId;
        }
    }

    public string? DeviceKey
    {
        get
        {
            var slot = SnapshotFirstSlot();
            return slot?.Key;
        }
    }

    public int TopologyEpoch
    {
        get { lock (_gate) return _topologyEpoch; }
    }

    public PowerEnv PowerEnv
    {
        get { lock (_gate) return _powerEnv; }
    }

    private DeviceSlot? SnapshotFirstSlot()
    {
        lock (_gate) return _slots.Count > 0 ? _slots[0] : null;
    }

    private DeviceSlot[] SnapshotSlots()
    {
        lock (_gate) return _slots.ToArray();
    }

    public bool IsKnownDeviceKey(string deviceKey)
    {
        lock (_gate) return _slots.Any(s => string.Equals(s.Key, deviceKey, StringComparison.Ordinal));
    }

    public IReadOnlyList<RuntimeDeviceView> GetDeviceViews()
    {
        // 锁顺序：先 _gate 快照，释放后再逐槽取 HwGate。
        (int Index, DeviceSlot Slot, string Key, string LeaseWarning, KeyboardLayout Layout, IFirmwareController Firmware, DeviceLightingState State)[] snapshot;
        lock (_gate)
        {
            snapshot = new (int, DeviceSlot, string, string, KeyboardLayout, IFirmwareController, DeviceLightingState)[_slots.Count];
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                snapshot[i] = (i, slot, slot.Key, slot.LeaseWarning, slot.Layout, slot.Firmware, CloneDevice(slot.State));
            }
        }
        var views = new List<RuntimeDeviceView>(snapshot.Length);
        foreach (var s in snapshot)
        {
            bool attached;
            bool faulted;
            DeviceCapabilities capabilities;
            string driverId;
            string? nativeColor = null;
            string? nativeEffect = null;
            lock (s.Slot.HwGate)
            {
                attached = s.Slot.Device != null;
                faulted = s.Slot.Faulted;
                capabilities = s.Slot.Capabilities;
                driverId = s.Slot.DriverId;
                if (s.Slot.Device is INativeEffectDevice && s.Slot.LastNativeRequest is { } native)
                {
                    nativeColor = native.Color;
                    nativeEffect = native.Effect;
                }
            }
            views.Add(new RuntimeDeviceView(
                s.Index,
                s.Key,
                driverId,
                attached,
                faulted,
                s.LeaseWarning,
                capabilities,
                s.Layout,
                s.Firmware,
                s.State,
                nativeColor,
                nativeEffect));
        }
        return views;
    }

    public DeviceLightingState? GetDeviceState(string deviceKey)
    {
        lock (_gate)
        {
            var slot = FindSlotByKeyLocked(deviceKey);
            return slot == null ? null : CloneDevice(slot.State);
        }
    }

    public GlobalLightingState GetGlobalStateSnapshot()
    {
        lock (_gate) return CloneGlobal(_document.Global);
    }

    private DeviceSlot? FindSlotByKeyLocked(string? deviceKey)
    {
        if (string.IsNullOrEmpty(deviceKey)) return null;
        foreach (var slot in _slots)
            if (string.Equals(slot.Key, deviceKey, StringComparison.Ordinal)) return slot;
        return null;
    }

    private DeviceSlot CreateSlotLocked(RuntimeDeviceOptions option, int index)
    {
        var layout = option.Layout;
        var device = option.Device;
        var slot = new DeviceSlot
        {
            Key = device?.Key.Value ?? DefaultDeviceKey,
            Device = device,
            Layout = layout,
            CalibrationLayout = layout,
            Firmware = option.Firmware ?? device?.Firmware ?? NullFirmwareController.Instance,
            Capabilities = device?.Capabilities ?? new DeviceCapabilities(HwCapability.None, 0, DeviceFormFactor.Other),
            DriverId = device?.DriverId ?? "",
            LeaseWarning = option.LeaseWarning ?? "",
            Engine = new LightingEngine(layout, _audioCache, _screenCache, _telemetry),
        };
        int count = Math.Max(0, layout.Leds.Length);
        slot.Frame = new RgbColor[count];
        slot.LinearFrame = new LinearRgba[count];
        slot.LastLinearFrame = new LinearRgba[count];
        slot.HwFrame = new LinearRgba[count];
        slot.LastSubmittedFrame = new LinearRgba[count];
        slot.Pump = new SlotOutputPump(this, slot);
        return slot;
    }

    private DeviceLightingState AssignStateLocked(DeviceSlot slot)
    {
        // default 仅由主设备认领一次，认领后即从文档移除。
        bool canClaimDefault = slot.Capabilities.Primary != HwCapability.None;
        return TakeDeviceStateLocked(slot.Key, slot.Layout.Id, canClaimDefault);
    }

    private DeviceLightingState TakeDeviceStateLocked(string key, string layoutId, bool allowDefaultClaim)
    {
        if (!_document.Devices.TryGetValue(key, out var state) || state == null)
        {
            if (allowDefaultClaim
                && _document.Devices.TryGetValue(DefaultDeviceKey, out var template) && template != null
                && !string.Equals(key, DefaultDeviceKey, StringComparison.Ordinal))
            {
                state = CloneDevice(template);
                _document.Devices.Remove(DefaultDeviceKey);
            }
            else
            {
                state = new DeviceLightingState
                {
                    Alias = null,
                    Enabled = true,
                    LayoutId = layoutId,
                    SyncMode = "independent",
                    CoordRect = new CoordRect(),
                    ZIndex = 0,
                    Brightness = 1,
                    Layers = HotkeyConfigJson.CloneLayers(DefaultState.Create().Layers),
                };
            }
            _document.Devices[key] = state;
        }
        state.LayoutId = layoutId;
        return state;
    }

    private LightingState ComposeStateLocked(DeviceSlot slot)
    {
        var g = _document.Global;
        var s = slot.State;
        return new LightingState
        {
            HwCap = slot.Capabilities.Primary,
            RunMode = g.RunMode,
            IdleBehavior = g.IdleBehavior,
            PowerEnv = _powerEnv,
            Brightness = s.Brightness * (g.MasterBrightness / 100.0),
            TargetFps = g.TargetFps,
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
            Layers = ResolveLayersLocked(slot),
        };
    }

    private List<LayerState> ResolveLayersLocked(DeviceSlot slot)
    {
        var own = slot.State;
        if (string.Equals(own.SyncMode, "linked", StringComparison.Ordinal)
            && !string.Equals(_document.Global.PrimaryDeviceKey, slot.Key, StringComparison.Ordinal))
        {
            var primary = FindSlotByKeyLocked(_document.Global.PrimaryDeviceKey);
            if (primary != null && primary.Device != null)
                return StripLayoutLayers(primary.State.Layers);
        }
        return own.Layers;
    }

    // 联动只共享效果与参数；mask/keyColors 绑定源设备 layout 索引，跨形态设备不携带。
    private static List<LayerState> StripLayoutLayers(List<LayerState> layers) =>
        layers.Select(l => new LayerState
        {
            Id = l.Id,
            Effect = l.Effect,
            Visible = l.Visible,
            Blend = l.Blend,
            Opacity = l.Opacity,
            LumaKey = l.LumaKey,
            Params = l.Params == null ? null : new Dictionary<string, string>(l.Params),
            Mask = null,
            KeyColors = null,
        }).ToList();

    private bool EnsurePrimaryDeviceKeyLocked()
    {
        if (!string.IsNullOrWhiteSpace(_document.Global.PrimaryDeviceKey)) return false;
        foreach (var slot in _slots)
        {
            if (slot.Device != null && slot.Capabilities.Primary != HwCapability.None)
            {
                _document.Global.PrimaryDeviceKey = slot.Key;
                return true;
            }
        }
        return false;
    }

    private void ReapplyLinkedLocked()
    {
        foreach (var slot in _slots)
            if (string.Equals(slot.State.SyncMode, "linked", StringComparison.Ordinal))
                ApplyEngineToSlotLocked(slot);
    }

    private void BeginWakeFadeLocked(DeviceSlot slot, double fromLevel = 0.0) =>
        slot.Engine.BeginWakeFade(_clock.Elapsed.TotalSeconds, fromLevel);

    private void BeginWakeFadeAllLocked(double fromLevel = 0.0)
    {
        double now = _clock.Elapsed.TotalSeconds;
        foreach (var slot in _slots) slot.Engine.BeginWakeFade(now, fromLevel);
    }

    private void BeginWakeFadeAfterStateApplyLocked(bool wasIdle, bool enteringSoftware)
    {
        if (enteringSoftware)
        {
            BeginWakeFadeAllLocked();
            return;
        }
        if (!wasIdle) return;
        double now = _clock.Elapsed.TotalSeconds;
        foreach (var slot in _slots) slot.Engine.BeginWakeFade(now, slot.Engine.LastIdleLevel);
    }

    private LightingState ComposeEmptyStateLocked()
    {
        var g = _document.Global;
        return new LightingState
        {
            HwCap = HwCapability.None,
            RunMode = g.RunMode,
            IdleBehavior = g.IdleBehavior,
            PowerEnv = _powerEnv,
            Brightness = 1,
            TargetFps = g.TargetFps,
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
            Layers = new List<LayerState>(),
        };
    }

    private void ApplyEngineToSlotLocked(DeviceSlot slot)
    {
        slot.Engine.ApplyState(ComposeStateLocked(slot));
    }

    private void RebindAndApplyEnginesLocked()
    {
        foreach (var slot in _slots)
        {
            if (!_document.Devices.TryGetValue(slot.Key, out var state) || state == null)
            {
                state = new DeviceLightingState
                {
                    Alias = null,
                    Enabled = true,
                    LayoutId = slot.Layout.Id,
                    SyncMode = "independent",
                    CoordRect = new CoordRect(),
                    ZIndex = 0,
                    Brightness = 1,
                    Layers = HotkeyConfigJson.CloneLayers(DefaultState.Create().Layers),
                };
                _document.Devices[slot.Key] = state;
            }
            state.LayoutId = slot.Layout.Id;
            slot.State = state;
            ApplyEngineToSlotLocked(slot);
        }
    }

    private static LightingStateDocument NormalizeDocument(LightingStateDocument doc)
    {
        var result = new LightingStateDocument
        {
            Global = NormalizeGlobal(doc.Global ?? new GlobalLightingState()),
        };
        if (doc.Devices != null)
        {
            foreach (var (key, state) in doc.Devices)
            {
                if (string.IsNullOrWhiteSpace(key) || state == null) continue;
                result.Devices[key] = NormalizeDevice(state);
            }
        }
        return result;
    }

    private static bool HardwareOutputEnabled(RunMode mode, IdleBehavior idleBehavior) =>
        mode == RunMode.ActiveSoftware || (mode == RunMode.Idle && idleBehavior == IdleBehavior.Blackout);

    private static GlobalLightingState NormalizeGlobal(GlobalLightingState g)
    {
        g.IdleBehavior = g.IdleBehavior is IdleBehavior.Blackout or IdleBehavior.HandBack ? g.IdleBehavior : IdleBehavior.Blackout;
        g.TargetFps = Math.Clamp(g.TargetFps <= 0 ? 15 : g.TargetFps, 1, 60);
        g.GlobalSpeedScale = Math.Clamp(g.GlobalSpeedScale, 0.1, 2.0);
        g.IdleTimeoutSeconds = Math.Max(0, g.IdleTimeoutSeconds);
        g.IdleFadeSeconds = Math.Clamp(g.IdleFadeSeconds, 0, 60);
        g.WakeFadeSeconds = Math.Clamp(g.WakeFadeSeconds, 0, 60);
        g.IdleAction = LightingOptions.NormalizeIdleAction(g.IdleAction);
        g.IdleEcoMaxFps = Math.Clamp(g.IdleEcoMaxFps <= 0 ? 12 : g.IdleEcoMaxFps, 1, 30);
        g.IdleEcoBrightnessCap = Math.Clamp(g.IdleEcoBrightnessCap, 0.05, 1.0);
        g.IdleEcoSpeedScale = Math.Clamp(g.IdleEcoSpeedScale, 0.2, 1.5);
        g.DcMaxFps = Math.Clamp(g.DcMaxFps <= 0 ? 12 : g.DcMaxFps, 1, 30);
        g.DcBrightnessCap = Math.Clamp(g.DcBrightnessCap, 0, 1);
        g.DcSpeedScale = Math.Clamp(g.DcSpeedScale, 0.1, 2.0);
        g.PreferredPort = IsValidPort(g.PreferredPort) ? g.PreferredPort : 0;
        g.LastUsedPort = IsValidPort(g.LastUsedPort) ? g.LastUsedPort : 0;
        g.MasterBrightness = Math.Clamp(g.MasterBrightness, 0, 100);
        g.PrimaryDeviceKey = string.IsNullOrWhiteSpace(g.PrimaryDeviceKey) ? null : g.PrimaryDeviceKey.Trim();
        if (!double.IsFinite(g.SyncCanvasAspect) || g.SyncCanvasAspect <= 0) g.SyncCanvasAspect = 16.0 / 9.0;
        g.ScreenBackendPref = LightingOptions.NormalizeScreenBackendPref(g.ScreenBackendPref);
        g.LogLevel = LightingOptions.NormalizeLogLevel(g.LogLevel);
        g.Screen ??= new ScreenSettings();
        if (g.Window is { } w && (w.Width <= 0 || w.Height <= 0 || w.X <= -30000 || w.Y <= -30000))
            g.Window = null;
        return g;
    }

    private static DeviceLightingState NormalizeDevice(DeviceLightingState s)
    {
        s.Alias = string.IsNullOrWhiteSpace(s.Alias) ? null : s.Alias.Trim();
        s.Brightness = Math.Clamp(s.Brightness, 0, 1);
        s.SyncMode = HotkeyConfigJson.NormalizeSyncMode(s.SyncMode);
        var r = s.CoordRect ?? new CoordRect();
        static float Clamp01(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;
        s.CoordRect = new CoordRect(Clamp01(r.X), Clamp01(r.Y), Clamp01(r.W), Clamp01(r.H));
        s.Layers ??= new List<LayerState>();
        s.Layers.RemoveAll(l => l == null);
        s.LayoutId ??= "";
        return s;
    }

    private LightingStateDocument CloneDocumentLocked()
    {
        var clone = new LightingStateDocument
        {
            Global = CloneGlobal(_document.Global),
        };
        foreach (var (key, state) in _document.Devices)
            clone.Devices[key] = CloneDevice(state);
        return clone;
    }

    public LightingState GetStateSnapshot()
    {
        lock (_gate)
        {
            var state = _slots.Count > 0 ? ComposeStateLocked(_slots[0]) : ComposeEmptyStateLocked();
            return CloneState(state);
        }
    }

    public FirmwareOperationStatus SwitchFirmwarePreset(string presetId, bool persist) =>
        SwitchFirmwarePreset(null, presetId, null, persist);

    public FirmwareOperationStatus SwitchFirmwarePreset(string? deviceKey, string presetId, bool persist) =>
        SwitchFirmwarePreset(deviceKey, presetId, null, persist);

    public FirmwareOperationStatus SwitchFirmwarePreset(string? deviceKey, string presetId, FirmwareEffectParams? options, bool persist)
    {
        var slot = ResolveDeviceSlot(deviceKey);
        if (slot == null) return deviceKey == null ? FirmwareOperationStatus.Unavailable : FirmwareOperationStatus.DeviceNotFound;
        var firmware = slot.Firmware;
        lock (_firmwareGate)
        {
            var fwState = firmware.State;
            if (!fwState.Supported || firmware is NullFirmwareController)
                return FirmwareOperationStatus.Unavailable;
            if (!fwState.Presets.Any(p => string.Equals(p.Id, presetId, StringComparison.Ordinal)))
                return FirmwareOperationStatus.PresetNotFound;
            if (persist && !fwState.CanWritePersist)
                return FirmwareOperationStatus.PersistUnavailable;
            return ExecuteFirmwareWrite(slot, () => firmware.ApplyPreset(presetId, options, persist), "preset");
        }
    }

    public FirmwareOperationStatus SaveFirmwareFrame(bool persist) => SaveFirmwareFrame(null, persist);

    public FirmwareState? GetFirmwareState(string? deviceKey = null) => ResolveDeviceSlot(deviceKey)?.Firmware.State;

    public FirmwareOperationStatus SaveFirmwareFrame(string? deviceKey, bool persist)
    {
        var slot = ResolveDeviceSlot(deviceKey);
        if (slot == null) return deviceKey == null ? FirmwareOperationStatus.Unavailable : FirmwareOperationStatus.DeviceNotFound;
        var firmware = slot.Firmware;
        lock (_firmwareGate)
        {
            var fwState = firmware.State;
            ILightingDevice? device;
            lock (slot.HwGate) device = slot.Device;
            if (!fwState.Supported || device == null)
                return FirmwareOperationStatus.Unavailable;
            if (persist && !fwState.CanWritePersist)
                return FirmwareOperationStatus.PersistUnavailable;
            var frame = SnapshotSoftwareFrame(slot);
            if (frame == null) return FirmwareOperationStatus.Failed;
            return ExecuteFirmwareWrite(slot, () => device.SaveStaticFrame(frame, persist), "save");
        }
    }

    private DeviceSlot? ResolveDeviceSlot(string? deviceKey)
    {
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(deviceKey)) return FindSlotByKeyLocked(deviceKey);
            return _slots.Count > 0 ? _slots[0] : null;
        }
    }

    public void NotifyHardwareChanged() => NotifyHardwareChanged(null);

    public void NotifyHardwareChanged(string? deviceKey)
    {
        if (_hardwareRecoverer == null) return;
        bool any = false;
        foreach (var slot in SnapshotSlots())
        {
            if (!string.IsNullOrEmpty(deviceKey) && !string.Equals(slot.Key, deviceKey, StringComparison.Ordinal)) continue;
            lock (slot.HwGate)
            {
                if (_stopping || _hardwareSuspended || slot.RecoveryRunning) continue;
                slot.RecoveryNeeded = true;
                slot.RecoveryImmediate = true;
                any = true;
            }
        }
        if (any) RequestWake();
    }

    /// <summary>任意 HID 到达后触发新设备发现；发现任务与恢复任务串行访问驱动。</summary>
    public void NotifyDeviceDiscovery(string? path = null)
    {
        if (_deviceDiscoverer == null) return;
        lock (_gate)
        {
            if (_stopping) return;
            _discoveryPending = true;
            _discoveryPath = path;
        }
        RequestWake();
    }

    private LinearRgba[]? SnapshotSoftwareFrame(DeviceSlot slot)
    {
        var pixels = new LinearRgba[slot.LinearFrame.Length];
        lock (_gate)
        {
            if (_stopping) return null;
            slot.Engine.RenderSnapshotLinear(_clock.Elapsed.TotalSeconds, pixels);
        }
        return pixels;
    }

    private FirmwareOperationStatus ExecuteFirmwareWrite(DeviceSlot slot, Func<bool> write, string dirtyReason)
    {
        RunMode previousMode;
        LightingStateDocument changed;
        lock (_gate)
        {
            if (_stopping) return FirmwareOperationStatus.Failed;
            previousMode = _document.Global.RunMode;
            if (previousMode != RunMode.FirmwareNative)
            {
                _document.Global.RunMode = RunMode.FirmwareNative;
                _runModeSnapshot = false;
                _hardwareOutputEnabled = false;
                _idleActive = false;
                _idleSettled = false;
                foreach (var s in _slots) ApplyEngineToSlotLocked(s);
            }
            changed = CloneDocumentLocked();
        }
        if (previousMode != RunMode.FirmwareNative && !ApplyHardwareMode(RunMode.FirmwareNative))
        {
            RestoreRunMode(previousMode);
            return FirmwareOperationStatus.Failed;
        }
        bool ok;
        try
        {
            ok = write();
        }
        catch (Exception ex)
        {
            Report("固件写入异常：" + ex.GetType().Name + " " + ex.Message);
            ok = false;
        }
        if (!ok)
        {
            RestoreRunMode(previousMode);
            return FirmwareOperationStatus.Failed;
        }
        lock (_gate)
        {
            ApplyEngineToSlotLocked(slot);
            changed = CloneDocumentLocked();
        }
        SyncSignalSources();
        StateChanged?.Invoke(changed);
        EnqueueStatePersist(changed);
        StateDirty?.Invoke(dirtyReason);
        return FirmwareOperationStatus.Ok;
    }

    private void RestoreRunMode(RunMode previousMode)
    {
        bool resumeSoftware = previousMode == RunMode.ActiveSoftware;
        lock (_gate)
        {
            _document.Global.RunMode = previousMode;
            _runModeSnapshot = previousMode == RunMode.ActiveSoftware;
            _hardwareOutputEnabled = HardwareOutputEnabled(previousMode, _document.Global.IdleBehavior);
            foreach (var s in _slots) ApplyEngineToSlotLocked(s);
            if (resumeSoftware) BeginWakeFadeAllLocked();
        }
        if (resumeSoftware) ApplyHardwareMode(RunMode.ActiveSoftware);
        SyncSignalSources();
        RequestWake();
    }

    /// <summary>动态注册帧渲染需求：任一已注册需求返回 true 时渲染；未注册任何需求时视为有需求。</summary>
    public IDisposable RegisterFrameDemand(Func<bool> demand)
    {
        ArgumentNullException.ThrowIfNull(demand);
        lock (_frameDemandGate)
        {
            var next = new Func<bool>[_frameDemands.Length + 1];
            Array.Copy(_frameDemands, next, _frameDemands.Length);
            next[^1] = demand;
            Volatile.Write(ref _frameDemands, next);
        }
        return new FrameDemandRegistration(this, demand);
    }

    private void UnregisterFrameDemand(Func<bool> demand)
    {
        lock (_frameDemandGate)
        {
            int index = Array.IndexOf(_frameDemands, demand);
            if (index < 0) return;
            if (_frameDemands.Length == 1)
            {
                Volatile.Write(ref _frameDemands, Array.Empty<Func<bool>>());
                return;
            }
            var next = new Func<bool>[_frameDemands.Length - 1];
            Array.Copy(_frameDemands, 0, next, 0, index);
            Array.Copy(_frameDemands, index + 1, next, index, _frameDemands.Length - index - 1);
            Volatile.Write(ref _frameDemands, next);
        }
    }

    private bool IsFrameDemanded()
    {
        var demands = Volatile.Read(ref _frameDemands);
        if (demands.Length == 0) return true;
        foreach (var demand in demands)
            if (demand()) return true;
        return false;
    }

    public void Start()
    {
        ProcessScheduling.DisablePowerThrottling();
        if (_rawInput != null)
        {
            _rawInput.KeyChanged += OnRawKeyChanged;
            _rawInput.RawKeyEvent += OnRawKeyEvent;
        }
        DeviceSlot[] slots;
        lock (_gate)
        {
            slots = _slots.ToArray();
            BeginWakeFadeAllLocked();
        }
        StartHotkeys();
        _started = true;
        StartSlotPumps();
        _loopThread = new Thread(() => FrameLoop(_loopCts.Token))
        {
            IsBackground = true,
            Name = "TopLapRgb.FrameLoop",
            Priority = ThreadPriority.AboveNormal,
        };
        _loopThread.Start();
        bool hasHardware = false;
        foreach (var slot in slots)
        {
            lock (slot.HwGate)
            {
                if (slot.Device != null) hasHardware = true;
            }
        }
        string layoutId = slots.Length > 0 ? slots[0].Layout.Id : "";
        Report($"runtime layout={layoutId} hardware={(hasHardware ? "user" : "none")}");
        SyncNativeDevices();
        RequestWake();
        StartDeviceChangeMonitor();
    }

    private void StartDeviceChangeMonitor()
    {
        if (_hardwareRecoverer == null && _deviceDiscoverer == null) return;
        var monitor = new HidDeviceChangeMonitor
        {
            InterfacePathFilter = _interfacePathFilter,
            Log = message => Report(message),
        };
        monitor.DeviceArrived += NotifyHardwareChanged;
        monitor.InterfaceArrived += path =>
        {
            try { HardwareInterfaceArrived?.Invoke(path); }
            catch (Exception ex) { Report("设备到达处理异常：" + ex.GetType().Name + " " + ex.Message); }
            NotifyDeviceDiscovery(path);
        };
        if (monitor.Start())
        {
            lock (_gate) _deviceChanges = monitor;
            return;
        }
        Report("设备热插拔监听不可用：" + monitor.LastError);
        monitor.Dispose();
    }

    internal WmiAcpiKeyEventSource? OwnedKeySource => _ownedKeySource;
    internal Win32GlobalHotkeySource? OwnedGlobalHotkeySource => _ownedGlobalHotkeySource;

    /// <summary>单设备兼容入口：同时更新全局参数与首个设备的亮度/图层。</summary>
    public void ApplyState(LightingState next)
    {
        LightingStateDocument changed;
        bool modeChanged;
        bool idleBehaviorChanged;
        bool logLevelChanged;
        RunMode mode;
        lock (_gate)
        {
            NormalizeState(next);
            var prev = _document.Global;
            string prevLogLevel = prev.LogLevel;
            var g = CloneGlobal(prev);
            g.RunMode = next.RunMode;
            g.IdleBehavior = next.IdleBehavior;
            g.TargetFps = next.TargetFps;
            g.GlobalSpeedScale = next.GlobalSpeedScale;
            g.UseGlobalInput = next.UseGlobalInput;
            g.IdleTimeoutSeconds = next.IdleTimeoutSeconds;
            g.IdleFadeSeconds = next.IdleFadeSeconds;
            g.WakeFadeSeconds = next.WakeFadeSeconds;
            g.IdleAction = next.IdleAction;
            g.IdleEcoMaxFps = next.IdleEcoMaxFps;
            g.IdleEcoBrightnessCap = next.IdleEcoBrightnessCap;
            g.IdleEcoSpeedScale = next.IdleEcoSpeedScale;
            g.DcPolicy = next.DcPolicy;
            g.DcMaxFps = next.DcMaxFps;
            g.DcBrightnessCap = next.DcBrightnessCap;
            g.DcSpeedScale = next.DcSpeedScale;
            g.OpenInAppWindow = next.OpenInAppWindow;
            g.PreferredPort = next.PreferredPort;
            g.LastUsedPort = prev.LastUsedPort;
            NormalizeGlobal(g);
            modeChanged = prev.RunMode != g.RunMode;
            idleBehaviorChanged = prev.IdleBehavior != g.IdleBehavior;
            bool enteringSoftware = prev.RunMode != RunMode.ActiveSoftware && g.RunMode == RunMode.ActiveSoftware;
            bool wasIdle = _idleActive;
            bool inputDisabled = prev.UseGlobalInput && !g.UseGlobalInput;
            _document.Global = g;
            _logThreshold = LogLevels.Threshold(g.LogLevel);
            logLevelChanged = !string.Equals(prevLogLevel, g.LogLevel, StringComparison.Ordinal);
            _runModeSnapshot = g.RunMode == RunMode.ActiveSoftware;
            _hardwareOutputEnabled = HardwareOutputEnabled(g.RunMode, g.IdleBehavior);
            _useGlobalInputSnapshot = g.UseGlobalInput;
            _idleActive = false;
            _idleSettled = false;
            var slot = _slots.Count > 0 ? _slots[0] : null;
            if (slot != null)
            {
                var ds = CloneDevice(slot.State);
                ds.Brightness = next.Brightness;
                ds.Layers = next.Layers;
                slot.State = ds;
                _document.Devices[slot.Key] = ds;
            }
            foreach (var s in _slots)
            {
                ApplyEngineToSlotLocked(s);
                s.Engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
                if (inputDisabled) s.Engine.ReleaseAll();
            }
            BeginWakeFadeAfterStateApplyLocked(wasIdle, enteringSoftware);
            mode = g.RunMode;
            changed = CloneDocumentLocked();
        }
        if (logLevelChanged) _logLevelChanged?.Invoke(_document.Global.LogLevel);
        if (modeChanged || (idleBehaviorChanged && mode == RunMode.Idle)) ApplyHardwareMode(mode);
        SyncNativeDevices();
        SyncSignalSources();
        RequestFrameNow();
        StateChanged?.Invoke(changed);
        EnqueueStatePersist(changed);
    }

    public void ApplyGlobalState(GlobalLightingState next)
    {
        LightingStateDocument changed;
        bool modeChanged;
        bool idleBehaviorChanged;
        bool logLevelChanged;
        bool screenBackendChanged;
        string nextLogLevel;
        string nextScreenBackend;
        RunMode mode;
        lock (_gate)
        {
            next ??= new GlobalLightingState();
            NormalizeGlobal(next);
            var prev = _document.Global;
            next.LastUsedPort = prev.LastUsedPort;
            next.Window = CloneWindowPlacement(prev.Window);
            logLevelChanged = !string.Equals(prev.LogLevel, next.LogLevel, StringComparison.Ordinal);
            nextLogLevel = next.LogLevel;
            screenBackendChanged = !string.Equals(prev.ScreenBackendPref, next.ScreenBackendPref, StringComparison.Ordinal);
            nextScreenBackend = next.ScreenBackendPref;
            modeChanged = prev.RunMode != next.RunMode;
            idleBehaviorChanged = prev.IdleBehavior != next.IdleBehavior;
            bool enteringSoftware = prev.RunMode != RunMode.ActiveSoftware && next.RunMode == RunMode.ActiveSoftware;
            bool wasIdle = _idleActive;
            bool inputDisabled = prev.UseGlobalInput && !next.UseGlobalInput;
            _document.Global = next;
            _logThreshold = LogLevels.Threshold(next.LogLevel);
            EnsurePrimaryDeviceKeyLocked();
            _runModeSnapshot = next.RunMode == RunMode.ActiveSoftware;
            _hardwareOutputEnabled = HardwareOutputEnabled(next.RunMode, next.IdleBehavior);
            _useGlobalInputSnapshot = next.UseGlobalInput;
            _idleActive = false;
            _idleSettled = false;
            foreach (var s in _slots)
            {
                ApplyEngineToSlotLocked(s);
                s.Engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
                if (inputDisabled) s.Engine.ReleaseAll();
            }
            BeginWakeFadeAfterStateApplyLocked(wasIdle, enteringSoftware);
            mode = next.RunMode;
            changed = CloneDocumentLocked();
        }
        if (logLevelChanged) _logLevelChanged?.Invoke(nextLogLevel);
        if (screenBackendChanged) _screenBackendPref?.SetBackendPreference(nextScreenBackend);
        if (modeChanged || (idleBehaviorChanged && mode == RunMode.Idle)) ApplyHardwareMode(mode);
        SyncNativeDevices();
        SyncSignalSources();
        RequestFrameNow();
        StateChanged?.Invoke(changed);
        EnqueueStatePersist(changed);
    }

    public bool ApplyDeviceState(string deviceKey, DeviceLightingState next)
    {
        LightingStateDocument changed;
        lock (_gate)
        {
            var slot = FindSlotByKeyLocked(deviceKey);
            if (slot == null) return false;
            next ??= new DeviceLightingState();
            NormalizeDevice(next);
            next.LayoutId = slot.Layout.Id;
            bool enabling = !slot.State.Enabled && next.Enabled;
            bool wasIdle = _idleActive;
            slot.State = next;
            _document.Devices[slot.Key] = next;
            _idleActive = false;
            _idleSettled = false;
            ApplyEngineToSlotLocked(slot);
            if (string.Equals(slot.Key, _document.Global.PrimaryDeviceKey, StringComparison.Ordinal))
                ReapplyLinkedLocked();
            double now = _clock.Elapsed.TotalSeconds;
            foreach (var s in _slots) s.Engine.NotifyUserActivity(now);
            BeginWakeFadeAfterStateApplyLocked(wasIdle, enteringSoftware: false);
            if (enabling) BeginWakeFadeLocked(slot);
            changed = CloneDocumentLocked();
        }
        SyncNativeDevices();
        SyncSignalSources();
        RequestFrameNow();
        StateChanged?.Invoke(changed);
        EnqueueStatePersist(changed);
        return true;
    }

    /// <summary>记录控制台窗口位置（App 维护，前端状态写回时保留）；不广播状态。</summary>
    public void RecordWindowPlacement(WindowPlacementState? placement)
    {
        LightingStateDocument changed;
        lock (_gate)
        {
            var next = CloneWindowPlacement(placement);
            if (SameWindowPlacement(_document.Global.Window, next)) return;
            _document.Global.Window = next;
            changed = CloneDocumentLocked();
        }
        EnqueueStatePersist(changed);
    }

    private static bool SameWindowPlacement(WindowPlacementState? a, WindowPlacementState? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height && a.Maximized == b.Maximized;
    }

    private static WindowPlacementState? CloneWindowPlacement(WindowPlacementState? placement) =>
        HotkeyConfigJson.CloneWindowPlacement(placement);

    /// <summary>记录本次实际绑定的端口，供下次启动优先复用；不广播状态。</summary>
    public void RecordLastUsedPort(int port)
    {
        if (port == 0 || !IsValidPort(port)) return;
        LightingStateDocument changed;
        lock (_gate)
        {
            if (_document.Global.LastUsedPort == port) return;
            _document.Global.LastUsedPort = port;
            changed = CloneDocumentLocked();
        }
        EnqueueStatePersist(changed);
    }

    private void SyncSignalSources()
    {
        bool software;
        bool idle;
        bool audioActive = false;
        bool screenActive = false;
        lock (_gate)
        {
            software = !_stopping && _document.Global.RunMode == RunMode.ActiveSoftware;
            idle = _idleActive;
            foreach (var slot in _slots)
            {
                audioActive |= slot.Engine.AudioConsumersActive;
                screenActive |= slot.Engine.ScreenConsumersActive;
            }
        }
        bool active = software && !idle && !_hardwareSuspended;
        if (_audioControl != null) _audioDemand.SetDemand(active && audioActive);
        if (_screenControl != null) _screenDemand.SetDemand(active && screenActive);
    }

    private sealed class DemandGate : IDisposable
    {
        private readonly object _sync = new();
        private readonly string _name;
        private readonly Action _start;
        private readonly Action _stop;
        private readonly Action<string> _report;
        private readonly Func<TimeSpan> _grace;
        private CancellationTokenSource? _release;
        private bool _active;
        private bool _disposed;

        public DemandGate(string name, Action start, Action stop, Action<string> report, Func<TimeSpan> grace)
        {
            _name = name;
            _start = start;
            _stop = stop;
            _report = report;
            _grace = grace;
        }

        public void SetDemand(bool needed)
        {
            lock (_sync)
            {
                if (_disposed) return;
                if (needed)
                {
                    if (_release != null)
                    {
                        _release.Cancel();
                        _release.Dispose();
                        _release = null;
                    }
                    if (_active) return;
                    _active = true;
                    try
                    {
                        _start();
                    }
                    catch (Exception ex)
                    {
                        _active = false;
                        _report($"{_name}启动失败：{ex.GetType().Name} {ex.Message}");
                    }
                    return;
                }
                if (!_active || _release != null) return;
                var cts = new CancellationTokenSource();
                _release = cts;
                _ = ReleaseLaterAsync(cts);
            }
        }

        private async Task ReleaseLaterAsync(CancellationTokenSource cts)
        {
            try
            {
                await Task.Delay(_grace(), cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            lock (_sync)
            {
                if (_disposed || cts.IsCancellationRequested || !ReferenceEquals(_release, cts)) return;
                _release = null;
                StopLocked();
                cts.Dispose();
            }
        }

        public void ReleaseNow()
        {
            lock (_sync)
            {
                if (_disposed) return;
                if (_release != null)
                {
                    _release.Cancel();
                    _release.Dispose();
                    _release = null;
                }
                StopLocked();
            }
        }

        private void StopLocked()
        {
            if (!_active) return;
            _active = false;
            try
            {
                _stop();
            }
            catch (Exception ex)
            {
                _report($"{_name}停止失败：{ex.GetType().Name} {ex.Message}");
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_release != null)
                {
                    _release.Cancel();
                    _release.Dispose();
                    _release = null;
                }
                StopLocked();
            }
        }
    }

    public void Trigger(int led, bool pressed)
    {
        _inputQueue.Enqueue((led, pressed, _clock.Elapsed.TotalSeconds));
        RequestWake();
    }

    public void ReleaseAll()
    {
        _rawInput?.ClearPressed();
        _inputQueue.Enqueue((InputReleaseAll, false, _clock.Elapsed.TotalSeconds));
        RequestWake();
    }

    public void NotifyUserActivity()
    {
        _inputQueue.Enqueue((InputActivityOnly, false, _clock.Elapsed.TotalSeconds));
        RequestWake();
    }

    private void DrainInputLocked()
    {
        while (_inputQueue.TryDequeue(out var input))
        {
            double time = input.Time;
            foreach (var slot in _slots)
            {
                slot.Engine.NotifyUserActivity(time);
                if (input.Led == InputReleaseAll)
                {
                    slot.Engine.ReleaseAll();
                    continue;
                }
                if (input.Led == InputActivityOnly) continue;
                if (input.Pressed) slot.Engine.Trigger(input.Led, time);
                else slot.Engine.Release(input.Led, time);
            }
        }
    }

    public void SuspendOutput()
    {
        List<string>? reports = null;
        _rawInput?.ClearPressed();
        var stoppedCalibration = StopCalibrationSession();
        lock (_gate) _hardwareSuspended = true;
        foreach (var slot in SnapshotSlots())
        {
            lock (slot.HwGate) StopHardwareLocked(slot, handBack: true, ref reports);
        }
        _audioDemand.ReleaseNow();
        _screenDemand.ReleaseNow();
        if (stoppedCalibration != null) CalibrationChanged?.Invoke(stoppedCalibration);
        FlushReports(reports);
        DrainDeviceStateEvents();
        RequestWake();
    }

    public bool ResumeOutput()
    {
        _rawInput?.ClearPressed();
        bool resumed = false;
        lock (_gate)
        {
            if (_stopping || !_hardwareSuspended) return false;
            _hardwareSuspended = false;
            _idleActive = false;
            _idleSettled = false;
            double now = _clock.Elapsed.TotalSeconds;
            foreach (var slot in _slots) slot.Engine.NotifyUserActivity(now);
            BeginWakeFadeAllLocked();
            resumed = true;
        }
        if (resumed)
        {
            if (_hardwareRecoverer != null)
            {
                foreach (var slot in SnapshotSlots())
                    lock (slot.HwGate) { slot.RecoveryNeeded = true; }
            }
            SyncNativeDevices();
            SyncSignalSources();
            RequestWake();
        }
        return true;
    }

    public void DetachHardware() => DetachDevice(null);

    /// <summary>将指定（缺省首个）设备标记为未接入但保留槽位与状态；不改变拓扑下标。</summary>
    public bool DetachDevice(string? deviceKey)
    {
        List<string>? reports = null;
        DeviceSlot? target;
        lock (_gate) target = string.IsNullOrEmpty(deviceKey) ? (_slots.Count > 0 ? _slots[0] : null) : FindSlotByKeyLocked(deviceKey);
        if (target == null) return false;
        var stoppedCalibration = StopCalibrationSession();
        lock (target.HwGate)
        {
            if (!_hardwareSuspended) StopHardwareLocked(target, handBack: true, ref reports);
            if (target.Device != null)
            {
                target.Device = null;
                QueueDeviceStateChange(target, "detached", attached: false, faulted: false);
            }
            target.Faulted = false;
            target.StartFailLogged = false;
            target.RecoveryNeeded = false;
            target.RecoveryImmediate = false;
            target.HardwareGeneration++;
            InvalidateSubmittedFrameLocked(target);
            target.HardwareEpoch++;
        }
        if (stoppedCalibration != null) CalibrationChanged?.Invoke(stoppedCalibration);
        FlushReports(reports);
        lock (_gate) ReapplyLinkedLocked();
        DrainDeviceStateEvents();
        SyncSignalSources();
        RequestWake();
        return true;
    }

    /// <summary>移除设备槽位并递增 topologyEpoch（仅真正增删/布局变化时调用）。</summary>
    public bool RemoveDevice(string deviceKey)
    {
        List<string>? reports = null;
        DeviceSlot? target;
        lock (_gate)
        {
            target = FindSlotByKeyLocked(deviceKey);
            if (target == null) return false;
            _slots.Remove(target);
        }
        lock (target.HwGate)
        {
            StopHardwareLocked(target, handBack: true, ref reports);
            target.Faulted = false;
        }
        FlushReports(reports);
        int epoch;
        lock (_gate)
        {
            if (ReferenceEquals(_calibrationSlot, target))
            {
                _calibration.Stop();
                _calibrationSlot = null;
            }
            ReapplyLinkedLocked();
            epoch = BumpTopologyLocked();
        }
        DevicesChanged?.Invoke(epoch);
        SyncSignalSources();
        RequestWake();
        return true;
    }

    public void AttachHardware(ILightingDevice? device)
    {
        if (device == null)
        {
            DetachDevice(null);
            return;
        }
        AttachDevice(device, SnapshotFirstSlot()?.Layout ?? deviceOptionFallbackLayout());
    }

    private KeyboardLayout deviceOptionFallbackLayout() =>
        SnapshotFirstSlot()?.Layout ?? throw new InvalidOperationException("无可用布局，请使用 AttachDevice 指定布局");

    /// <summary>新增或替换同 DeviceKey 的设备；新增/布局变化时递增 topologyEpoch 并广播。</summary>
    public bool AttachDevice(ILightingDevice device, KeyboardLayout layout, string leaseWarning = "")
    {
        List<string>? reports = null;
        DeviceSlot? replaced = null;
        DeviceSlot? attached = null;
        bool topologyChanged = false;
        lock (_gate)
        {
            var existing = FindSlotByKeyLocked(device.Key.Value);
            if (existing == null && _slots.Count == 1 && _slots[0].Device == null
                && string.Equals(_slots[0].Key, DefaultDeviceKey, StringComparison.Ordinal)
                && !string.Equals(device.Key.Value, DefaultDeviceKey, StringComparison.Ordinal))
            {
                // 虚拟画布占位槽由首个真实设备接管，不保留空的 default 槽。
                _slots.Clear();
            }
            if (existing != null)
            {
                if (existing.Layout.Leds.Length != layout.Leds.Length || !string.Equals(existing.Layout.Id, layout.Id, StringComparison.Ordinal))
                    topologyChanged = true;
                replaced = existing;
            }
            else
            {
                existing = CreateSlotForAttachLocked(device, layout, leaseWarning);
                _slots.Add(existing);
                attached = existing;
                existing.State = AssignStateLocked(existing);
                EnsurePrimaryDeviceKeyLocked();
                ApplyEngineToSlotLocked(existing);
                ReapplyLinkedLocked();
                BeginWakeFadeLocked(existing);
                double now = _clock.Elapsed.TotalSeconds;
                foreach (var s in _slots) s.Engine.NotifyUserActivity(now);
                topologyChanged = true;
            }
        }
        if (replaced != null)
        {
            var old = replaced;
            lock (old.HwGate)
            {
                StopHardwareLocked(old, handBack: true, ref reports);
                old.Device = device;
                old.Firmware = device.Firmware ?? NullFirmwareController.Instance;
                old.Capabilities = device.Capabilities;
                old.DriverId = device.DriverId;
                old.LeaseWarning = leaseWarning ?? "";
                old.Layout = layout;
                old.CalibrationLayout = layout;
                old.Faulted = false;
                old.StartFailLogged = false;
                old.RecoveryNeeded = false;
                old.RecoveryImmediate = false;
                old.HardwareGeneration++;
                InvalidateSubmittedFrameLocked(old);
                old.HardwareEpoch++;
                Interlocked.Increment(ref old.OutputEpoch);
                old.Pump?.DiscardPending();
                ResizeSlotBuffersLocked(old);
            }
            lock (_gate)
            {
                old.Engine = new LightingEngine(layout, _audioCache, _screenCache, _telemetry);
                old.State = AssignStateLocked(old);
                EnsurePrimaryDeviceKeyLocked();
                ApplyEngineToSlotLocked(old);
                ReapplyLinkedLocked();
                BeginWakeFadeLocked(old);
                double now = _clock.Elapsed.TotalSeconds;
                foreach (var s in _slots) s.Engine.NotifyUserActivity(now);
            }
        }
        if (attached != null && _started) attached.Pump?.Start();
        FlushReports(reports);
        int? epoch = null;
        if (topologyChanged)
        {
            lock (_gate) epoch = BumpTopologyLocked();
        }
        if (epoch is { } newEpoch) DevicesChanged?.Invoke(newEpoch);
        DeviceSlot? stateTarget;
        lock (_gate) stateTarget = replaced ?? FindSlotByKeyLocked(device.Key.Value);
        if (stateTarget != null) QueueDeviceStateChange(stateTarget, "attached", attached: true, faulted: false);
        DrainDeviceStateEvents();
        RunMode mode;
        lock (_gate) mode = _document.Global.RunMode;
        if (mode == RunMode.ActiveSoftware) RequestFrameNow();
        else RequestWake();
        SyncNativeDevices();
        SyncSignalSources();
        return true;
    }

    private DeviceSlot CreateSlotForAttachLocked(ILightingDevice device, KeyboardLayout layout, string leaseWarning)
    {
        var option = new RuntimeDeviceOptions
        {
            Device = device,
            Layout = layout,
            Firmware = device.Firmware,
            LeaseWarning = leaseWarning ?? "",
        };
        return CreateSlotLocked(option, _slots.Count);
    }

    private static void ResizeSlotBuffersLocked(DeviceSlot slot)
    {
        int count = Math.Max(0, slot.Layout.Leds.Length);
        if (slot.Frame.Length == count) return;
        slot.Frame = new RgbColor[count];
        slot.LinearFrame = new LinearRgba[count];
        slot.LastLinearFrame = new LinearRgba[count];
        slot.HwFrame = new LinearRgba[count];
        slot.LastSubmittedFrame = new LinearRgba[count];
        slot.HasLastFrame = false;
    }

    private int BumpTopologyLocked()
    {
        _topologyEpoch = (_topologyEpoch + 1) & 0xFF;
        return _topologyEpoch;
    }

    private void QueueDeviceStateChange(DeviceSlot slot, string reason, bool? attached = null, bool? faulted = null) =>
        _deviceStateEvents.Enqueue(new RuntimeDeviceStateChange(slot.Key, attached ?? (slot.Device != null), faulted ?? slot.Faulted, reason));

    private void DrainDeviceStateEvents()
    {
        while (_deviceStateEvents.TryDequeue(out var change)) DeviceStateChanged?.Invoke(change);
    }

    public async Task StopAsync()
    {
        HidDeviceChangeMonitor? deviceChanges;
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            deviceChanges = _deviceChanges;
            _deviceChanges = null;
        }
        deviceChanges?.Dispose();
        _loopCts.Cancel();
        _wake.Wake();
        if (_loopThread != null)
        {
            try { _loopThread.Join(3000); }
            catch { }
        }
        StopSlotPumps();
        if (_rawInput != null)
        {
            _rawInput.KeyChanged -= OnRawKeyChanged;
            _rawInput.RawKeyEvent -= OnRawKeyEvent;
        }
        StopCalibration();
        await StopHotkeysAsync().ConfigureAwait(false);
        _audioDemand.Dispose();
        _screenDemand.Dispose();
        Task?[] recoveries;
        var slots = SnapshotSlots();
        recoveries = slots.Select(s => { lock (s.HwGate) return s.RecoveryTask; }).ToArray();
        foreach (var recovery in recoveries)
        {
            if (recovery == null) continue;
            try { await recovery.ConfigureAwait(false); }
            catch { }
        }
        Task? discovery;
        lock (_gate) discovery = _discoveryTask;
        if (discovery != null)
        {
            try { await discovery.ConfigureAwait(false); }
            catch { }
        }
        StopHardware(handBack: true);
        await DrainStatePersistAsync().ConfigureAwait(false);
        _loopCts.Dispose();
        _wake.Dispose();
        _hotkeyGate.Dispose();
        _deviceAccessGate.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void FrameLoop(CancellationToken token)
    {
        using var registration = token.Register(() => _wake.Wake());
        double nextPoll = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!RunCycle(ref nextPoll, out double delaySeconds)) break;
                if (token.IsCancellationRequested) break;
                double expectedWakeAt = _clock.Elapsed.TotalSeconds + delaySeconds;
                if (!_wake.Wait(TimeSpan.FromSeconds(delaySeconds), token)) break;
                _lastWakeLateMs = Math.Max(0.0, (_clock.Elapsed.TotalSeconds - expectedWakeAt) * 1000.0);
            }
        }
        catch (Exception ex)
        {
            Report("帧循环异常：" + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {
            string? finalReport = _frameBudget.TakeReport(_clock.Elapsed.TotalSeconds, force: true);
            if (finalReport != null) Report(finalReport);
        }
    }

    private bool RunCycle(ref double nextPoll, out double delaySeconds)
    {
        delaySeconds = PollIntervalSeconds;
        TryStartRecovery();
        TryStartDiscovery();
        DrainDeviceStateEvents();
        double now = _clock.Elapsed.TotalSeconds;
        if (!_inputQueue.IsEmpty)
        {
            lock (_gate)
            {
                if (_stopping) return false;
                DrainInputLocked();
            }
            now = _clock.Elapsed.TotalSeconds;
        }

        if (now >= nextPoll)
        {
            nextPoll = now + PollIntervalSeconds;
            bool activity = _idle != null && _idle.Poll();
            bool inputBlocked = _inputStatus != null && (!_inputStatus.IsListenerAlive || _inputStatus.InputDeviceCount == 0);
            if (inputBlocked != _inputBlocked)
            {
                _inputBlocked = inputBlocked;
                Report(inputBlocked ? "输入监听不可用或设备数为 0，已暂停空闲熄灯" : "输入监听已恢复");
            }
            if (inputBlocked) activity = true;
            if (_power != null) _power.Poll();
            LightingStateDocument? polledState = null;
            bool powerEdge = false;
            lock (_gate)
            {
                if (_stopping) return false;
                if (activity)
                    foreach (var slot in _slots) slot.Engine.NotifyUserActivity(now);
                if (_power != null)
                {
                    var applied = _powerDebounce.Observe(_power.Current, _powerEnv, now);
                    if (applied is { } env)
                    {
                        _powerEnv = env;
                        foreach (var slot in _slots) ApplyEngineToSlotLocked(slot);
                        polledState = CloneDocumentLocked();
                        powerEdge = true;
                    }
                }
            }
            if (polledState != null)
            {
                RequestFrameNow();
                StateChanged?.Invoke(polledState);
                EnqueueStatePersist(polledState);
                StateDirty?.Invoke("power");
            }
            now = _clock.Elapsed.TotalSeconds;
            if (powerEdge) NotifyDevicePowerSourceChanged();
        }

        bool demand = IsFrameDemanded();
        bool hasSink = demand && FrameRendered != null;
        DeviceSlot[] slots;
        bool[] hardwareReady;
        lock (_gate) slots = _slots.ToArray();
        hardwareReady = new bool[slots.Length];
        for (int i = 0; i < slots.Length; i++)
        {
            bool ready;
            lock (slots[i].HwGate) ready = slots[i].Device != null && !_hardwareSuspended && !slots[i].Faulted;
            hardwareReady[i] = ready;
        }

        bool hasHardwareOutput = false;
        for (int i = 0; i < slots.Length; i++)
            hasHardwareOutput |= hardwareReady[i] && _hardwareOutputEnabled;

        bool calibrationActive = _calibration.IsActive;
        bool[] submit = new bool[slots.Length];
        bool[] emit = new bool[slots.Length];
        bool[] enterIdleSleep = new bool[slots.Length];
        double[] wakeIdleLevels = new double[slots.Length];
        double frameStartMs = 0;
        double frameMs = 0;
        double minSubmitInterval = 0.1;
        double frameIntervalMs = 0;
        int frameEpoch = 0;
        bool rendered = false;
        bool recorded = false;
        bool idleToggled = false;
        lock (_gate)
        {
            if (_stopping) return false;
            frameEpoch = _topologyEpoch;
            if (Interlocked.Exchange(ref _frameNowRequested, 0) != 0)
            {
                _nextFrame = 0;
                _forceFrameAll = true;
                _lastRenderStartMs = 0;
            }
            bool demandEdge = demand && !_demandActive;
            _demandActive = demand;
            if (demandEdge) _forceFrameAll = true;
            bool activeSoftware = _document.Global.RunMode == RunMode.ActiveSoftware;
            int fps = slots.Length > 0 ? slots[0].Engine.EffectiveFpsAt(now) : 15;
            minSubmitInterval = 1.0 / Math.Max(1, fps);
            frameIntervalMs = minSubmitInterval * 1000.0;
            if (!hasSink && !hasHardwareOutput)
            {
                _nextFrame = 0;
                _lastRenderStartMs = 0;
                foreach (var slot in slots) slot.Pump?.DiscardPending();
                delaySeconds = ComputeDelay(now, nextPoll, pollOnly: true);
                return true;
            }
            bool idleDue = activeSoftware && !_inputBlocked && !calibrationActive && IsAnyIdleLocked(slots, now);
            bool idleOff = idleDue && !string.Equals(_document.Global.IdleAction, LightingOptions.IdleActionEco, StringComparison.Ordinal);
            if (idleOff)
            {
                if (!_idleActive)
                {
                    _idleActive = true;
                    _idleSettled = false;
                    idleToggled = true;
                    _nextFrame = 0;
                    _lastRenderStartMs = 0;
                }
                else
                {
                    bool anyPending = false;
                    foreach (var slot in slots) anyPending |= Volatile.Read(ref slot.HwPending) != 0;
                    if (!anyPending && _idleSettled)
                    {
                        _lastRenderStartMs = 0;
                        delaySeconds = ComputeDelay(now, nextPoll, pollOnly: true);
                        return true;
                    }
                }
            }
            else if (_idleActive)
            {
                _idleActive = false;
                _idleSettled = false;
                idleToggled = true;
                for (int i = 0; i < slots.Length; i++)
                    wakeIdleLevels[i] = slots[i].Engine.LastIdleLevel;
                foreach (var slot in _slots) slot.Engine.NotifyUserActivity(now);
                for (int i = 0; i < slots.Length; i++) slots[i].Engine.BeginWakeFade(now, wakeIdleLevels[i]);
                _nextFrame = 0;
                _lastRenderStartMs = 0;
                _forceFrameAll = true;
            }
            if (_nextFrame > 0 && now < _nextFrame)
            {
                delaySeconds = ComputeDelay(now, nextPoll, pollOnly: false);
                return true;
            }
            double interval = 1.0 / Math.Max(1, fps);
            if (_nextFrame > 0)
            {
                _nextFrame += interval;
                if (_nextFrame < now - MaxScheduleLagIntervals * interval) _nextFrame = now + interval;
            }
            else
            {
                _nextFrame = now + interval;
            }
            frameStartMs = _clock.Elapsed.TotalMilliseconds;
            BeginSignalFrameLocked();
            rendered = true;
            recorded = !idleOff;
            bool idleFadeActive = false;
            if (idleOff)
            {
                foreach (var slot in slots)
                {
                    if (slot.Engine.IdleFadeLevelAt(now) > 0.0)
                    {
                        idleFadeActive = true;
                        break;
                    }
                }
            }
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                bool hwOut = hardwareReady[i] && _hardwareOutputEnabled;
                slot.Engine.Render(now, slot.Frame, slot.LinearFrame);
                bool changed = !slot.HasLastFrame || !slot.LinearFrame.AsSpan().SequenceEqual(slot.LastLinearFrame);
                if (changed)
                {
                    slot.LinearFrame.AsSpan().CopyTo(slot.LastLinearFrame);
                    slot.HasLastFrame = true;
                }
                bool hardwareForced = hwOut && (!slot.SoftwareOutput || slot.HardwareEpoch != slot.LastHardwareEpoch);
                bool forced = _forceFrameAll || slot.ForceFrame || hardwareForced;
                slot.ForceFrame = false;
                if (!hwOut) slot.Pump?.DiscardPending();
                if (changed || forced)
                {
                    if (hwOut)
                    {
                        if (slot.State.Enabled) slot.LinearFrame.AsSpan().CopyTo(slot.HwFrame);
                        else slot.HwFrame.AsSpan().Clear();
                        slot.LastHardwareEpoch = slot.HardwareEpoch;
                    }
                    submit[i] = hwOut;
                    emit[i] = hasSink;
                }
                if (idleOff && hwOut && slot.Device is IDeviceIdleControl && slot.Engine.IdleFadeLevelAt(now) <= 0.0)
                {
                    enterIdleSleep[i] = true;
                    submit[i] = true;
                }
            }
            if (idleOff && !idleFadeActive) _idleSettled = true;
            _forceFrameAll = false;
        }

        if (idleToggled)
        {
            SyncSignalSources();
            SyncNativeDevices();
        }

        for (int i = 0; i < slots.Length; i++)
        {
            if (enterIdleSleep[i] && slots[i].Device is IDeviceIdleControl idleControl && !calibrationActive)
            {
                if (TryEnterDeviceIdleSleep(slots[i], idleControl)) submit[i] = false;
            }
        }

        if (_calibration.CheckTimeout(out var expiredCal) && expiredCal != null)
        {
            InvalidateCalibrationWrites();
            WaitCalibrationFlash();
            RestoreAfterCalibration();
            CalibrationChanged?.Invoke(expiredCal);
            Report("键位校准已超过 5 分钟无操作，已自动退出并恢复灯效");
            lock (_gate) _calibrationSlot = null;
        }

        if (_calibration.IsActive)
        {
            for (int i = 0; i < slots.Length; i++)
            {
                submit[i] = false;
                slots[i].Pump?.DiscardPending();
            }
        }

        for (int i = 0; i < slots.Length; i++)
        {
            if (submit[i]) PostHardwareFrame(slots[i], minSubmitInterval);
        }
        DrainDeviceStateEvents();
        if (recorded) frameMs = _clock.Elapsed.TotalMilliseconds - frameStartMs;
        // FrameRendered 同步消费：回调返回前帧循环不会覆写对应槽的 Frame。
        if (rendered)
        {
            for (int i = 0; i < slots.Length; i++)
            {
                if (emit[i]) FrameRendered?.Invoke(i, frameEpoch, slots[i].Frame.AsMemory());
            }
        }
        if (recorded)
        {
            _frameBudget.Record(now, frameMs, hasSink);
            string? budgetReport = _frameBudget.TakeReport(now, force: false);
            if (budgetReport != null) Report(budgetReport);
        }
        if (rendered && recorded)
        {
            double workMs = _clock.Elapsed.TotalMilliseconds - frameStartMs;
            double gapMs = _lastRenderStartMs > 0 ? frameStartMs - _lastRenderStartMs : 0;
            bool hadPreviousFrame = _lastRenderStartMs > 0;
            _lastRenderStartMs = frameStartMs;
            if (hadPreviousFrame && gapMs > frameIntervalMs * 2.0)
                ReportSlowFrame(gapMs, frameIntervalMs, _lastFrameWorkMs, slots);
            _lastFrameWorkMs = workMs;
        }
        double endNow = _clock.Elapsed.TotalSeconds;
        lock (_gate) delaySeconds = ComputeDelay(endNow, nextPoll, pollOnly: false);
        return true;
    }

    private void ReportSlowFrame(double gapMs, double intervalMs, double renderMs, DeviceSlot[] slots)
    {
        long nowMs = Environment.TickCount64;
        if (nowMs - _lastSlowFrameReportMs < SlowFrameReportMinIntervalMs)
        {
            _slowFrameSuppressed++;
            return;
        }
        _lastSlowFrameReportMs = nowMs;
        int suppressed = _slowFrameSuppressed;
        _slowFrameSuppressed = 0;
        int pendingSlots = 0;
        int maxPickupLagMs = 0;
        foreach (var slot in slots)
        {
            if (Volatile.Read(ref slot.HwPending) != 0) pendingSlots++;
            int lag = slot.Pump?.LastPickupLagMs ?? 0;
            if (lag > maxPickupLagMs) maxPickupLagMs = lag;
        }
        string cause = renderMs > intervalMs && renderMs >= _lastWakeLateMs ? "渲染耗时高"
            : pendingSlots > 0 || maxPickupLagMs > (int)intervalMs ? "输出队列积压"
            : "唤醒晚了";
        string message = $"帧间隔异常（{cause}）：间隔={gapMs:F1}ms 目标={intervalMs:F1}ms 唤醒迟到={_lastWakeLateMs:F1}ms 上帧耗时={renderMs:F1}ms 输出待写={pendingSlots} 取帧延迟={maxPickupLagMs}ms";
        if (suppressed > 0) message += $" 另抑制={suppressed}帧";
        Report(message);
    }

    private void BeginSignalFrameLocked()
    {
        _audioCache?.BeginFrame();
        _screenCache?.BeginFrame();
    }

    private bool IsAnyIdleLocked(DeviceSlot[] slots, double now)
    {
        foreach (var slot in slots)
            if (slot.Engine.IsIdleAt(now)) return true;
        return false;
    }

    private double ComputeDelay(double now, double nextPoll, bool pollOnly)
    {
        double wakeAt = nextPoll;
        if (!pollOnly && _nextFrame > 0 && _nextFrame < wakeAt) wakeAt = _nextFrame;
        double delay = wakeAt - now;
        if (delay < 0.001) return 0.001;
        return delay > PollIntervalSeconds ? PollIntervalSeconds : delay;
    }

    private sealed class FrameDemandRegistration(TopLapRgbRuntime runtime, Func<bool> demand) : IDisposable
    {
        private TopLapRgbRuntime? _runtime = runtime;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _runtime, null);
            owner?.UnregisterFrameDemand(demand);
        }
    }
}
