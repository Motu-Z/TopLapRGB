using System.Diagnostics;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed class TopLapRgbRuntimeOptions
{
    public required KeyboardLayout Layout { get; init; }
    public required LightingState State { get; init; }
    public IFirmwareController? Firmware { get; init; }
    public TongfangKeyboard? Keyboard { get; init; }
    public TongfangOutputPipeline? Pipeline { get; init; }
    public IAudioSpectrumSource? Audio { get; init; }
    public IScreenSampleSource? Screen { get; init; }
    public ITelemetryProvider? Telemetry { get; init; }
    public SystemPowerStatusMonitor? Power { get; init; }
    public GlobalIdleMonitor? Idle { get; init; }
    public RawInputKeyboard? RawInput { get; init; }
    public IAcpiKeyEventSource? AcpiKeyEvents { get; init; }
    public HotkeyConfig? Hotkeys { get; init; }
    public Action<string>? Log { get; init; }
    public Func<bool>? FrameDemand { get; init; }
}

/// <summary>无头运行时：管理引擎、帧循环、硬件与信号源安全交接，不依赖 ASP.NET Core。</summary>
public sealed class TopLapRgbRuntime : IAsyncDisposable
{
    private readonly KeyboardLayout _layout;
    private readonly LightingEngine _engine;
    private readonly IFirmwareController _firmware;
    private readonly SystemPowerStatusMonitor? _power;
    private readonly GlobalIdleMonitor? _idle;
    private readonly RawInputKeyboard? _rawInput;
    private readonly IAcpiKeyEventSource? _injectedKeySource;
    private readonly HotkeyConfig? _hotkeyConfig;
    private readonly Dictionary<int, HotkeyAction> _hotkeyActions = new();
    private readonly List<IDisposable> _hotkeySubscriptions = new();
    private WmiAcpiKeyEventSource? _ownedKeySource;
    private readonly Func<bool>? _frameDemand;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly RgbColor[] _frame;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _loopCts = new();
    private readonly FrameBudgetSampler _frameBudget = new();
    private readonly PowerStateDebouncer _powerDebounce = new(8.0);

    private LightingState _state;
    private TongfangKeyboard? _keyboard;
    private TongfangOutputPipeline? _pipeline;
    private Task? _loopTask;
    private const double DemandHandBackDelaySeconds = 1.5;
    private double _nextFrame;
    private double _nextPoll;
    private double _demandLostAt = -1;
    private bool _wasDemand;
    private bool _hardwareSuspended;
    private bool _hardwareFaulted;
    private bool _startFailLogged;
    private bool _softwareOutput;
    private bool _stopping;
    private bool _idleActive;
    private LightingState? _idleSnapshot;

    public TopLapRgbRuntime(TopLapRgbRuntimeOptions options)
    {
        _layout = options.Layout;
        _state = options.State;
        _firmware = options.Firmware ?? (IFirmwareController?)options.Keyboard ?? NullFirmwareController.Instance;
        _keyboard = options.Keyboard;
        _pipeline = options.Pipeline;
        _rawInput = options.RawInput;
        _injectedKeySource = options.AcpiKeyEvents;
        var hotkeyConfig = options.Hotkeys?.Normalize();
        _hotkeyConfig = hotkeyConfig is { Enabled: true } ? hotkeyConfig : null;
        if (_hotkeyConfig != null)
        {
            foreach (var binding in _hotkeyConfig.Bindings!)
                _hotkeyActions.TryAdd(binding.Code, binding.Action);
        }
        _power = options.Power;
        _idle = options.Idle;
        if (options.Log != null) Log += options.Log;
        _frameDemand = options.FrameDemand;
        if (_power != null) _state.PowerEnv = _power.Current;
        NormalizeState(_state);
        _engine = new LightingEngine(_layout, options.Audio, options.Screen, options.Telemetry);
        _engine.ApplyState(_state);
        _frame = new RgbColor[_layout.Leds.Length];
    }

    public KeyboardLayout Layout => _layout;
    public IFirmwareController Firmware => _firmware;
    public IReadOnlyList<LightEffect> Effects { get; } = EffectCatalog.CreateAll();

    public event Action<ReadOnlyMemory<RgbColor>>? FrameRendered;
    public event Action<LightingState>? StateChanged;
    public event Action<bool>? SoftwareOutputChanged;
    public event Action<string>? Log;

    public LightingState GetStateSnapshot()
    {
        lock (_gate) return CloneState(_state);
    }

    public void Start()
    {
        if (_rawInput != null) _rawInput.KeyChanged += OnRawKeyChanged;
        StartHotkeys();
        _loopTask = Task.Run(() => FrameLoopAsync(_loopCts.Token));
        Log?.Invoke($"runtime layout={_layout.Id} hardware={(_keyboard != null ? "user" : "none")}");
    }

    internal WmiAcpiKeyEventSource? OwnedKeySource => _ownedKeySource;

    public void ApplyState(LightingState next)
    {
        lock (_gate)
        {
            NormalizeState(next);
            // PowerEnv 与 HwCap 由电源/硬件事件驱动，不接受客户端覆盖。
            next.PowerEnv = _state.PowerEnv;
            next.HwCap = _state.HwCap;
            bool modeChanged = next.RunMode != _state.RunMode;
            bool inputDisabled = _state.UseGlobalInput && !next.UseGlobalInput;
            _state = next;
            _idleActive = false;
            _idleSnapshot = null;
            _engine.ApplyState(next);
            _engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
            if (inputDisabled) _engine.ReleaseAll();
            if (modeChanged) ApplyHardwareModeLocked(next.RunMode);
            StateChanged?.Invoke(CloneState(_state));
        }
    }

    public void Trigger(int led, bool pressed)
    {
        lock (_gate)
        {
            double now = _clock.Elapsed.TotalSeconds;
            _engine.NotifyUserActivity(now);
            if (pressed) _engine.Trigger(led, now);
            else _engine.Release(led, now);
        }
    }

    public void ReleaseAll()
    {
        lock (_gate)
        {
            _engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
            _engine.ReleaseAll();
        }
    }

    public void NotifyUserActivity()
    {
        lock (_gate) _engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
    }

    public void SuspendOutput()
    {
        lock (_gate)
        {
            _hardwareSuspended = true;
            StopHardwareLocked(handBack: true);
        }
    }

    public void DetachHardware()
    {
        lock (_gate)
        {
            if (!_hardwareSuspended) StopHardwareLocked(handBack: true);
            _hardwareSuspended = true;
            _keyboard = null;
            _pipeline = null;
            _hardwareFaulted = false;
            _startFailLogged = false;
        }
    }

    public void AttachHardware(TongfangKeyboard? keyboard, TongfangOutputPipeline? pipeline)
    {
        lock (_gate)
        {
            _keyboard = keyboard;
            _pipeline = pipeline;
            _hardwareSuspended = false;
            _hardwareFaulted = false;
            _startFailLogged = false;
            if (_state.RunMode == RunMode.ActiveSoftware) _nextFrame = 0;
        }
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
        if (_rawInput != null) _rawInput.KeyChanged -= OnRawKeyChanged;
        await StopHotkeysAsync().ConfigureAwait(false);
        lock (_gate) StopHardwareLocked(handBack: true);
        _loopCts.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task FrameLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                lock (_gate)
                {
                    if (_stopping) break;
                    double now = _clock.Elapsed.TotalSeconds;
                    if (now >= _nextPoll)
                    {
                        _nextPoll = now + 0.25;
                        if (_idle != null && _idle.Poll()) _engine.NotifyUserActivity(now);
                        if (_power != null)
                        {
                            _power.Poll();
                            var applied = _powerDebounce.Observe(_power.Current, _state.PowerEnv, now);
                            if (applied is { } env)
                            {
                                _state.PowerEnv = env;
                                if (_idleSnapshot != null) _idleSnapshot.PowerEnv = env;
                                _engine.ApplyState(_state);
                                StateChanged?.Invoke(CloneState(_state));
                            }
                        }
                    }
                    bool demand = _frameDemand == null || _frameDemand();
                    if (!demand)
                    {
                        _wasDemand = false;
                        if (_softwareOutput || (_keyboard?.SoftwareStreaming ?? false))
                        {
                            if (_demandLostAt < 0) _demandLostAt = now;
                            else if (now - _demandLostAt >= DemandHandBackDelaySeconds) StopHardwareLocked(handBack: true);
                        }
                        _nextFrame = 0;
                        continue;
                    }
                    if (!_wasDemand)
                    {
                        _wasDemand = true;
                        _hardwareFaulted = false;
                        _startFailLogged = false;
                        _nextFrame = 0;
                    }
                    bool hasSink = FrameRendered != null;
                    bool hasHardware = _keyboard != null && _pipeline != null
                        && !_hardwareSuspended && !_hardwareFaulted && _state.RunMode == RunMode.ActiveSoftware;
                    if (_engine.IsIdleAt(now))
                    {
                        if (_idleActive) continue;
                        _idleActive = true;
                        _idleSnapshot = CloneState(_state);
                        _nextFrame = 0;
                        if (!hasSink && !hasHardware) continue;
                        // 进入空闲只写一次全黑熄屏帧，之后停写直到检测到用户活动。
                        _engine.Render(now, _frame);
                        if (hasHardware) SubmitHardwareLocked();
                        FrameRendered?.Invoke(_frame.AsMemory());
                        continue;
                    }
                    if (_idleActive)
                    {
                        _idleActive = false;
                        var snapshot = _idleSnapshot;
                        _idleSnapshot = null;
                        if (snapshot != null)
                        {
                            snapshot.PowerEnv = _state.PowerEnv;
                            _state = snapshot;
                            _engine.ApplyState(_state);
                            _engine.NotifyUserActivity(now);
                        }
                        _nextFrame = 0;
                    }
                    if (!hasSink && !hasHardware)
                    {
                        _nextFrame = 0;
                        continue;
                    }
                    if (now < _nextFrame) continue;
                    double interval = 1.0 / Math.Max(1, _engine.EffectiveFps);
                    _nextFrame = now + interval;
                    double frameStartMs = _clock.Elapsed.TotalMilliseconds;
                    _engine.Render(now, _frame);
                    if (hasHardware) SubmitHardwareLocked();
                    double frameMs = _clock.Elapsed.TotalMilliseconds - frameStartMs;
                    FrameRendered?.Invoke(_frame.AsMemory());
                    _frameBudget.Record(now, frameMs, hasSink);
                    string? budgetReport = _frameBudget.TakeReport(now, force: false);
                    if (budgetReport != null) Report(budgetReport);
                }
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

    private void SubmitHardwareLocked()
    {
        if (_keyboard == null || _pipeline == null) return;
        try
        {
            if (_keyboard.Faulted)
            {
                StopHardwareNoHandBackLocked();
                return;
            }
            if (!_keyboard.SoftwareStreaming)
            {
                if (!_keyboard.BeginSoftwareStreaming())
                {
                    if (_keyboard.Faulted)
                    {
                        StopHardwareNoHandBackLocked();
                        return;
                    }
                    if (!_startFailLogged)
                    {
                        _startFailLogged = true;
                        Report("进入软件灯效模式失败，硬件输出已跳过");
                    }
                    return;
                }
                SetSoftwareOutput(true);
            }
            if (!_pipeline.Submit(_frame))
            {
                Report("硬件帧写入失败，已停止硬件输出");
                StopHardwareNoHandBackLocked();
            }
        }
        catch (Exception ex)
        {
            Report("硬件帧写入异常：" + ex.GetType().Name + " " + ex.Message);
            StopHardwareNoHandBackLocked();
        }
    }

    /// <summary>写入失败后立即停写并隔离硬件，不再向可能已卡死的通道补写交还帧。</summary>
    private void StopHardwareNoHandBackLocked()
    {
        _hardwareFaulted = true;
        _demandLostAt = -1;
        SetSoftwareOutput(false);
    }

    private void ApplyHardwareModeLocked(RunMode mode)
    {
        _hardwareFaulted = false;
        _startFailLogged = false;
        if (_keyboard == null || _pipeline == null) return;
        if (mode == RunMode.ActiveSoftware)
        {
            if (!_hardwareSuspended) _nextFrame = 0;
            return;
        }
        StopHardwareLocked(handBack: true);
    }

    private void StopHardwareLocked(bool handBack)
    {
        _demandLostAt = -1;
        bool wasStreaming = _softwareOutput || (_keyboard?.SoftwareStreaming ?? false);
        if (_keyboard != null && wasStreaming)
        {
            if (handBack && _keyboard.Faulted)
            {
                Report("设备通道已失效，跳过交还固件写入");
                handBack = false;
            }
            try
            {
                if (handBack)
                {
                    if (!_keyboard.HandBackToFirmware()) Report("交还固件失败，键盘可能仍处于自定义帧模式");
                }
                else if (!_keyboard.Faulted)
                {
                    _keyboard.StopSoftwareStreaming();
                }
            }
            catch (Exception ex)
            {
                Report("交还固件异常：" + ex.GetType().Name + " " + ex.Message);
            }
        }
        SetSoftwareOutput(false);
    }

    private void SetSoftwareOutput(bool active)
    {
        if (_softwareOutput == active) return;
        _softwareOutput = active;
        SoftwareOutputChanged?.Invoke(active);
    }

    private void StartHotkeys()
    {
        if (_hotkeyConfig == null || _hotkeyActions.Count == 0) return;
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
        foreach (int code in _hotkeyActions.Keys)
        {
            try { _hotkeySubscriptions.Add(source.Subscribe(code, HandleAcpiKeyCode)); }
            catch (Exception ex)
            {
                Report("订阅 ACPI 热键失败：" + ex.GetType().Name + " " + ex.Message);
            }
        }
        if (_ownedKeySource != null) _ownedKeySource.Start();
    }

    private async Task StopHotkeysAsync()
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
            await owned.DisposeAsync().ConfigureAwait(false);
            _ownedKeySource = null;
        }
    }

    internal void HandleAcpiKeyCode(int code)
    {
        if (!_hotkeyActions.TryGetValue(code, out var action)) return;
        var config = _hotkeyConfig;
        if (config == null) return;
        lock (_gate)
        {
            if (_stopping) return;
            int currentPercent = (int)Math.Round(Math.Clamp(_state.Brightness, 0, 1) * 100);
            int nextPercent = NextBrightnessPercent(currentPercent, action, config.BrightnessStepPercent);
            var next = CloneState(_state);
            next.Brightness = nextPercent / 100.0;
            ApplyState(next);
            bool demand = _frameDemand == null || _frameDemand();
            if (demand && _state.RunMode == RunMode.ActiveSoftware && _keyboard != null
                && _keyboard.SoftwareStreaming && !_hardwareSuspended && !_hardwareFaulted)
            {
                if (!_keyboard.ReenterSoftwareStreaming())
                {
                    if (_keyboard.Faulted) StopHardwareNoHandBackLocked();
                    else Report("ACPI 热键后重进软件流失败");
                }
            }
            _nextFrame = 0;
            Report($"ACPI 热键 {code}：亮度 {currentPercent}% → {nextPercent}%");
        }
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

    private void OnRawKeyChanged(int led, bool pressed)
    {
        lock (_gate)
        {
            if (_state.RunMode != RunMode.ActiveSoftware || !_state.UseGlobalInput) return;
            double now = _clock.Elapsed.TotalSeconds;
            _engine.NotifyUserActivity(now);
            if (pressed) _engine.Trigger(led, now);
            else _engine.Release(led, now);
        }
    }

    private void Report(string message) => Log?.Invoke("[toplaprgb] " + message);

    private static void NormalizeState(LightingState state)
    {
        state.Brightness = Math.Clamp(state.Brightness, 0, 1);
        state.TargetFps = Math.Clamp(state.TargetFps <= 0 ? 15 : state.TargetFps, 1, 120);
        state.GlobalSpeedScale = Math.Clamp(state.GlobalSpeedScale, 0.25, 2.0);
        state.IdleTimeoutSeconds = Math.Max(0, state.IdleTimeoutSeconds);
        state.DcMaxFps = Math.Clamp(state.DcMaxFps <= 0 ? 15 : state.DcMaxFps, 1, 120);
        state.DcBrightnessCap = Math.Clamp(state.DcBrightnessCap, 0, 1);
        state.DcSpeedScale = Math.Clamp(state.DcSpeedScale, 0.1, 2.0);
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
