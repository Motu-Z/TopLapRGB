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
}

public sealed class TopLapRgbRuntimeOptions
{
    public required KeyboardLayout Layout { get; init; }
    public required LightingState State { get; init; }
    public IFirmwareController? Firmware { get; init; }
    public ILightingDevice? Device { get; init; }
    public IAudioSpectrumSource? Audio { get; init; }
    public IScreenSampleSource? Screen { get; init; }
    public ITelemetryProvider? Telemetry { get; init; }
    public SystemPowerStatusMonitor? Power { get; init; }
    public GlobalIdleMonitor? Idle { get; init; }
    public RawInputKeyboard? RawInput { get; init; }
    public IInputDeviceStatus? InputStatus { get; init; }
    public IAcpiKeyEventSource? AcpiKeyEvents { get; init; }
    public IGlobalHotkeySource? GlobalHotkeyEvents { get; init; }
    public HotkeyConfig? Hotkeys { get; init; }
    public Action<string>? Log { get; init; }
    public Func<bool>? FrameDemand { get; init; }
    public Func<ILightingDevice?, HardwareRecoveryResult?>? HardwareRecoverer { get; init; }
    public Func<LightingState, CancellationToken, Task>? StatePersistAsync { get; init; }
    public KeyOverrideStore? KeyOverrideStore { get; init; }
}

/// <summary>无头运行时：管理引擎、帧循环、硬件与信号源安全交接，不依赖 ASP.NET Core。</summary>
public sealed partial class TopLapRgbRuntime : IAsyncDisposable
{
    private const double PollIntervalSeconds = 0.25;
    private const double MaxScheduleLagIntervals = 2.0;
    private const int MaxRecoveryAttempts = 5;
    private const int StatePersistShutdownTimeoutMs = 2000;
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

    private readonly KeyboardLayout _layout;
    private KeyboardLayout _calibrationLayout;
    private readonly KeyOverrideStore _keyOverrideStore;
    private readonly LightingEngine _engine;
    private readonly IFirmwareController _firmware;
    private readonly SystemPowerStatusMonitor? _power;
    private readonly GlobalIdleMonitor? _idle;
    private readonly RawInputKeyboard? _rawInput;
    private readonly IInputDeviceStatus? _inputStatus;
    private readonly IAcpiKeyEventSource? _injectedKeySource;
    private readonly IGlobalHotkeySource? _injectedGlobalHotkeySource;
    private volatile HotkeyConfig? _hotkeyConfig;
    private volatile Dictionary<int, HotkeyAction> _hotkeyActions = new();
    private readonly List<IDisposable> _hotkeySubscriptions = new();
    private readonly List<IDisposable> _globalHotkeySubscriptions = new();
    private readonly SemaphoreSlim _hotkeyGate = new(1, 1);
    private WmiAcpiKeyEventSource? _ownedKeySource;
    private Win32GlobalHotkeySource? _ownedGlobalHotkeySource;
    private readonly Func<bool>? _frameDemand;
    private readonly Func<ILightingDevice?, HardwareRecoveryResult?>? _hardwareRecoverer;
    private readonly IAudioCaptureControl? _audioControl;
    private readonly IScreenCaptureControl? _screenControl;
    private readonly DemandGate _audioDemand;
    private readonly DemandGate _screenDemand;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly RgbColor[] _frame;
    private readonly LinearRgba[] _linearFrame;
    private readonly LinearRgba[] _lastLinearFrame;
    private readonly LinearRgba[] _hwFrame; // 帧循环拷贝、硬件线程发送的独立缓冲
    private readonly LinearRgba[] _lastSubmittedFrame; // _hwGate，上次实际下发内容
    private readonly ConcurrentQueue<(int Led, bool Pressed, double Time)> _inputQueue = new();
    private readonly object _firmwareGate = new();
    private readonly Channel<LightingState>? _statePersist;
    private readonly Task? _statePersistTask;
    private readonly CancellationTokenSource? _persistCts;
    private readonly object _gate = new(); // 仅内存态：状态、引擎、帧缓冲、调度标志
    private readonly object _hwGate = new(); // 仅硬件：键盘/管线启停与帧写入
    private readonly object _calibrationFlashGate = new(); // 保护闪烁任务创建与读取的原子性
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _loopCts = new();
    private readonly FrameBudgetSampler _frameBudget = new();
    private readonly PowerStateDebouncer _powerDebounce = new(8.0);
    private bool _inputBlocked; // 帧循环轮询
    private readonly KeyCalibrationSession _calibration = new();
    private int _calibrationGeneration; // 校准会话代数，终止或重启时递增以作废在途写入
    private Task? _calibrationFlashTask; // 校准槽位闪烁后台任务

    private LightingState _state;
    private ILightingDevice? _device; // _hwGate
    private Task? _loopTask;
    private double _nextFrame;
    private bool _hardwareSuspended; // _hwGate
    private bool _hardwareFaulted; // _hwGate
    private bool _startFailLogged; // _hwGate
    private volatile bool _softwareOutput; // _hwGate 写；帧循环无锁只读，用于判定软件流尚未建立
    private bool _recoveryNeeded; // _hwGate
    private bool _recoveryImmediate; // _hwGate，设备到达触发的恢复首档用短延迟
    private bool _recoveryRunning; // _hwGate
    private Task? _recoveryTask; // _hwGate
    private int _hardwareGeneration; // _hwGate，宿主显式 Attach/Detach 时递增
    private volatile RunMode _runModeSnapshot;
    private volatile bool _useGlobalInputSnapshot;
    private volatile bool _stopping;
    private bool _idleActive;
    private LightingState? _idleSnapshot;
    private int _frameNowRequested;
    private int _hardwareEpoch; // 附加/卸载/恢复重建时递增
    private int _lastHardwareEpoch; // _gate
    private bool _hasLastFrame; // _gate
    private bool _forceFrame; // _gate，一次性强制下发
    private bool _demandActive; // _gate
    private bool _hwPending; // 帧循环，已拷贝待下发的硬件帧（被节流时保留）
    private bool _hasSubmittedFrame; // _hwGate
    private double _lastSubmitTime; // _hwGate

    public TopLapRgbRuntime(TopLapRgbRuntimeOptions options)
    {
        _layout = options.Layout;
        _calibrationLayout = options.Layout;
        _keyOverrideStore = options.KeyOverrideStore ?? KeyOverrideStore.Default;
        _state = options.State;
        _firmware = options.Firmware ?? options.Device?.Firmware ?? NullFirmwareController.Instance;
        _device = options.Device;
        _rawInput = options.RawInput;
        _inputStatus = options.InputStatus ?? options.RawInput;
        _injectedKeySource = options.AcpiKeyEvents;
        _injectedGlobalHotkeySource = options.GlobalHotkeyEvents;
        var hotkeyConfig = options.Hotkeys?.Normalize();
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
        _frameDemand = options.FrameDemand;
        _hardwareRecoverer = options.HardwareRecoverer;
        _audioControl = options.Audio as IAudioCaptureControl;
        _screenControl = options.Screen as IScreenCaptureControl;
        if (_power != null) _state.PowerEnv = _power.Current;
        NormalizeState(_state);
        _runModeSnapshot = _state.RunMode;
        _useGlobalInputSnapshot = _state.UseGlobalInput;
        _engine = new LightingEngine(_layout, options.Audio, options.Screen, options.Telemetry);
        _engine.ApplyState(_state);
        _audioDemand = new DemandGate("音频采集", () => _audioControl!.StartRecording(), () => _audioControl!.StopRecording(), Report, () => SignalSourceReleaseGrace);
        _screenDemand = new DemandGate("屏幕采样", () => _screenControl!.StartSampling(), () => _screenControl!.StopSampling(), Report, () => SignalSourceReleaseGrace);
        _frame = new RgbColor[_layout.Leds.Length];
        _linearFrame = new LinearRgba[_layout.Leds.Length];
        _lastLinearFrame = new LinearRgba[_layout.Leds.Length];
        _hwFrame = new LinearRgba[_layout.Leds.Length];
        _lastSubmittedFrame = new LinearRgba[_layout.Leds.Length];
        if (options.StatePersistAsync is { } persist)
        {
            _statePersist = Channel.CreateUnbounded<LightingState>(new UnboundedChannelOptions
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
        SyncSignalSources();
    }

    public KeyboardLayout Layout => _layout;
    public IFirmwareController Firmware => _firmware;
    public IReadOnlyList<LightEffect> Effects { get; } = EffectCatalog.CreateAll();
    internal Func<TimeSpan, CancellationToken, Task>? RecoveryDelay { get; set; }
    internal TimeSpan SignalSourceReleaseGrace { get; set; } = TimeSpan.FromSeconds(20);

    public event Action<ReadOnlyMemory<RgbColor>>? FrameRendered;
    public event Action<LightingState>? StateChanged;
    public event Action<string>? StateDirty;
    public event Action<CalibrationEventSnapshot>? CalibrationChanged;
    public event Action<bool>? SoftwareOutputChanged;
    public event Action<int>? HardwareBrightnessChanged;
    public event Action? ExternalControlDetected;
    public event Action<string>? Log;

    public bool HardwareAttached
    {
        get
        {
            lock (_hwGate) return _device != null;
        }
    }

    public bool HardwareFaulted
    {
        get
        {
            lock (_hwGate) return _hardwareFaulted;
        }
    }

    public string? DeviceDriverId
    {
        get
        {
            lock (_hwGate) return _device?.DriverId;
        }
    }

    public string? DeviceKey
    {
        get
        {
            lock (_hwGate) return _device?.Key.Value;
        }
    }

    public LightingState GetStateSnapshot()
    {
        lock (_gate) return CloneState(_state);
    }

    public FirmwareOperationStatus SwitchFirmwarePreset(string presetId, bool persist)
    {
        var firmware = _firmware;
        lock (_firmwareGate)
        {
            var fwState = firmware.State;
            if (!fwState.Supported || firmware is NullFirmwareController)
                return FirmwareOperationStatus.Unavailable;
            if (!fwState.Presets.Any(p => string.Equals(p.Id, presetId, StringComparison.Ordinal)))
                return FirmwareOperationStatus.PresetNotFound;
            if (persist && !fwState.CanWritePersist)
                return FirmwareOperationStatus.PersistUnavailable;
            return ExecuteFirmwareWrite(() => firmware.SwitchPreset(presetId, persist), "preset");
        }
    }

    public FirmwareOperationStatus SaveFirmwareFrame(bool persist)
    {
        var firmware = _firmware;
        lock (_firmwareGate)
        {
            var fwState = firmware.State;
            ILightingDevice? device;
            lock (_hwGate) device = _device;
            if (!fwState.Supported || device == null)
                return FirmwareOperationStatus.Unavailable;
            if (persist && !fwState.CanWritePersist)
                return FirmwareOperationStatus.PersistUnavailable;
            var frame = SnapshotSoftwareFrame();
            if (frame == null) return FirmwareOperationStatus.Failed;
            return ExecuteFirmwareWrite(() => device.SaveStaticFrame(frame, persist), "save");
        }
    }

    public void NotifyHardwareChanged()
    {
        lock (_hwGate)
        {
            if (_stopping || _hardwareRecoverer == null || _hardwareSuspended || _recoveryRunning) return;
            _recoveryNeeded = true;
            _recoveryImmediate = true;
        }
        RequestWake();
    }

    private LinearRgba[]? SnapshotSoftwareFrame()
    {
        var pixels = new LinearRgba[_linearFrame.Length];
        lock (_gate)
        {
            if (_stopping) return null;
            _engine.RenderSnapshotLinear(_clock.Elapsed.TotalSeconds, pixels);
        }
        return pixels;
    }

    private FirmwareOperationStatus ExecuteFirmwareWrite(Func<bool> write, string dirtyReason)
    {
        RunMode previousMode;
        lock (_gate)
        {
            if (_stopping) return FirmwareOperationStatus.Failed;
            previousMode = _state.RunMode;
            if (previousMode != RunMode.FirmwareNative)
            {
                _state.RunMode = RunMode.FirmwareNative;
                _runModeSnapshot = RunMode.FirmwareNative;
                _idleActive = false;
                _idleSnapshot = null;
            }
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
        LightingState changed;
        lock (_gate)
        {
            _engine.ApplyState(_state);
            changed = CloneState(_state);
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
            _state.RunMode = previousMode;
            _runModeSnapshot = previousMode;
            _engine.ApplyState(_state);
        }
        if (resumeSoftware) ApplyHardwareMode(RunMode.ActiveSoftware);
        SyncSignalSources();
        RequestWake();
    }

    public void Start()
    {
        if (_rawInput != null)
        {
            _rawInput.KeyChanged += OnRawKeyChanged;
            _rawInput.RawKeyEvent += OnRawKeyEvent;
        }
        StartHotkeys();
        _loopTask = Task.Run(() => FrameLoopAsync(_loopCts.Token));
        bool hasHardware;
        lock (_hwGate) hasHardware = _device != null;
        Log?.Invoke($"runtime layout={_layout.Id} hardware={(hasHardware ? "user" : "none")}");
        RequestWake();
    }

    internal WmiAcpiKeyEventSource? OwnedKeySource => _ownedKeySource;
    internal Win32GlobalHotkeySource? OwnedGlobalHotkeySource => _ownedGlobalHotkeySource;

    public void ApplyState(LightingState next)
    {
        LightingState changed;
        bool modeChanged;
        RunMode mode;
        lock (_gate)
        {
            NormalizeState(next);
            // PowerEnv 与 HwCap 由电源/硬件事件驱动，不接受客户端覆盖。
            next.PowerEnv = _state.PowerEnv;
            next.HwCap = _state.HwCap;
            // LastUsedPort 仅由服务端在绑定端口后记录，不接受客户端覆盖。
            next.LastUsedPort = _state.LastUsedPort;
            modeChanged = next.RunMode != _state.RunMode;
            bool inputDisabled = _state.UseGlobalInput && !next.UseGlobalInput;
            _state = next;
            _runModeSnapshot = next.RunMode;
            _useGlobalInputSnapshot = next.UseGlobalInput;
            _idleActive = false;
            _idleSnapshot = null;
            _engine.ApplyState(next);
            _engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
            if (inputDisabled) _engine.ReleaseAll();
            mode = next.RunMode;
            changed = CloneState(_state);
        }
        if (modeChanged) ApplyHardwareMode(mode);
        SyncSignalSources();
        RequestFrameNow();
        StateChanged?.Invoke(changed);
        EnqueueStatePersist(changed);
    }

    /// <summary>记录本次实际绑定的端口，供下次启动优先复用；不广播状态。</summary>
    public void RecordLastUsedPort(int port)
    {
        if (port == 0 || !IsValidPort(port)) return;
        LightingState changed;
        lock (_gate)
        {
            if (_state.LastUsedPort == port) return;
            _state.LastUsedPort = port;
            changed = CloneState(_state);
        }
        EnqueueStatePersist(changed);
    }

    private void SyncSignalSources()
    {
        bool software;
        bool idle;
        bool audioActive;
        bool screenActive;
        bool suspended;
        lock (_gate)
        {
            software = !_stopping && _state.RunMode == RunMode.ActiveSoftware;
            idle = _idleActive;
            audioActive = _engine.AudioConsumersActive;
            screenActive = _engine.ScreenConsumersActive;
        }
        lock (_hwGate) suspended = _hardwareSuspended;
        bool active = software && !idle && !suspended;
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
            _engine.NotifyUserActivity(time);
            if (input.Led == InputReleaseAll)
            {
                _engine.ReleaseAll();
                continue;
            }
            if (input.Led == InputActivityOnly) continue;
            if (input.Pressed) _engine.Trigger(input.Led, time);
            else _engine.Release(input.Led, time);
        }
    }

    public void SuspendOutput()
    {
        List<string>? reports = null;
        _rawInput?.ClearPressed();
        var stoppedCalibration = StopCalibrationSession();
        lock (_hwGate)
        {
            _hardwareSuspended = true;
            StopHardwareLocked(handBack: true, ref reports);
        }
        _audioDemand.ReleaseNow();
        _screenDemand.ReleaseNow();
        if (stoppedCalibration != null) CalibrationChanged?.Invoke(stoppedCalibration);
        FlushReports(reports);
        RequestWake();
    }

    public bool ResumeOutput()
    {
        _rawInput?.ClearPressed();
        bool resumed = false;
        lock (_hwGate)
        {
            if (_stopping || !_hardwareSuspended) return false;
            _hardwareSuspended = false;
            if (_hardwareRecoverer != null) _recoveryNeeded = true;
            resumed = true;
        }
        if (resumed)
        {
            SyncSignalSources();
            RequestWake();
        }
        return true;
    }

    public void DetachHardware()
    {
        List<string>? reports = null;
        var stoppedCalibration = StopCalibrationSession();
        lock (_hwGate)
        {
            if (!_hardwareSuspended) StopHardwareLocked(handBack: true, ref reports);
            _hardwareSuspended = true;
            _device = null;
            _hardwareFaulted = false;
            _startFailLogged = false;
            _recoveryNeeded = false;
            _recoveryImmediate = false;
            _hardwareGeneration++;
            InvalidateSubmittedFrameLocked();
            Interlocked.Increment(ref _hardwareEpoch);
        }
        if (stoppedCalibration != null) CalibrationChanged?.Invoke(stoppedCalibration);
        FlushReports(reports);
        SyncSignalSources();
        RequestWake();
    }

    public void AttachHardware(ILightingDevice? device)
    {
        RunMode mode;
        lock (_gate) mode = _state.RunMode;
        lock (_hwGate)
        {
            _device = device;
            _hardwareSuspended = false;
            _hardwareFaulted = false;
            _startFailLogged = false;
            _recoveryNeeded = false;
            _recoveryImmediate = false;
            _hardwareGeneration++;
            InvalidateSubmittedFrameLocked();
            Interlocked.Increment(ref _hardwareEpoch);
        }
        if (mode == RunMode.ActiveSoftware) RequestFrameNow();
        else RequestWake();
        SyncSignalSources();
    }

    public async Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
        }
        _loopCts.Cancel();
        if (_loopTask != null)
        {
            try { await _loopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        if (_rawInput != null)
        {
            _rawInput.KeyChanged -= OnRawKeyChanged;
            _rawInput.RawKeyEvent -= OnRawKeyEvent;
        }
        StopCalibration();
        await StopHotkeysAsync().ConfigureAwait(false);
        _audioDemand.Dispose();
        _screenDemand.Dispose();
        Task? recovery;
        lock (_hwGate) recovery = _recoveryTask;
        if (recovery != null)
        {
            try { await recovery.ConfigureAwait(false); }
            catch { }
        }
        StopHardware(handBack: true);
        await DrainStatePersistAsync().ConfigureAwait(false);
        _loopCts.Dispose();
        _wake.Dispose();
        _hotkeyGate.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task FrameLoopAsync(CancellationToken token)
    {
        double nextPoll = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!RunCycle(ref nextPoll, out double delaySeconds)) break;
                int delayMs = (int)Math.Ceiling(delaySeconds * 1000);
                if (delayMs < 1) delayMs = 1;
                await _wake.WaitAsync(delayMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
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
            LightingState? polledState = null;
            bool powerEdge = false;
            lock (_gate)
            {
                if (_stopping) return false;
                if (activity) _engine.NotifyUserActivity(now);
                if (_power != null)
                {
                    var applied = _powerDebounce.Observe(_power.Current, _state.PowerEnv, now);
                    if (applied is { } env)
                    {
                        _state.PowerEnv = env;
                        if (_idleSnapshot != null) _idleSnapshot.PowerEnv = env;
                        _engine.ApplyState(_state);
                        polledState = CloneState(_state);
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
            RunDeviceMaintenance();
            now = _clock.Elapsed.TotalSeconds;
        }

        bool demand = _frameDemand == null || _frameDemand();
        bool hasSink = demand && FrameRendered != null;
        bool hardwareReady;
        IDeviceIdleControl? idleControl;
        lock (_hwGate)
        {
            hardwareReady = _device != null && !_hardwareSuspended && !_hardwareFaulted;
            idleControl = _device as IDeviceIdleControl;
        }

        bool calibrationActive = _calibration.IsActive;
        bool submit = false;
        bool emit = false;
        bool recorded = false;
        bool enterIdleSleep = false;
        bool wokeFromIdle = false;
        bool idleToggled = false;
        double frameStartMs = 0;
        double frameMs = 0;
        double minSubmitInterval = 0.1;
        lock (_gate)
        {
            if (_stopping) return false;
            if (Volatile.Read(ref _frameNowRequested) != 0)
            {
                Interlocked.Exchange(ref _frameNowRequested, 0);
                _nextFrame = 0;
                _forceFrame = true;
            }
            bool demandEdge = demand && !_demandActive;
            _demandActive = demand;
            if (demandEdge) _forceFrame = true;
            bool hasHardwareOutput = hardwareReady && _state.RunMode == RunMode.ActiveSoftware;
            minSubmitInterval = 1.0 / Math.Max(1, _engine.EffectiveFps);
            if (!hasSink && !hasHardwareOutput)
            {
                _nextFrame = 0;
                _hwPending = false;
                delaySeconds = ComputeDelay(now, nextPoll, pollOnly: true);
                return true;
            }
            if (!_inputBlocked && !calibrationActive && _engine.IsIdleAt(now))
            {
                if (_idleActive)
                {
                    if (!hasHardwareOutput) _hwPending = false;
                    delaySeconds = ComputeDelay(now, nextPoll, pollOnly: true);
                    if (!_hwPending) return true;
                }
                else
                {
                    _idleActive = true;
                    idleToggled = true;
                    _idleSnapshot = CloneState(_state);
                    _nextFrame = 0;
                    // 进入空闲只写一次全黑熄屏帧，之后停写直到检测到用户活动。
                    _engine.Render(now, _frame, _linearFrame);
                    _linearFrame.AsSpan().CopyTo(_lastLinearFrame);
                    _hasLastFrame = true;
                    _forceFrame = false;
                    if (hasHardwareOutput)
                    {
                        _linearFrame.AsSpan().CopyTo(_hwFrame);
                        _hwPending = true;
                        _lastHardwareEpoch = Volatile.Read(ref _hardwareEpoch);
                        enterIdleSleep = idleControl != null;
                    }
                    else
                    {
                        _hwPending = false;
                    }
                    submit = hasHardwareOutput && !enterIdleSleep;
                    emit = hasSink;
                    delaySeconds = ComputeDelay(now, nextPoll, pollOnly: true);
                }
            }
            else
            {
                if (_idleActive)
                {
                    _idleActive = false;
                    idleToggled = true;
                    wokeFromIdle = true;
                    var snapshot = _idleSnapshot;
                    _idleSnapshot = null;
                    if (snapshot != null)
                    {
                        snapshot.PowerEnv = _state.PowerEnv;
                        _state = snapshot;
                        _runModeSnapshot = _state.RunMode;
                        _useGlobalInputSnapshot = _state.UseGlobalInput;
                        _engine.ApplyState(_state);
                        _engine.NotifyUserActivity(now);
                    }
                    _nextFrame = 0;
                }
                if (_nextFrame > 0 && now < _nextFrame)
                {
                    delaySeconds = ComputeDelay(now, nextPoll, pollOnly: false);
                    return true;
                }
                double interval = 1.0 / Math.Max(1, _engine.EffectiveFps);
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
                _engine.Render(now, _frame, _linearFrame);
                bool changed = !_hasLastFrame || !_linearFrame.AsSpan().SequenceEqual(_lastLinearFrame);
                if (changed)
                {
                    _linearFrame.AsSpan().CopyTo(_lastLinearFrame);
                    _hasLastFrame = true;
                }
                int hardwareEpoch = Volatile.Read(ref _hardwareEpoch);
                bool hardwareForced = hasHardwareOutput
                    && (!_softwareOutput || hardwareEpoch != _lastHardwareEpoch);
                bool forced = _forceFrame || hardwareForced;
                _forceFrame = false;
                if (!hasHardwareOutput) _hwPending = false;
                if (changed || forced)
                {
                    if (hasHardwareOutput)
                    {
                        _linearFrame.AsSpan().CopyTo(_hwFrame);
                        _hwPending = true;
                        _lastHardwareEpoch = hardwareEpoch;
                    }
                    submit = hasHardwareOutput;
                    emit = hasSink;
                }
                recorded = true;
                delaySeconds = ComputeDelay(now, nextPoll, pollOnly: false);
            }
        }

        if (idleToggled) SyncSignalSources();

        if (enterIdleSleep && idleControl != null && !_calibration.IsActive)
        {
            if (TryEnterDeviceIdleSleep(idleControl))
            {
                _hwPending = false;
                submit = false;
            }
            else
            {
                submit = _hwPending;
            }
        }
        if (wokeFromIdle) WakeDeviceFromIdle();

        if (_calibration.CheckTimeout(out var expiredCal) && expiredCal != null)
        {
            InvalidateCalibrationWrites();
            WaitCalibrationFlash();
            RestoreAfterCalibration();
            CalibrationChanged?.Invoke(expiredCal);
            Log?.Invoke("键位校准已超过 5 分钟无操作，已自动退出并恢复灯效");
        }

        if (_calibration.IsActive)
        {
            submit = false;
            _hwPending = false;
        }

        if (submit || _hwPending)
        {
            if (SubmitHardware(minSubmitInterval)) _hwPending = false;
        }
        if (recorded) frameMs = _clock.Elapsed.TotalMilliseconds - frameStartMs;
        // FrameRendered 同步消费：回调返回前帧循环不会覆写 _frame。
        if (emit) FrameRendered?.Invoke(_frame.AsMemory());
        if (recorded)
        {
            _frameBudget.Record(now, frameMs, hasSink);
            string? budgetReport = _frameBudget.TakeReport(now, force: false);
            if (budgetReport != null) Report(budgetReport);
        }
        return true;
    }

    private double ComputeDelay(double now, double nextPoll, bool pollOnly)
    {
        double wakeAt = nextPoll;
        if (!pollOnly && _nextFrame > 0 && _nextFrame < wakeAt) wakeAt = _nextFrame;
        double delay = wakeAt - now;
        if (delay < 0.001) return 0.001;
        return delay > PollIntervalSeconds ? PollIntervalSeconds : delay;
    }

}
