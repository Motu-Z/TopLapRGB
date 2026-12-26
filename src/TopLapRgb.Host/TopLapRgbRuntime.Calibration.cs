using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public enum CalibrationOperationStatus
{
    Ok,
    DeviceNotFound,
    Unsupported,
    Busy,
    Suspended,
    Faulted,
    BeginFailed,
    Unavailable,
}

public sealed partial class TopLapRgbRuntime
{
    public bool SupportsCalibration
    {
        get
        {
            lock (_gate)
            {
                var slot = _calibrationSlot ?? (_slots.Count > 0 ? _slots[0] : null);
                return slot?.Capabilities.SupportsCalibration == true;
            }
        }
    }

    public KeyboardLayout CalibrationLayout
    {
        get
        {
            lock (_gate)
            {
                var slot = _calibrationSlot ?? (_slots.Count > 0 ? _slots[0] : null);
                return slot?.CalibrationLayout!;
            }
        }
    }

    public string? CalibrationDeviceKey
    {
        get { lock (_gate) return _calibrationSlot?.Key; }
    }

    private DeviceSlot? ResolveSlotForCalibrationLocked(string? deviceKey, bool preferOwner, out bool unknownDevice)
    {
        unknownDevice = false;
        if (!string.IsNullOrEmpty(deviceKey))
        {
            var exact = FindSlotByKeyLocked(deviceKey);
            if (exact == null) unknownDevice = true;
            return exact;
        }
        if (preferOwner && _calibration.IsActive && _calibrationSlot != null) return _calibrationSlot;
        foreach (var slot in _slots)
            if (slot.Capabilities.SupportsCalibration) return slot;
        return _slots.Count > 0 ? _slots[0] : null;
    }

    public bool StartCalibration(KeyCalibrationMode mode, out CalibrationEventSnapshot? snapshot, out string? error) =>
        StartCalibration(null, mode, out snapshot, out _, out error);

    public bool StartCalibration(string? deviceKey, KeyCalibrationMode mode, out CalibrationEventSnapshot? snapshot,
        out CalibrationOperationStatus status, out string? error)
    {
        DeviceSlot? target;
        lock (_gate)
        {
            target = ResolveSlotForCalibrationLocked(deviceKey, preferOwner: false, out bool unknown);
            if (target == null)
            {
                snapshot = null;
                status = unknown ? CalibrationOperationStatus.DeviceNotFound : CalibrationOperationStatus.Unsupported;
                error = unknown ? "未找到指定设备" : "当前设备不支持原始槽位校准";
                return false;
            }
            if (_calibration.IsActive && _calibrationSlot != null && !ReferenceEquals(_calibrationSlot, target))
            {
                snapshot = null;
                status = CalibrationOperationStatus.Busy;
                error = "其他设备正在进行校准";
                return false;
            }
        }
        IRawSlotTestable? raw;
        WakeDeviceFromIdle(target);
        lock (target.HwGate)
        {
            raw = target.Device as IRawSlotTestable;
            if (raw == null)
            {
                snapshot = null;
                status = CalibrationOperationStatus.Unsupported;
                error = "当前设备不支持原始槽位校准";
                return false;
            }
            if (_hardwareSuspended)
            {
                snapshot = null;
                status = CalibrationOperationStatus.Suspended;
                error = "系统休眠中，无法启动校准";
                return false;
            }
            if (target.Faulted)
            {
                snapshot = null;
                status = CalibrationOperationStatus.Faulted;
                error = "硬件输出已隔离，无法启动校准";
                return false;
            }
            if (target.Device == null)
            {
                snapshot = null;
                status = CalibrationOperationStatus.BeginFailed;
                error = "进入软件灯效模式失败，无法启动校准";
                return false;
            }
            BumpOutputEpochLocked(target);
            bool streaming;
            lock (target.IoGate)
                streaming = target.Device.SoftwareStreaming || target.Device.BeginSoftwareStreaming();
            if (!streaming)
            {
                snapshot = null;
                status = CalibrationOperationStatus.BeginFailed;
                error = "进入软件灯效模式失败，无法启动校准";
                return false;
            }
        }
        string key;
        lock (_gate)
        {
            if (_calibration.IsActive && _calibrationSlot != null && !ReferenceEquals(_calibrationSlot, target))
            {
                snapshot = null;
                status = CalibrationOperationStatus.Busy;
                error = "其他设备正在进行校准";
                return false;
            }
            _calibrationSlot = target;
            key = target.Key;
            snapshot = _calibration.Start(mode, raw, target.CalibrationLayout);
        }
        _calibration.SetLocalOverrides(_keyOverrideStore.Load(new DeviceKey(key)));
        InvalidateCalibrationWrites();
        ApplyCalibrationOutput(target, snapshot);
        CalibrationChanged?.Invoke(snapshot);
        status = CalibrationOperationStatus.Ok;
        error = null;
        return true;
    }

    public bool SelectCalibrationLayout(KeyboardLayout layout, out CalibrationEventSnapshot? snapshot, out string? error) =>
        SelectCalibrationLayout(null, layout, out snapshot, out _, out error);

    public bool SelectCalibrationLayout(string? deviceKey, KeyboardLayout layout, out CalibrationEventSnapshot? snapshot,
        out CalibrationOperationStatus status, out string? error)
    {
        if (layout.Leds.Length == 0)
        {
            snapshot = null;
            status = CalibrationOperationStatus.Unavailable;
            error = "布局不包含任何按键";
            return false;
        }
        DeviceSlot? target;
        bool unknown;
        lock (_gate)
        {
            target = ResolveSlotForCalibrationLocked(deviceKey, preferOwner: true, out unknown);
            if (target != null && _calibration.IsActive && _calibrationSlot != null && !ReferenceEquals(_calibrationSlot, target))
            {
                snapshot = null;
                status = CalibrationOperationStatus.Busy;
                error = "其他设备正在进行校准";
                return false;
            }
        }
        if (target == null)
        {
            snapshot = null;
            status = unknown ? CalibrationOperationStatus.DeviceNotFound : CalibrationOperationStatus.Unsupported;
            error = unknown ? "未找到指定设备" : "当前设备不支持键位校准";
            return false;
        }
        IRawSlotTestable? raw;
        lock (target.HwGate) raw = target.Device as IRawSlotTestable;
        if (raw == null)
        {
            snapshot = null;
            status = CalibrationOperationStatus.Unsupported;
            error = "当前设备不支持键位校准";
            return false;
        }
        var map = raw.GetKeyMapForLayout(layout);
        var mirrors = raw.GetMirrorOffsetsForLayout(layout);
        target.CalibrationLayout = layout;
        snapshot = _calibration.SelectLayout(layout, map, mirrors);
        if (_calibration.IsActive)
        {
            InvalidateCalibrationWrites();
            ApplyCalibrationOutput(target, snapshot);
        }
        CalibrationChanged?.Invoke(snapshot);
        status = CalibrationOperationStatus.Ok;
        error = null;
        return true;
    }

    public bool ApplyCalibrationOverrides(out CalibrationEventSnapshot snapshot, out string? error)
    {
        DeviceSlot? slot;
        lock (_gate) slot = _calibrationSlot ?? (_slots.Count > 0 ? _slots[0] : null);
        ILightingDevice? device;
        if (slot == null)
        {
            snapshot = _calibration.GetEventSnapshot();
            error = "未检测到设备，无法应用键位映射";
            return false;
        }
        lock (slot.HwGate) device = slot.Device;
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
            RefreshCalibrationReferenceMap(slot, device);
            snapshot = _calibration.GetEventSnapshot();
            InvalidateSubmittedFrameAndWake(slot);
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
        DeviceSlot? slot;
        lock (_gate) slot = _calibrationSlot ?? (_slots.Count > 0 ? _slots[0] : null);
        ILightingDevice? device;
        if (slot == null)
        {
            snapshot = _calibration.GetEventSnapshot();
            error = "未检测到设备，无法恢复默认映射";
            return false;
        }
        lock (slot.HwGate) device = slot.Device;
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
        RefreshCalibrationReferenceMap(slot, device);
        snapshot = _calibration.GetEventSnapshot();
        InvalidateSubmittedFrameAndWake(slot);
        error = null;
        return true;
    }

    private void RefreshCalibrationReferenceMap(DeviceSlot slot, ILightingDevice device)
    {
        if (device is not IRawSlotTestable raw) return;
        var map = raw.GetKeyMapForLayout(slot.CalibrationLayout);
        var mirrors = raw.GetMirrorOffsetsForLayout(slot.CalibrationLayout);
        _calibration.UpdateReferenceMap(map, mirrors);
    }

    private void InvalidateSubmittedFrameAndWake(DeviceSlot slot)
    {
        lock (slot.HwGate) InvalidateSubmittedFrameLocked(slot);
        RequestFrameNow();
    }

    public bool StepCalibration(
        string action,
        string? mode,
        string? label,
        int? index,
        out CalibrationEventSnapshot snapshot,
        out string? error) =>
        StepCalibration(null, action, mode, label, index, out snapshot, out _, out error);

    public bool StepCalibration(
        string? deviceKey,
        string action,
        string? mode,
        string? label,
        int? index,
        out CalibrationEventSnapshot snapshot,
        out CalibrationOperationStatus status,
        out string? error)
    {
        error = null;
        status = CalibrationOperationStatus.Ok;
        DeviceSlot? owner;
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(deviceKey))
            {
                if (FindSlotByKeyLocked(deviceKey) == null)
                {
                    snapshot = _calibration.GetEventSnapshot();
                    status = CalibrationOperationStatus.DeviceNotFound;
                    error = "未找到指定设备";
                    return false;
                }
                if (_calibration.IsActive && _calibrationSlot != null && !string.Equals(_calibrationSlot.Key, deviceKey, StringComparison.Ordinal))
                {
                    snapshot = _calibration.GetEventSnapshot();
                    status = CalibrationOperationStatus.Busy;
                    error = "其他设备正在进行校准";
                    return false;
                }
            }
            owner = _calibrationSlot;
        }
        if (!_calibration.IsActive && !string.Equals(action, "resume_capture", StringComparison.OrdinalIgnoreCase))
        {
            snapshot = _calibration.GetEventSnapshot();
            status = CalibrationOperationStatus.Unavailable;
            error = "当前未处于校准模式";
            return false;
        }

        switch (action.Trim().ToLowerInvariant())
        {
            case "skip":
                snapshot = _calibration.Skip();
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "back":
                snapshot = _calibration.Back();
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "flash":
                snapshot = _calibration.GetEventSnapshot();
                FlashCurrentCalibrationSlot();
                break;
            case "label":
                snapshot = _calibration.ApplyManualLabel(label ?? string.Empty);
                ApplyCalibrationOutput(owner, snapshot);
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
                ApplyCalibrationOutput(owner, snapshot);
                break;
            }
            case "layout_ok":
                snapshot = _calibration.ConfirmLayoutKey();
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "layout_wrong":
                snapshot = _calibration.RecordLayoutWrong(label ?? string.Empty);
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "layout_unlit":
                snapshot = _calibration.RecordLayoutUnlit();
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "apply_overrides":
                if (!ApplyCalibrationOverrides(out snapshot, out error))
                {
                    status = CalibrationOperationStatus.Unavailable;
                    CalibrationChanged?.Invoke(snapshot);
                    return false;
                }
                break;
            case "restore_defaults":
                if (!RestoreDefaultKeyMapping(out snapshot, out error))
                {
                    status = CalibrationOperationStatus.Unavailable;
                    CalibrationChanged?.Invoke(snapshot);
                    return false;
                }
                break;
            case "to_unlit":
                snapshot = _calibration.TransitionToUnlitCapture();
                WriteAllBlackRawSlot(owner);
                break;
            case "to_verify":
                snapshot = _calibration.TransitionToVerify();
                WriteAllBlackRawSlot(owner);
                break;
            case "verify_light":
                snapshot = _calibration.ResolveVerifyTarget(label ?? string.Empty);
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "verify_candidate":
                snapshot = _calibration.ResolveVerifyCandidate(label ?? string.Empty);
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "verify_step":
                snapshot = _calibration.StepVerifyTarget(int.TryParse(label, out int delta) ? delta : 1);
                ApplyCalibrationOutput(owner, snapshot);
                break;
            case "verify_ok":
                snapshot = _calibration.RecordVerify("ok", null);
                WriteAllBlackRawSlot(owner);
                break;
            case "verify_wrong":
                snapshot = _calibration.RecordVerify("wrong", label);
                WriteAllBlackRawSlot(owner);
                break;
            case "verify_skip":
                snapshot = _calibration.RecordVerify("skip", null);
                WriteAllBlackRawSlot(owner);
                break;
            case "clear_verify":
                snapshot = _calibration.ClearVerifyTarget();
                WriteAllBlackRawSlot(owner);
                break;
            case "remove_unlit":
                _calibration.TryRemoveUnlitKey(index ?? -1, out snapshot);
                break;
            default:
                snapshot = _calibration.GetEventSnapshot();
                status = CalibrationOperationStatus.Unavailable;
                error = "未知校准动作：" + action;
                return false;
        }

        CalibrationChanged?.Invoke(snapshot);
        status = CalibrationOperationStatus.Ok;
        return true;
    }

    public (string FileName, string Markdown, CalibrationDiff Diff) ExportCalibration(string? note)
    {
        CalibrationExportResult result = ExportCalibrationDetailed(note);
        return (result.FileName, result.Markdown, result.Diff);
    }

    public CalibrationExportResult ExportCalibrationDetailed(string? note)
    {
        TryExportCalibrationDetailed(note, null, out var result, out _);
        return result!;
    }

    public bool TryExportCalibrationDetailed(string? note, string? deviceKey, out CalibrationExportResult? result, out string? error)
    {
        error = null;
        DeviceSlot? slot = null;
        bool unknown = false;
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(deviceKey))
            {
                slot = FindSlotByKeyLocked(deviceKey);
                unknown = slot == null;
            }
            else
            {
                slot = _calibrationSlot ?? (_slots.Count > 0 ? _slots[0] : null);
            }
        }
        if (unknown)
        {
            result = null;
            error = "未找到指定设备";
            return false;
        }
        var sys = SystemBoardInfo.ReadSystemContext();
        string? vidPid = null;
        string? usagePage = null;
        string? fw = null;
        if (slot != null)
        {
            ILightingDevice? device;
            lock (slot.HwGate) device = slot.Device;
            if (device != null)
            {
                string keyId = device.Key.Value;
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
                if (device is IRawSlotTestable raw && raw.FirmwareVersion is byte fwByte)
                    fw = $"0x{fwByte:X2}";
            }
        }
        var ctx = new CalibrationDeviceContext(sys.DmiBoard, sys.SystemModel, sys.BiosVersion, vidPid, usagePage, fw);
        result = _calibration.ExportReportDetailed(ctx, note);
        return true;
    }

    public CalibrationEventSnapshot StopCalibration()
    {
        var snapshot = StopCalibrationCore(null, out _, out _);
        return snapshot;
    }

    public bool StopCalibration(string? deviceKey, out CalibrationEventSnapshot snapshot, out CalibrationOperationStatus status, out string? error)
    {
        snapshot = StopCalibrationCore(deviceKey, out status, out error);
        return status == CalibrationOperationStatus.Ok;
    }

    private CalibrationEventSnapshot StopCalibrationCore(string? deviceKey, out CalibrationOperationStatus status, out string? error)
    {
        status = CalibrationOperationStatus.Ok;
        error = null;
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(deviceKey))
            {
                if (FindSlotByKeyLocked(deviceKey) == null)
                {
                    status = CalibrationOperationStatus.DeviceNotFound;
                    error = "未找到指定设备";
                    return _calibration.GetEventSnapshot();
                }
                if (_calibration.IsActive && _calibrationSlot != null
                    && !string.Equals(_calibrationSlot.Key, deviceKey, StringComparison.Ordinal))
                {
                    status = CalibrationOperationStatus.Busy;
                    error = "其他设备正在进行校准";
                    return _calibration.GetEventSnapshot();
                }
            }
        }
        bool wasActive = _calibration.IsActive;
        var snapshot = _calibration.Stop();
        InvalidateCalibrationWrites();
        if (wasActive)
        {
            WaitCalibrationFlash();
            RestoreAfterCalibration();
            CalibrationChanged?.Invoke(snapshot);
        }
        lock (_gate) _calibrationSlot = null;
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

    private void ApplyCalibrationOutput(DeviceSlot? slot, CalibrationEventSnapshot snapshot)
    {
        if (slot == null) return;
        if (snapshot.Phase == KeyCalibrationPhase.ColorCheck)
        {
            var frame = KeyCalibrationSession.BuildColorCheckFrame(slot.CalibrationLayout);
            lock (slot.HwGate)
            {
                lock (slot.IoGate)
                {
                    if (slot.Device != null && slot.Device.SoftwareStreaming)
                        slot.Device.SubmitFrame(frame);
                }
            }
        }
        else if (snapshot.Phase == KeyCalibrationPhase.Sweep)
        {
            var rawFrame = _calibration.BuildCurrentRawSweepFrame();
            lock (slot.HwGate)
            {
                lock (slot.IoGate)
                {
                    if (slot.Device is IRawSlotTestable raw)
                        raw.TryWriteRawSlotFrame(rawFrame);
                }
            }
        }
        else if (snapshot.Phase == KeyCalibrationPhase.Verify)
        {
            var rawFrame = _calibration.BuildCurrentRawVerifyFrame();
            lock (slot.HwGate)
            {
                lock (slot.IoGate)
                {
                    if (slot.Device is IRawSlotTestable raw)
                        raw.TryWriteRawSlotFrame(rawFrame);
                }
            }
        }
        else if (snapshot.Phase == KeyCalibrationPhase.UnlitCapture)
        {
            WriteAllBlackRawSlot(slot);
        }
    }

    private void FlashCurrentCalibrationSlot()
    {
        DeviceSlot? slot;
        lock (_gate) slot = _calibrationSlot;
        if (slot == null) return;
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
                    lock (slot.HwGate)
                    {
                        if (!IsCalibrationWriteValid(generation)) return;
                        lock (slot.IoGate)
                        {
                            if (slot.Device is IRawSlotTestable r1) r1.TryWriteRawSlotFrame(off);
                        }
                    }
                    Thread.Sleep(140);
                    if (!IsCalibrationWriteValid(generation)) return;
                    lock (slot.HwGate)
                    {
                        if (!IsCalibrationWriteValid(generation)) return;
                        lock (slot.IoGate)
                        {
                            if (slot.Device is IRawSlotTestable r2) r2.TryWriteRawSlotFrame(lit);
                        }
                    }
                    Thread.Sleep(140);
                }
            });
            _calibrationFlashTask = task;
        }
    }

    private void WriteAllBlackRawSlot(DeviceSlot? slot)
    {
        if (slot == null) return;
        lock (slot.HwGate)
        {
            lock (slot.IoGate)
            {
                if (slot.Device is IRawSlotTestable raw)
                    raw.TryWriteRawSlotFrame(new byte[raw.RawFrameSize]);
            }
        }
    }

    private void RestoreAfterCalibration()
    {
        DeviceSlot? slot;
        lock (_gate) slot = _calibrationSlot;
        if (slot != null) lock (slot.HwGate) InvalidateSubmittedFrameLocked(slot);
        RunMode mode;
        lock (_gate)
        {
            if (_idleActive)
            {
                _idleActive = false;
                var snapshot = _idleSnapshot;
                _idleSnapshot = null;
                if (snapshot != null)
                {
                    _document = snapshot;
                    RebindAndApplyEnginesLocked();
                }
            }
            foreach (var s in _slots) s.Engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
            _nextFrame = 0;
            _forceFrameAll = true;
            foreach (var s in _slots) s.HasLastFrame = false;
            mode = _document.Global.RunMode;
            if (mode == RunMode.ActiveSoftware) BeginWakeFadeAllLocked();
        }
        // 校准可能从固件/待机模式启动并直接打开软件流；退出时必须按原运行模式交还或恢复。
        ApplyHardwareMode(mode);
        if (mode == RunMode.ActiveSoftware)
            foreach (var s in _slots) WakeDeviceFromIdle(s);
        SyncSignalSources();
        RequestWake();
    }

    private void OnRawKeyEvent(int vk, bool extended, ushort makeCode, bool up, bool e1)
    {
        if (up) return;
        if (!_calibration.IsActive) return;
        if (_calibration.HandleRawKeyDown(vk, extended, makeCode, out var snapshot, e1) && snapshot != null)
        {
            DeviceSlot? slot;
            lock (_gate) slot = _calibrationSlot;
            ApplyCalibrationOutput(slot, snapshot);
            CalibrationChanged?.Invoke(snapshot);
        }
    }

    private void OnRawKeyChanged(int led, bool pressed)
    {
        if (!_runModeSnapshot || !_useGlobalInputSnapshot) return;
        _inputQueue.Enqueue((led, pressed, _clock.Elapsed.TotalSeconds));
        RequestWake();
    }

    private void Report(string message) => Report(ClassifySeverity(message), message);

    private void Report(LogSeverity severity, string message)
    {
        if (!LogLevels.Allows(Volatile.Read(ref _logThreshold), severity)) return;
        Log?.Invoke("[toplaprgb] " + message);
    }

    internal bool AllowsLog(LogSeverity severity) => LogLevels.Allows(Volatile.Read(ref _logThreshold), severity);

    private static LogSeverity ClassifySeverity(string message)
    {
        if (message.Contains("写入失败", StringComparison.Ordinal) || message.Contains("写入异常", StringComparison.Ordinal)
            || message.Contains("自动恢复失败", StringComparison.Ordinal) || message.Contains("交还固件失败", StringComparison.Ordinal)
            || message.Contains("交还固件异常", StringComparison.Ordinal) || message.Contains("落盘失败", StringComparison.Ordinal)
            || message.Contains("落盘任务异常", StringComparison.Ordinal))
            return LogSeverity.Error;
        if (message.Contains("失败", StringComparison.Ordinal) || message.Contains("异常", StringComparison.Ordinal)
            || message.Contains("故障", StringComparison.Ordinal) || message.Contains("已失效", StringComparison.Ordinal)
            || message.Contains("不可用", StringComparison.Ordinal))
            return LogSeverity.Warn;
        return LogSeverity.Info;
    }

    private static bool IsValidPort(int port) => port == 0 || (port >= 1024 && port <= 65535);
}
