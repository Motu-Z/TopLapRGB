using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    public bool SupportsCalibration
    {
        get { lock (_hwGate) return _device is IRawSlotTestable; }
    }

    public KeyboardLayout CalibrationLayout => _calibrationLayout;

    public bool StartCalibration(KeyCalibrationMode mode, out CalibrationEventSnapshot? snapshot, out string? error)
    {
        WakeDeviceFromIdle();
        IRawSlotTestable? raw;
        DeviceKey? deviceKey = null;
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
            deviceKey = _device.Key;
        }

        snapshot = _calibration.Start(mode, raw, _calibrationLayout);
        if (deviceKey is { } key)
            _calibration.SetLocalOverrides(_keyOverrideStore.Load(key));
        InvalidateCalibrationWrites();
        ApplyCalibrationOutput(snapshot);
        CalibrationChanged?.Invoke(snapshot);
        error = null;
        return true;
    }

    public bool SelectCalibrationLayout(KeyboardLayout layout, out CalibrationEventSnapshot? snapshot, out string? error)
    {
        if (layout.Leds.Length == 0)
        {
            snapshot = null;
            error = "布局不包含任何按键";
            return false;
        }
        IRawSlotTestable? raw;
        lock (_hwGate)
        {
            raw = _device as IRawSlotTestable;
            if (raw == null)
            {
                snapshot = null;
                error = "当前设备不支持键位校准";
                return false;
            }
        }
        var map = raw.GetKeyMapForLayout(layout);
        var mirrors = raw.GetMirrorOffsetsForLayout(layout);
        _calibrationLayout = layout;
        snapshot = _calibration.SelectLayout(layout, map, mirrors);
        if (_calibration.IsActive)
        {
            InvalidateCalibrationWrites();
            ApplyCalibrationOutput(snapshot);
        }
        CalibrationChanged?.Invoke(snapshot);
        error = null;
        return true;
    }

    public bool ApplyCalibrationOverrides(out CalibrationEventSnapshot snapshot, out string? error)
    {
        ILightingDevice? device;
        lock (_hwGate) device = _device;
        if (device == null)
        {
            snapshot = _calibration.GetEventSnapshot();
            error = "未检测到设备，无法应用键位映射";
            return false;
        }
        try
        {
            var merged = new Dictionary<string, int>(_keyOverrideStore.Load(device.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var (key, offset) in _calibration.BuildKeyOverrides())
                merged[key] = offset;
            _keyOverrideStore.Save(device.Key, merged);
            device.ApplyKeyOverrides(merged);
            _calibration.SetLocalOverrides(merged);
            RefreshCalibrationReferenceMapLocked(device);
            snapshot = _calibration.GetEventSnapshot();
            InvalidateSubmittedFrameAndWake();
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            snapshot = _calibration.GetEventSnapshot();
            error = "写入本地键位覆盖失败：" + ex.Message;
            return false;
        }
    }

    public bool RestoreDefaultKeyMapping(out CalibrationEventSnapshot snapshot, out string? error)
    {
        ILightingDevice? device;
        lock (_hwGate) device = _device;
        if (device == null)
        {
            snapshot = _calibration.GetEventSnapshot();
            error = "未检测到设备，无法恢复默认映射";
            return false;
        }
        _keyOverrideStore.Clear(device.Key);
        device.ApplyKeyOverrides(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
        _calibration.ClearKeyOverrides();
        _calibration.SetLocalOverrides(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
        RefreshCalibrationReferenceMapLocked(device);
        snapshot = _calibration.GetEventSnapshot();
        InvalidateSubmittedFrameAndWake();
        error = null;
        return true;
    }

    private void RefreshCalibrationReferenceMapLocked(ILightingDevice device)
    {
        if (device is not IRawSlotTestable raw) return;
        var map = raw.GetKeyMapForLayout(_calibrationLayout);
        var mirrors = raw.GetMirrorOffsetsForLayout(_calibrationLayout);
        _calibration.UpdateReferenceMap(map, mirrors);
    }

    private void InvalidateSubmittedFrameAndWake()
    {
        lock (_hwGate) InvalidateSubmittedFrameLocked();
        RequestFrameNow();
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
                    : string.Equals(mode, "layout", StringComparison.OrdinalIgnoreCase)
                        ? KeyCalibrationMode.Layout
                        : KeyCalibrationMode.Unknown;
                snapshot = _calibration.TransitionToSweep(sweepMode);
                ApplyCalibrationOutput(snapshot);
                break;
            }
            case "layout_ok":
                snapshot = _calibration.ConfirmLayoutKey();
                ApplyCalibrationOutput(snapshot);
                break;
            case "layout_wrong":
                snapshot = _calibration.RecordLayoutWrong(label ?? string.Empty);
                ApplyCalibrationOutput(snapshot);
                break;
            case "layout_unlit":
                snapshot = _calibration.RecordLayoutUnlit();
                ApplyCalibrationOutput(snapshot);
                break;
            case "apply_overrides":
                if (!ApplyCalibrationOverrides(out snapshot, out error))
                {
                    CalibrationChanged?.Invoke(snapshot);
                    return false;
                }
                break;
            case "restore_defaults":
                if (!RestoreDefaultKeyMapping(out snapshot, out error))
                {
                    CalibrationChanged?.Invoke(snapshot);
                    return false;
                }
                break;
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
            case "verify_candidate":
                snapshot = _calibration.ResolveVerifyCandidate(label ?? string.Empty);
                ApplyCalibrationOutput(snapshot);
                break;
            case "verify_step":
                snapshot = _calibration.StepVerifyTarget(int.TryParse(label, out int delta) ? delta : 1);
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
        CalibrationExportResult result = ExportCalibrationDetailed(note);
        return (result.FileName, result.Markdown, result.Diff);
    }

    public CalibrationExportResult ExportCalibrationDetailed(string? note)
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
        return _calibration.ExportReportDetailed(ctx, note);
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
            var frame = KeyCalibrationSession.BuildColorCheckFrame(_calibrationLayout);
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
        SyncSignalSources();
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
