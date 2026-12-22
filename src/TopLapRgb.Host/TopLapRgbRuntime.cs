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
}

/// <summary>无头运行时：管理引擎、帧循环、硬件与信号源安全交接，不依赖 ASP.NET Core。</summary>
public sealed class TopLapRgbRuntime : IAsyncDisposable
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
    private readonly object _audioGate = new(); // 串行化音频采集启停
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
        if (_power != null) _state.PowerEnv = _power.Current;
        NormalizeState(_state);
        _runModeSnapshot = _state.RunMode;
        _useGlobalInputSnapshot = _state.UseGlobalInput;
        _engine = new LightingEngine(_layout, options.Audio, options.Screen, options.Telemetry);
        _engine.ApplyState(_state);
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
        SyncAudioRecording();
    }

    public KeyboardLayout Layout => _layout;
    public IFirmwareController Firmware => _firmware;
    public IReadOnlyList<LightEffect> Effects { get; } = EffectCatalog.CreateAll();
    internal Func<TimeSpan, CancellationToken, Task>? RecoveryDelay { get; set; }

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
        SyncAudioRecording();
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
        SyncAudioRecording();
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

    private void SyncAudioRecording()
    {
        var control = _audioControl;
        if (control == null) return;
        lock (_audioGate)
        {
            bool active;
            lock (_gate) active = _engine.AudioConsumersActive;
            try
            {
                if (active)
                {
                    if (!control.IsRecording) control.StartRecording();
                }
                else if (control.IsRecording)
                {
                    control.StopRecording();
                }
            }
            catch (Exception ex)
            {
                Report("音频采集切换失败：" + ex.GetType().Name + " " + ex.Message);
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
        if (stoppedCalibration != null) CalibrationChanged?.Invoke(stoppedCalibration);
        FlushReports(reports);
        RequestWake();
    }

    public bool ResumeOutput()
    {
        _rawInput?.ClearPressed();
        lock (_hwGate)
        {
            if (_stopping || !_hardwareSuspended) return false;
            _hardwareSuspended = false;
            if (_hardwareRecoverer != null) _recoveryNeeded = true;
        }
        RequestWake();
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

    private bool SubmitHardware(double minInterval)
    {
        WakeDeviceFromIdle();
        List<string>? reports = null;
        bool resolved;
        lock (_hwGate)
        {
            resolved = SubmitHardwareLocked(minInterval, ref reports);
        }
        FlushReports(reports);
        TryStartRecovery();
        return resolved;
    }

    private void TryStartRecovery()
    {
        bool start;
        bool immediate;
        lock (_hwGate)
        {
            start = _recoveryNeeded;
            immediate = _recoveryImmediate;
            _recoveryNeeded = false;
            _recoveryImmediate = false;
        }
        if (start) StartRecovery(immediate);
    }

    /// <summary>返回 true 表示本次提交已解决（写入、脏帧跳过或无需硬件）；false 表示被最小间隔节流，待下帧重试。</summary>
    private bool SubmitHardwareLocked(double minInterval, ref List<string>? reports)
    {
        if (_device == null) return true;
        if (_calibration.IsActive) return true;
        if (_runModeSnapshot != RunMode.ActiveSoftware || _hardwareSuspended || _hardwareFaulted) return true;
        try
        {
            if (_device.Faulted)
            {
                StopHardwareWithoutHandBackLocked();
                return true;
            }
            if (!_device.SoftwareStreaming)
            {
                if (!_device.BeginSoftwareStreaming())
                {
                    if (_device.Faulted)
                    {
                        StopHardwareWithoutHandBackLocked();
                        return true;
                    }
                    if (!_startFailLogged)
                    {
                        _startFailLogged = true;
                        AddReport(ref reports, "进入软件灯效模式失败，硬件输出已跳过");
                    }
                    return true;
                }
                InvalidateSubmittedFrameLocked();
                SetSoftwareOutputLocked(true);
            }
            else if (!_softwareOutput)
            {
                InvalidateSubmittedFrameLocked();
                SetSoftwareOutputLocked(true);
            }
            if (_hasSubmittedFrame && _hwFrame.AsSpan().SequenceEqual(_lastSubmittedFrame))
                return true;
            double submitAt = _clock.Elapsed.TotalSeconds;
            if (_hasSubmittedFrame && submitAt - _lastSubmitTime < minInterval)
                return false;
            if (!_device.SubmitFrame(_hwFrame))
            {
                AddReport(ref reports, "硬件帧写入失败，已停止硬件输出");
                StopHardwareWithoutHandBackLocked();
                return true;
            }
            _hwFrame.AsSpan().CopyTo(_lastSubmittedFrame);
            _hasSubmittedFrame = true;
            _lastSubmitTime = submitAt;
            return true;
        }
        catch (Exception ex)
        {
            AddReport(ref reports, "硬件帧写入异常：" + ex.GetType().Name + " " + ex.Message);
            StopHardwareWithoutHandBackLocked();
            return true;
        }
    }

    private void InvalidateSubmittedFrameLocked()
    {
        _hasSubmittedFrame = false;
        _lastSubmitTime = 0;
    }

    private void NotifyDevicePowerSourceChanged()
    {
        IDeviceMaintenance? maintenance;
        lock (_hwGate)
        {
            if (_stopping || _hardwareSuspended || _hardwareFaulted) return;
            maintenance = _device as IDeviceMaintenance;
        }
        if (maintenance == null) return;
        try { maintenance.NotifyPowerSourceChanged(); }
        catch (Exception ex) { Report("设备电源状态通知异常：" + ex.GetType().Name + " " + ex.Message); }
    }

    private void RunDeviceMaintenance()
    {
        IDeviceMaintenance? maintenance;
        lock (_hwGate)
        {
            if (_stopping || _calibration.IsActive || _hardwareSuspended || _hardwareFaulted) return;
            maintenance = _device as IDeviceMaintenance;
        }
        if (maintenance == null) return;
        DeviceMaintenanceResult result;
        int percent;
        try
        {
            result = maintenance.Maintain(out percent);
        }
        catch (Exception ex)
        {
            Report("设备维护异常：" + ex.GetType().Name + " " + ex.Message);
            return;
        }
        ApplyMaintenanceResult(maintenance, result, percent);
    }

    private void ApplyMaintenanceResult(IDeviceMaintenance maintenance, DeviceMaintenanceResult result, int percent)
    {
        if (result == DeviceMaintenanceResult.Ok) return;
        List<string>? reports = null;
        bool external = false;
        lock (_hwGate)
        {
            if (!ReferenceEquals(_device, maintenance)) return;
            switch (result)
            {
                case DeviceMaintenanceResult.ExternalControlDetected:
                    AddReport(ref reports, "检测到外部灯效接管");
                    external = true;
                    break;
                case DeviceMaintenanceResult.Disconnected:
                    AddReport(ref reports, "设备通道已断开，停止硬件输出");
                    StopHardwareWithoutHandBackLocked();
                    break;
                case DeviceMaintenanceResult.OutcomeUnknown:
                    AddReport(ref reports, "设备控制结果未知，已停止写入");
                    StopHardwareWithoutHandBackLocked();
                    break;
            }
        }
        FlushReports(reports);
        if (external) ExternalControlDetected?.Invoke();
        else if (result == DeviceMaintenanceResult.BrightnessChanged && percent >= 0)
            HardwareBrightnessChanged?.Invoke(percent);
    }

    private bool TryEnterDeviceIdleSleep(IDeviceIdleControl control)
    {
        bool slept;
        try { slept = control.TryEnterIdleSleep(); }
        catch (Exception ex)
        {
            Report("空闲熄灯异常：" + ex.GetType().Name + " " + ex.Message);
            slept = false;
        }
        List<string>? reports = null;
        lock (_hwGate)
        {
            if (!ReferenceEquals(_device, control) || _hardwareSuspended || _hardwareFaulted) return false;
            if (slept)
            {
                SetSoftwareOutputLocked(false);
                InvalidateSubmittedFrameLocked();
            }
            else if (_device.Faulted)
            {
                AddReport(ref reports, "空闲熄灯失败，已停止硬件输出");
                StopHardwareWithoutHandBackLocked();
            }
        }
        FlushReports(reports);
        return slept;
    }

    private void WakeDeviceFromIdle()
    {
        IDeviceIdleControl? control = null;
        lock (_hwGate)
        {
            if (_stopping || _hardwareSuspended || _hardwareFaulted) return;
            if (_device is IDeviceIdleControl idle && idle.IsIdleSleeping) control = idle;
        }
        if (control == null) return;
        bool woke;
        try { woke = control.ExitIdleSleep(); }
        catch (Exception ex)
        {
            Report("空闲唤醒恢复异常：" + ex.GetType().Name + " " + ex.Message);
            woke = false;
        }
        List<string>? reports = null;
        lock (_hwGate)
        {
            if (!ReferenceEquals(_device, control)) return;
            if (woke)
            {
                InvalidateSubmittedFrameLocked();
            }
            else
            {
                AddReport(ref reports, "空闲唤醒恢复失败，已停止硬件输出");
                StopHardwareWithoutHandBackLocked();
            }
        }
        FlushReports(reports);
    }

    /// <summary>写入失败后立即停写并隔离硬件，不再向可能已卡死的通道补写交还帧。</summary>
    private void StopHardwareWithoutHandBackLocked()
    {
        _hardwareFaulted = true;
        InvalidateSubmittedFrameLocked();
        if (_hardwareRecoverer != null && !_recoveryRunning) _recoveryNeeded = true;
        SetSoftwareOutputLocked(false);
    }

    private void StartRecovery(bool immediate = false)
    {
        if (_hardwareRecoverer == null) return;
        var token = _loopCts.Token;
        if (token.IsCancellationRequested) return;
        lock (_hwGate)
        {
            if (_recoveryRunning || token.IsCancellationRequested) return;
            _recoveryRunning = true;
            _recoveryTask = Task.Run(() => RecoveryLoopAsync(token, immediate), CancellationToken.None);
        }
    }

    private async Task RecoveryLoopAsync(CancellationToken token, bool immediateFirstProbe)
    {
        try
        {
            int startGeneration;
            lock (_hwGate) startGeneration = _hardwareGeneration;
            Report("硬件输出故障，启动自动恢复");
            string? lastError = null;
            bool exhausted = true;
            for (int attempt = 0; attempt < MaxRecoveryAttempts; attempt++)
            {
                if (token.IsCancellationRequested)
                {
                    exhausted = false;
                    break;
                }
                // 设备到达触发时首探用短延迟，失败后的退避档位仍从 2s 起
                int backoffIndex = immediateFirstProbe ? attempt - 1 : attempt;
                TimeSpan delay = backoffIndex < 0
                    ? ArrivalFirstProbeDelay
                    : RecoveryBackoff[Math.Min(backoffIndex, RecoveryBackoff.Length - 1)];
                await DelayRecoveryAsync(delay, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    exhausted = false;
                    break;
                }
                ILightingDevice? previous;
                lock (_hwGate)
                {
                    if (_hardwareSuspended || startGeneration != _hardwareGeneration)
                    {
                        exhausted = false;
                        return;
                    }
                    previous = _device;
                }
                HardwareRecoveryResult? result = null;
                try
                {
                    result = _hardwareRecoverer!(previous);
                }
                catch (Exception ex)
                {
                    lastError = ex.GetType().Name + " " + ex.Message;
                }
                if (result is { Device: not null })
                {
                    bool accepted = false;
                    ILightingDevice? replaced = null;
                    lock (_hwGate)
                    {
                        if (!token.IsCancellationRequested && !_hardwareSuspended && startGeneration == _hardwareGeneration)
                        {
                            replaced = _device;
                            _device = result.Device;
                            _hardwareFaulted = false;
                            _startFailLogged = false;
                            _recoveryNeeded = false;
                            _recoveryImmediate = false;
                            InvalidateSubmittedFrameLocked();
                            Interlocked.Increment(ref _hardwareEpoch);
                            accepted = true;
                        }
                    }
                    if (!accepted)
                    {
                        result.Device.Dispose();
                        exhausted = false;
                        return;
                    }
                    if (!ReferenceEquals(replaced, result.Device)) replaced?.Dispose();
                    _rawInput?.ClearPressed();
                    Report("硬件已恢复");
                    RunMode mode;
                    lock (_gate) mode = _state.RunMode;
                    if (mode == RunMode.ActiveSoftware) RequestFrameNow();
                    else RequestWake();
                    return;
                }
            }
            if (exhausted && !token.IsCancellationRequested)
                Report($"硬件自动恢复失败（已尝试 {MaxRecoveryAttempts} 次），保留故障态" + (lastError != null ? "：" + lastError : ""));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            lock (_hwGate) _recoveryRunning = false;
        }
    }

    private Task DelayRecoveryAsync(TimeSpan delay, CancellationToken token)
    {
        var custom = RecoveryDelay;
        return custom != null ? custom(delay, token) : Task.Delay(delay, token);
    }

    private bool ApplyHardwareMode(RunMode mode)
    {
        List<string>? reports = null;
        bool frameNow = false;
        bool ok = true;
        lock (_hwGate)
        {
            _hardwareFaulted = false;
            _startFailLogged = false;
            if (_device != null)
            {
                if (mode == RunMode.ActiveSoftware)
                {
                    if (!_hardwareSuspended) frameNow = true;
                }
                else
                {
                    ok = StopHardwareLocked(handBack: true, ref reports);
                }
            }
        }
        FlushReports(reports);
        if (frameNow) RequestFrameNow();
        return ok;
    }

    private void StopHardware(bool handBack)
    {
        List<string>? reports = null;
        lock (_hwGate) StopHardwareLocked(handBack, ref reports);
        FlushReports(reports);
    }

    private bool StopHardwareLocked(bool handBack, ref List<string>? reports)
    {
        bool ok = true;
        bool wasStreaming = _softwareOutput || (_device?.SoftwareStreaming ?? false);
        if (_device != null && wasStreaming)
        {
            if (handBack && _device.Faulted)
            {
                AddReport(ref reports, "设备通道已失效，跳过交还固件写入");
                handBack = false;
                ok = false;
            }
            try
            {
                if (handBack)
                {
                    if (!_device.HandBackToFirmware())
                    {
                        AddReport(ref reports, "交还固件失败，键盘可能仍处于自定义帧模式");
                        ok = false;
                    }
                }
                else if (!_device.Faulted)
                {
                    _device.StopSoftwareStreaming();
                }
            }
            catch (Exception ex)
            {
                AddReport(ref reports, "交还固件异常：" + ex.GetType().Name + " " + ex.Message);
                ok = false;
            }
        }
        SetSoftwareOutputLocked(false);
        InvalidateSubmittedFrameLocked();
        return ok;
    }

    // SoftwareOutputChanged 在 _hwGate 内同步触发：必须先于首帧提交（MRT 门控依赖），此时已脱离 _gate。
    private void SetSoftwareOutputLocked(bool active)
    {
        if (_softwareOutput == active) return;
        _softwareOutput = active;
        SoftwareOutputChanged?.Invoke(active);
    }

    private static void AddReport(ref List<string>? reports, string message) =>
        (reports ??= new List<string>()).Add(message);

    private void FlushReports(List<string>? reports)
    {
        if (reports == null) return;
        foreach (string message in reports) Report(message);
    }

    private void RequestWake()
    {
        try
        {
            if (_wake.CurrentCount == 0) _wake.Release();
        }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    private void RequestFrameNow()
    {
        Interlocked.Exchange(ref _frameNowRequested, 1);
        RequestWake();
    }

    private void EnqueueStatePersist(LightingState state)
    {
        var channel = _statePersist;
        if (channel != null) channel.Writer.TryWrite(CloneState(state));
    }

    private async Task PersistStateLoopAsync(ChannelReader<LightingState> reader,
        Func<LightingState, CancellationToken, Task> persist, CancellationToken token)
    {
        try
        {
            while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                if (!reader.TryRead(out var state)) continue;
                while (reader.TryRead(out var newer)) state = newer;
                try
                {
                    await persist(state, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Report("状态落盘失败：" + ex.GetType().Name + " " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Report("状态落盘任务异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private async Task DrainStatePersistAsync()
    {
        var task = _statePersistTask;
        if (task == null) return;
        _statePersist!.Writer.TryComplete();
        try
        {
            await task.WaitAsync(TimeSpan.FromMilliseconds(StatePersistShutdownTimeoutMs)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _persistCts?.Cancel();
            Report("状态落盘关闭超时，已取消等待");
            return;
        }
        catch (Exception ex)
        {
            Report("状态落盘任务异常：" + ex.GetType().Name + " " + ex.Message);
        }
        if (task.IsCompleted) _persistCts?.Dispose();
    }

    private void StartHotkeys()
    {
        _hotkeyGate.Wait();
        try
        {
            StartHotkeysCore();
        }
        finally
        {
            _hotkeyGate.Release();
        }
    }

    private void StartHotkeysCore()
    {
        var config = _hotkeyConfig;
        if (config is not { Enabled: true }) return;
        var actions = _hotkeyActions;
        if (actions.Count > 0)
        {
            IAcpiKeyEventSource source;
            if (_injectedKeySource != null)
            {
                source = _injectedKeySource;
            }
            else
            {
                var owned = new WmiAcpiKeyEventSource(Report);
                _ownedKeySource = owned;
                source = owned;
            }
            foreach (int code in actions.Keys)
            {
                try { _hotkeySubscriptions.Add(source.Subscribe(code, HandleAcpiKeyCode)); }
                catch (Exception ex)
                {
                    Report("订阅 ACPI 热键失败：" + ex.GetType().Name + " " + ex.Message);
                }
            }
            if (_ownedKeySource != null) _ownedKeySource.Start();
        }
        var globalBindings = config.GlobalBindings;
        if (globalBindings is not { Count: > 0 }) return;
        IGlobalHotkeySource globalSource;
        if (_injectedGlobalHotkeySource != null)
        {
            globalSource = _injectedGlobalHotkeySource;
        }
        else
        {
            var owned = new Win32GlobalHotkeySource(Report);
            _ownedGlobalHotkeySource = owned;
            globalSource = owned;
        }
        try { globalSource.Start(); }
        catch (Exception ex)
        {
            Report("启动全局热键源失败：" + ex.GetType().Name + " " + ex.Message);
        }
        foreach (var binding in globalBindings)
        {
            var action = binding.Action;
            try
            {
                var subscription = globalSource.Subscribe(binding.Modifiers, binding.VirtualKey, () => HandleGlobalHotkey(action));
                if (subscription == null)
                {
                    Report($"全局热键注册失败，已跳过（modifiers={binding.Modifiers}，vk={binding.VirtualKey}，action={action}）");
                    continue;
                }
                _globalHotkeySubscriptions.Add(subscription);
                Report($"全局热键已注册（modifiers={binding.Modifiers}，vk={binding.VirtualKey}，action={action}）");
            }
            catch (Exception ex)
            {
                Report($"订阅全局热键失败（modifiers={binding.Modifiers}，vk={binding.VirtualKey}）：{ex.GetType().Name} {ex.Message}");
            }
        }
    }

    public HotkeyConfig GetHotkeys() => _hotkeyConfig ?? new HotkeyConfig
    {
        Enabled = false,
        BrightnessStepPercent = HotkeyConfig.DefaultBrightnessStepPercent,
        Bindings = [],
    };

    public async Task<HotkeyConfig> ApplyHotkeysAsync(HotkeyConfig? config)
    {
        var normalized = (config ?? HotkeyConfig.CreateDefault()).Normalize();
        await _hotkeyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopHotkeysCoreAsync().ConfigureAwait(false);
            var actions = new Dictionary<int, HotkeyAction>();
            if (normalized.Enabled)
            {
                foreach (var binding in normalized.Bindings ?? [])
                    actions[binding.Code] = binding.Action;
            }
            _hotkeyConfig = normalized;
            _hotkeyActions = actions;
            if (!_stopping) StartHotkeysCore();
        }
        finally
        {
            _hotkeyGate.Release();
        }
        Report(normalized.Enabled
            ? $"热键配置已更新：启用 {normalized.Bindings?.Count ?? 0} 项，步长 {normalized.BrightnessStepPercent}%"
            : "热键配置已更新：已关闭");
        return normalized;
    }

    private async Task StopHotkeysAsync()
    {
        await _hotkeyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopHotkeysCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _hotkeyGate.Release();
        }
    }

    private async Task StopHotkeysCoreAsync()
    {
        foreach (var subscription in _hotkeySubscriptions)
        {
            try { subscription.Dispose(); }
            catch { }
        }
        _hotkeySubscriptions.Clear();
        var owned = _ownedKeySource;
        if (owned != null)
        {
            try { await owned.DisposeAsync().ConfigureAwait(false); }
            catch { }
            _ownedKeySource = null;
        }
        foreach (var subscription in _globalHotkeySubscriptions)
        {
            try { subscription.Dispose(); }
            catch { }
        }
        _globalHotkeySubscriptions.Clear();
        var ownedGlobal = _ownedGlobalHotkeySource;
        if (ownedGlobal != null)
        {
            try { await ownedGlobal.DisposeAsync().ConfigureAwait(false); }
            catch { }
            _ownedGlobalHotkeySource = null;
        }
    }

    internal void HandleAcpiKeyCode(int code)
    {
        if (!_hotkeyActions.TryGetValue(code, out var action)) return;
        var config = _hotkeyConfig;
        if (config == null) return;
        switch (action)
        {
            case HotkeyAction.RestoreSoftware:
            case HotkeyAction.RestoreAndNextEffect:
                HandleAcpiRestoreKey(code, action);
                return;
            case HotkeyAction.BrightnessDown:
            case HotkeyAction.BrightnessUp:
                break;
            default:
                return;
        }
        int currentPercent;
        int nextPercent;
        LightingState next;
        lock (_gate)
        {
            if (_stopping) return;
            currentPercent = (int)Math.Round(Math.Clamp(_state.Brightness, 0, 1) * 100);
            nextPercent = NextBrightnessPercent(currentPercent, action, config.BrightnessStepPercent);
            next = CloneState(_state);
            next.Brightness = nextPercent / 100.0;
        }
        CompleteAcpiHotkey(next, $"ACPI 热键 {code}：亮度 {currentPercent}% → {nextPercent}%");
    }

    private void HandleAcpiRestoreKey(int code, HotkeyAction action)
    {
        LightingState next;
        string message;
        lock (_gate)
        {
            if (_stopping) return;
            var candidate = CloneState(_state);
            var previous = candidate.RunMode;
            candidate.RunMode = RunMode.ActiveSoftware;
            if (action == HotkeyAction.RestoreAndNextEffect)
            {
                message = TryAdvanceVisibleEffect(candidate, out string from, out string to)
                    ? $"ACPI 热键 {code}：restoreAndNextEffect {previous}→{candidate.RunMode}，灯效 {from}→{to}"
                    : $"ACPI 热键 {code}：restoreAndNextEffect {previous}→{candidate.RunMode}，无可见图层跳过灯效切换";
            }
            else
            {
                message = $"ACPI 热键 {code}：restoreSoftware {previous}→{candidate.RunMode}";
            }
            next = candidate;
        }
        CompleteAcpiHotkey(next, message);
    }

    private void CompleteAcpiHotkey(LightingState next, string message)
    {
        ApplyState(next);
        List<string>? reports = null;
        bool startRecovery = false;
        bool immediateRecovery = false;
        lock (_hwGate)
        {
            if (_runModeSnapshot == RunMode.ActiveSoftware && _device != null
                && _device.SoftwareStreaming && !_hardwareSuspended && !_hardwareFaulted)
            {
                if (!_device.ReenterSoftwareStreaming())
                {
                    if (_device.Faulted) StopHardwareWithoutHandBackLocked();
                    else AddReport(ref reports, "ACPI 热键后重进软件流失败");
                }
                else
                {
                    InvalidateSubmittedFrameLocked();
                }
            }
            if (_recoveryNeeded)
            {
                _recoveryNeeded = false;
                startRecovery = true;
                immediateRecovery = _recoveryImmediate;
                _recoveryImmediate = false;
            }
        }
        RequestFrameNow();
        FlushReports(reports);
        if (startRecovery) StartRecovery(immediateRecovery);
        Report(message);
        StateDirty?.Invoke("hotkey");
    }

    internal void HandleGlobalHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.ToggleLighting:
            case HotkeyAction.NextEffect:
            case HotkeyAction.RestoreSoftware:
            case HotkeyAction.RestoreAndNextEffect:
                break;
            default:
                return;
        }
        LightingState? next = null;
        string message;
        lock (_gate)
        {
            if (_stopping) return;
            var candidate = CloneState(_state);
            if (action == HotkeyAction.ToggleLighting)
            {
                var previous = candidate.RunMode;
                candidate.RunMode = previous == RunMode.ActiveSoftware ? RunMode.Idle : RunMode.ActiveSoftware;
                next = candidate;
                message = $"全局热键：灯效开关 {previous}→{candidate.RunMode}";
            }
            else if (action is HotkeyAction.RestoreSoftware or HotkeyAction.RestoreAndNextEffect)
            {
                var previous = candidate.RunMode;
                candidate.RunMode = RunMode.ActiveSoftware;
                if (action == HotkeyAction.RestoreAndNextEffect)
                {
                    message = TryAdvanceVisibleEffect(candidate, out string from, out string to)
                        ? $"全局热键：restoreAndNextEffect {previous}→{candidate.RunMode}，灯效 {from}→{to}"
                        : $"全局热键：restoreAndNextEffect {previous}→{candidate.RunMode}，无可见图层跳过灯效切换";
                }
                else
                {
                    message = $"全局热键：restoreSoftware {previous}→{candidate.RunMode}";
                }
                next = candidate;
            }
            else if (TryAdvanceVisibleEffect(candidate, out string from, out string to))
            {
                next = candidate;
                message = $"全局热键：切换灯效 {from}→{to}";
            }
            else
            {
                message = "全局热键：切换灯效跳过（无可见图层）";
            }
        }
        if (next == null)
        {
            Report(message);
            return;
        }
        ApplyState(next);
        RequestFrameNow();
        Report(message);
        StateDirty?.Invoke("hotkey");
    }

    /// <summary>切换主可见图层到目录下一个灯效：循环、未知 id 回退首项、无可见图层返回 false。</summary>
    private bool TryAdvanceVisibleEffect(LightingState state, out string from, out string to)
    {
        var layer = state.Layers.Find(l => l.Visible);
        if (layer == null)
        {
            from = to = "";
            return false;
        }
        from = layer.Effect;
        layer.Effect = NextEffectId(from);
        to = layer.Effect;
        return true;
    }

    private string NextEffectId(string currentEffect)
    {
        var effects = Effects;
        if (effects.Count == 0) return currentEffect;
        int index = -1;
        for (int i = 0; i < effects.Count; i++)
        {
            if (string.Equals(effects[i].Id, currentEffect, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        return effects[(index + 1) % effects.Count].Id;
    }

    internal static int NextBrightnessPercent(int currentPercent, HotkeyAction action, int stepPercent)
    {
        int current = Math.Clamp(currentPercent, 0, 100);
        int step = stepPercent is >= 1 and <= 100 ? stepPercent : HotkeyConfig.DefaultBrightnessStepPercent;
        int next = action switch
        {
            HotkeyAction.BrightnessDown => current <= 0 ? 0 : ((current - 1) / step) * step,
            HotkeyAction.BrightnessUp => current >= 100 ? 100 : ((current / step) + 1) * step,
            _ => current,
        };
        return Math.Clamp(next, 0, 100);
    }

    public bool SupportsCalibration
    {
        get { lock (_hwGate) return _device is IRawSlotTestable; }
    }

    public bool StartCalibration(KeyCalibrationMode mode, out CalibrationEventSnapshot? snapshot, out string? error)
    {
        WakeDeviceFromIdle();
        IRawSlotTestable? raw;
        lock (_hwGate)
        {
            raw = _device as IRawSlotTestable;
            if (raw == null)
            {
                snapshot = null;
                error = "当前设备不支持原始槽位校准";
                return false;
            }
            if (_hardwareSuspended)
            {
                snapshot = null;
                error = "系统休眠中，无法启动校准";
                return false;
            }
            if (_hardwareFaulted)
            {
                snapshot = null;
                error = "硬件输出已隔离，无法启动校准";
                return false;
            }
            if (!_device!.SoftwareStreaming && !_device.BeginSoftwareStreaming())
            {
                snapshot = null;
                error = "进入软件灯效模式失败，无法启动校准";
                return false;
            }
        }

        snapshot = _calibration.Start(mode, raw);
        InvalidateCalibrationWrites();
        ApplyCalibrationOutput(snapshot);
        CalibrationChanged?.Invoke(snapshot);
        error = null;
        return true;
    }

    public bool StepCalibration(
        string action,
        string? mode,
        string? label,
        int? index,
        out CalibrationEventSnapshot snapshot,
        out string? error)
    {
        error = null;
        if (!_calibration.IsActive && !string.Equals(action, "resume_capture", StringComparison.OrdinalIgnoreCase))
        {
            snapshot = _calibration.GetEventSnapshot();
            error = "当前未处于校准模式";
            return false;
        }

        switch (action.Trim().ToLowerInvariant())
        {
            case "skip":
                snapshot = _calibration.Skip();
                ApplyCalibrationOutput(snapshot);
                break;
            case "back":
                snapshot = _calibration.Back();
                ApplyCalibrationOutput(snapshot);
                break;
            case "flash":
                snapshot = _calibration.GetEventSnapshot();
                FlashCurrentCalibrationSlot();
                break;
            case "label":
                snapshot = _calibration.ApplyManualLabel(label ?? string.Empty);
                ApplyCalibrationOutput(snapshot);
                break;
            case "pause_capture":
                _calibration.SetCapturePaused(true);
                snapshot = _calibration.GetEventSnapshot();
                break;
            case "resume_capture":
                _calibration.SetCapturePaused(false);
                snapshot = _calibration.GetEventSnapshot();
                break;
            case "to_sweep":
            {
                var sweepMode = string.Equals(mode, "all", StringComparison.OrdinalIgnoreCase)
                    ? KeyCalibrationMode.All
                    : KeyCalibrationMode.Unknown;
                snapshot = _calibration.TransitionToSweep(sweepMode);
                ApplyCalibrationOutput(snapshot);
                break;
            }
            case "to_unlit":
                snapshot = _calibration.TransitionToUnlitCapture();
                WriteAllBlackRawSlot();
                break;
            case "to_verify":
                snapshot = _calibration.TransitionToVerify();
                WriteAllBlackRawSlot();
                break;
            case "verify_light":
                snapshot = _calibration.ResolveVerifyTarget(label ?? string.Empty);
                ApplyCalibrationOutput(snapshot);
                break;
            case "verify_ok":
                snapshot = _calibration.RecordVerify("ok", null);
                WriteAllBlackRawSlot();
                break;
            case "verify_wrong":
                snapshot = _calibration.RecordVerify("wrong", label);
                WriteAllBlackRawSlot();
                break;
            case "verify_skip":
                snapshot = _calibration.RecordVerify("skip", null);
                WriteAllBlackRawSlot();
                break;
            case "clear_verify":
                snapshot = _calibration.ClearVerifyTarget();
                WriteAllBlackRawSlot();
                break;
            case "remove_unlit":
                _calibration.TryRemoveUnlitKey(index ?? -1, out snapshot);
                break;
            default:
                snapshot = _calibration.GetEventSnapshot();
                error = "未知校准动作：" + action;
                return false;
        }

        CalibrationChanged?.Invoke(snapshot);
        return true;
    }

    public (string FileName, string Markdown, CalibrationDiff Diff) ExportCalibration(string? note)
    {
        var sys = SystemBoardInfo.ReadSystemContext();
        string? vidPid = null;
        string? usagePage = null;
        string? fw = null;
        lock (_hwGate)
        {
            if (_device != null)
            {
                string keyId = _device.Key.Value;
                string[] parts = keyId.Split(':');
                if (parts.Length >= 3 && parts[0].Equals("hid", StringComparison.OrdinalIgnoreCase))
                {
                    vidPid = parts[1] + ":" + parts[2];
                    if (parts.Length >= 4) usagePage = parts[3];
                }
                else if (!string.IsNullOrWhiteSpace(keyId))
                {
                    vidPid = keyId;
                }
            }
            if (_device is IRawSlotTestable raw && raw.FirmwareVersion is byte fwByte)
                fw = $"0x{fwByte:X2}";
        }
        var ctx = new CalibrationDeviceContext(sys.DmiBoard, sys.SystemModel, sys.BiosVersion, vidPid, usagePage, fw);
        return _calibration.ExportReport(ctx, note);
    }

    public CalibrationEventSnapshot StopCalibration()
    {
        bool wasActive = _calibration.IsActive;
        var snapshot = _calibration.Stop();
        InvalidateCalibrationWrites();
        if (wasActive)
        {
            WaitCalibrationFlash();
            RestoreAfterCalibration();
            CalibrationChanged?.Invoke(snapshot);
        }
        return snapshot;
    }

    private void InvalidateCalibrationWrites() => Interlocked.Increment(ref _calibrationGeneration);

    private CalibrationEventSnapshot? StopCalibrationSession()
    {
        InvalidateCalibrationWrites();
        WaitCalibrationFlash();
        if (!_calibration.IsActive) return null;
        return _calibration.Stop();
    }

    private void WaitCalibrationFlash()
    {
        Task? task;
        lock (_calibrationFlashGate) task = _calibrationFlashTask;
        if (task == null || task.IsCompleted) return;
        try { task.Wait(500); }
        catch { }
    }

    private bool IsCalibrationWriteValid(int generation) =>
        Volatile.Read(ref _calibrationGeneration) == generation && _calibration.Phase == KeyCalibrationPhase.Sweep;

    private void ApplyCalibrationOutput(CalibrationEventSnapshot snapshot)
    {
        if (snapshot.Phase == KeyCalibrationPhase.ColorCheck)
        {
            var frame = KeyCalibrationSession.BuildColorCheckFrame(_layout);
            lock (_hwGate)
            {
                if (_device != null && _device.SoftwareStreaming)
                    _device.SubmitFrame(frame);
            }
        }
        else if (snapshot.Phase == KeyCalibrationPhase.Sweep)
        {
            var rawFrame = _calibration.BuildCurrentRawSweepFrame();
            lock (_hwGate)
            {
                if (_device is IRawSlotTestable raw)
                    raw.TryWriteRawSlotFrame(rawFrame);
            }
        }
        else if (snapshot.Phase == KeyCalibrationPhase.Verify)
        {
            var rawFrame = _calibration.BuildCurrentRawVerifyFrame();
            lock (_hwGate)
            {
                if (_device is IRawSlotTestable raw)
                    raw.TryWriteRawSlotFrame(rawFrame);
            }
        }
        else if (snapshot.Phase == KeyCalibrationPhase.UnlitCapture)
        {
            WriteAllBlackRawSlot();
        }
    }

    private void FlashCurrentCalibrationSlot()
    {
        var snap = _calibration.GetEventSnapshot();
        if (snap.Phase != KeyCalibrationPhase.Sweep) return;
        var lit = _calibration.BuildCurrentRawSweepFrame();
        var off = new byte[lit.Length];
        int generation = Volatile.Read(ref _calibrationGeneration);
        lock (_calibrationFlashGate)
        {
            var task = Task.Run(() =>
            {
                for (int i = 0; i < 2; i++)
                {
                    if (!IsCalibrationWriteValid(generation)) return;
                    lock (_hwGate)
                    {
                        if (!IsCalibrationWriteValid(generation)) return;
                        if (_device is IRawSlotTestable r1) r1.TryWriteRawSlotFrame(off);
                    }
                    Thread.Sleep(140);
                    if (!IsCalibrationWriteValid(generation)) return;
                    lock (_hwGate)
                    {
                        if (!IsCalibrationWriteValid(generation)) return;
                        if (_device is IRawSlotTestable r2) r2.TryWriteRawSlotFrame(lit);
                    }
                    Thread.Sleep(140);
                }
            });
            _calibrationFlashTask = task;
        }
    }

    private void WriteAllBlackRawSlot()
    {
        lock (_hwGate)
        {
            if (_device is IRawSlotTestable raw)
                raw.TryWriteRawSlotFrame(new byte[raw.RawFrameSize]);
        }
    }

    private void RestoreAfterCalibration()
    {
        RunMode mode;
        lock (_hwGate)
        {
            InvalidateSubmittedFrameLocked();
        }
        lock (_gate)
        {
            if (_idleActive)
            {
                _idleActive = false;
                var snapshot = _idleSnapshot;
                _idleSnapshot = null;
                if (snapshot != null)
                {
                    snapshot.PowerEnv = _state.PowerEnv;
                    _state = snapshot;
                    _runModeSnapshot = _state.RunMode;
                    _useGlobalInputSnapshot = _state.UseGlobalInput;
                    _engine.ApplyState(_state);
                }
            }
            _engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
            _nextFrame = 0;
            mode = _state.RunMode;
            _forceFrame = true;
            _hasLastFrame = false;
        }
        // 校准可能从固件/待机模式启动并直接打开软件流；退出时必须按原运行模式交还或恢复。
        ApplyHardwareMode(mode);
        if (mode == RunMode.ActiveSoftware) WakeDeviceFromIdle();
        RequestWake();
    }

    private void OnRawKeyEvent(int vk, bool extended, ushort makeCode, bool up, bool e1)
    {
        if (up) return;
        if (!_calibration.IsActive) return;
        if (_calibration.HandleRawKeyDown(vk, extended, makeCode, out var snapshot, e1) && snapshot != null)
        {
            ApplyCalibrationOutput(snapshot);
            CalibrationChanged?.Invoke(snapshot);
        }
    }

    private void OnRawKeyChanged(int led, bool pressed)
    {
        if (_runModeSnapshot != RunMode.ActiveSoftware || !_useGlobalInputSnapshot) return;
        _inputQueue.Enqueue((led, pressed, _clock.Elapsed.TotalSeconds));
        RequestWake();
    }

    private void Report(string message) => Log?.Invoke("[toplaprgb] " + message);

    private static bool IsValidPort(int port) => port == 0 || (port >= 1024 && port <= 65535);

    private static void NormalizeState(LightingState state)
    {
        state.Brightness = Math.Clamp(state.Brightness, 0, 1);
        state.TargetFps = Math.Clamp(state.TargetFps <= 0 ? 15 : state.TargetFps, 1, 60);
        state.GlobalSpeedScale = Math.Clamp(state.GlobalSpeedScale, 0.25, 2.0);
        state.IdleTimeoutSeconds = Math.Max(0, state.IdleTimeoutSeconds);
        state.DcMaxFps = Math.Clamp(state.DcMaxFps <= 0 ? 15 : state.DcMaxFps, 1, 30);
        state.DcBrightnessCap = Math.Clamp(state.DcBrightnessCap, 0, 1);
        state.DcSpeedScale = Math.Clamp(state.DcSpeedScale, 0.1, 2.0);
        state.PreferredPort = IsValidPort(state.PreferredPort) ? state.PreferredPort : 0;
        state.LastUsedPort = IsValidPort(state.LastUsedPort) ? state.LastUsedPort : 0;
        state.Layers ??= new List<LayerState>();
        state.Layers.RemoveAll(l => l == null);
    }

    private static LightingState CloneState(LightingState s) => new()
    {
        HwCap = s.HwCap,
        RunMode = s.RunMode,
        PowerEnv = s.PowerEnv,
        Brightness = s.Brightness,
        TargetFps = s.TargetFps,
        GlobalSpeedScale = s.GlobalSpeedScale,
        UseGlobalInput = s.UseGlobalInput,
        IdleTimeoutSeconds = s.IdleTimeoutSeconds,
        DcPolicy = s.DcPolicy,
        DcMaxFps = s.DcMaxFps,
        DcBrightnessCap = s.DcBrightnessCap,
        DcSpeedScale = s.DcSpeedScale,
        OpenInAppWindow = s.OpenInAppWindow,
        PreferredPort = s.PreferredPort,
        LastUsedPort = s.LastUsedPort,
        Layers = s.Layers.Select(l => new LayerState
        {
            Id = l.Id,
            Effect = l.Effect,
            Visible = l.Visible,
            Blend = l.Blend,
            Opacity = l.Opacity,
            LumaKey = l.LumaKey,
            Params = l.Params == null ? null : new Dictionary<string, string>(l.Params),
            Mask = l.Mask == null ? null : (int[])l.Mask.Clone(),
            KeyColors = l.KeyColors == null ? null : new Dictionary<int, string>(l.KeyColors),
        }).ToList(),
    };
}
