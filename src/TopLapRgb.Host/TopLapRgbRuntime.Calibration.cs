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
    InvalidInput,
    WriteFailed,
}

public sealed record CalibrationImportOutcome(int ImportedCount, int TotalCount, CalibrationEventSnapshot Snapshot);

public sealed partial class TopLapRgbRuntime
{
    public bool SupportsCalibration
    {
        get
        {
            DeviceSlot[] slots;
            DeviceSlot? owner;
            lock (_gate)
            {
                slots = _slots.ToArray();
                owner = _calibrationSlot;
            }
            if (owner != null)
            {
                lock (owner.HwGate) if (owner.Device is IRawSlotTestable) return true;
            }
            foreach (var slot in slots)
            {
                lock (slot.HwGate) if (slot.Device is IRawSlotTestable) return true;
            }
            return false;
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

    private DeviceSlot? ResolveSlotForCalibration(string? deviceKey, bool preferOwner, out bool unknownDevice)
    {
        unknownDevice = false;
        DeviceSlot[] slots;
        DeviceSlot? owner;
        lock (_gate)
        {
            slots = _slots.ToArray();
            owner = _calibrationSlot;
        }
        if (!string.IsNullOrEmpty(deviceKey))
        {
            var exact = slots.FirstOrDefault(s => string.Equals(s.Key, deviceKey, StringComparison.Ordinal));
            if (exact == null) unknownDevice = true;
            return exact;
        }
        if (preferOwner && _calibration.IsActive && owner != null) return owner;
        foreach (var slot in slots)
        {
            lock (slot.HwGate) if (slot.Device is IRawSlotTestable) return slot;
        }
        return slots.Length > 0 ? slots[0] : null;
    }

    private DeviceSlot? ResolveSlotForCalibrationAction(string? deviceKey, out string? error)
    {
        DeviceSlot[] slots;
        DeviceSlot? owner;
        lock (_gate)
        {
            slots = _slots.ToArray();
            owner = _calibrationSlot;
        }
        DeviceSlot? target = null;
        if (!string.IsNullOrEmpty(deviceKey))
        {
            target = slots.FirstOrDefault(s => string.Equals(s.Key, deviceKey, StringComparison.Ordinal));
            if (target == null)
            {
                error = "未找到指定设备";
                return null;
            }
            if (_calibration.IsActive && owner != null && !ReferenceEquals(owner, target))
            {
                error = "其他设备正在进行校准";
                return null;
            }
        }
        else
        {
            target = _calibration.IsActive ? owner : null;
            if (target == null)
            {
                foreach (var candidate in slots)
                {
                    lock (candidate.HwGate)
                    {
                        if (candidate.Device is IRawSlotTestable)
                        {
                            target = candidate;
                            break;
                        }
                    }
                }
            }
            if (target == null) target = slots.Length > 0 ? slots[0] : null;
        }
        error = null;
        return target;
    }

    public bool StartCalibration(KeyCalibrationMode mode, out CalibrationEventSnapshot? snapshot, out string? error) =>
        StartCalibration(null, mode, out snapshot, out _, out error);

    public bool StartCalibration(string? deviceKey, KeyCalibrationMode mode, out CalibrationEventSnapshot? snapshot,
        out CalibrationOperationStatus status, out string? error)
    {
        var target = ResolveSlotForCalibration(deviceKey, preferOwner: false, out bool unknown);
        if (target == null)
        {
            snapshot = null;
            status = unknown ? CalibrationOperationStatus.DeviceNotFound : CalibrationOperationStatus.Unsupported;
            error = unknown ? "未找到指定设备" : "当前设备不支持原始槽位校准";
            return false;
        }
        lock (_gate)
        {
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
        if (!TryApplyCalibrationOutput(target, snapshot, out string? writeError))
        {
            StopCalibrationCore(key, out _, out _);
            snapshot = null;
            status = CalibrationOperationStatus.WriteFailed;
            error = writeError ?? "写入校准帧失败";
            return false;
        }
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
        var target = ResolveSlotForCalibration(deviceKey, preferOwner: true, out bool unknown);
        if (target == null)
        {
            snapshot = null;
            status = unknown ? CalibrationOperationStatus.DeviceNotFound : CalibrationOperationStatus.Unsupported;
            error = unknown ? "未找到指定设备" : "当前设备不支持键位校准";
            return false;
        }
        lock (_gate)
        {
            if (_calibration.IsActive && _calibrationSlot != null && !ReferenceEquals(_calibrationSlot, target))
            {
                snapshot = null;
                status = CalibrationOperationStatus.Busy;
                error = "其他设备正在进行校准";
                return false;
            }
        }
        IRawSlotTestable? raw;
        IReadOnlyDictionary<string, int> map;
        IReadOnlySet<int> mirrors;
        lock (target.HwGate)
        {
            raw = target.Device as IRawSlotTestable;
            if (raw == null)
            {
                snapshot = null;
                status = CalibrationOperationStatus.Unsupported;
                error = "当前设备不支持键位校准";
                return false;
            }
            map = raw.GetKeyMapForLayout(layout);
            mirrors = raw.GetMirrorOffsetsForLayout(layout);
            target.CalibrationLayout = layout;
        }
        snapshot = _calibration.SelectLayout(layout, map, mirrors);
        if (_calibration.IsActive)
        {
            InvalidateCalibrationWrites();
            if (!TryApplyCalibrationOutput(target, snapshot, out string? writeError))
            {
                status = CalibrationOperationStatus.WriteFailed;
                error = writeError ?? "写入校准帧失败";
                CalibrationChanged?.Invoke(snapshot);
                return false;
            }
        }
        CalibrationChanged?.Invoke(snapshot);
        status = CalibrationOperationStatus.Ok;
        error = null;
        return true;
    }

    public bool ApplyCalibrationOverrides(string? deviceKey, out CalibrationEventSnapshot snapshot, out string? error)
    {
        var slot = ResolveSlotForCalibrationAction(deviceKey, out string? resolveError);
        if (slot == null)
        {
            snapshot = _calibration.GetEventSnapshot();
            error = resolveError ?? "未检测到设备，无法应用键位映射";
            return false;
        }
        try
        {
            lock (slot.HwGate)
            {
                var device = slot.Device;
                if (device == null)
                {
                    snapshot = _calibration.GetEventSnapshot();
                    error = "未检测到设备，无法应用键位映射";
                    return false;
                }
                if (device is not IRawSlotTestable raw)
                {
                    snapshot = _calibration.GetEventSnapshot();
                    error = "当前设备不支持键位覆盖";
                    return false;
                }
                var merged = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, offset) in _keyOverrideStore.Load(device.Key))
                {
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    if (!KeySlotValidation.IsValidSlotOffset(offset, raw.RawFrameSize, raw.RawSlotStride, raw.RawFirstSlotOffset)) continue;
                    merged[key.Trim()] = offset;
                }
                foreach (var (key, offset) in _calibration.BuildKeyOverrides())
                {
                    if (!KeySlotValidation.IsValidSlotOffset(offset, raw.RawFrameSize, raw.RawSlotStride, raw.RawFirstSlotOffset))
                    {
                        snapshot = _calibration.GetEventSnapshot();
                        error = $"键位覆盖 {key} 的槽位 {offset} 未对齐或超出帧范围";
                        return false;
                    }
                    merged[key.Trim()] = offset;
                }
                lock (slot.IoGate)
                {
                    _keyOverrideStore.Save(device.Key, merged);
                    device.ApplyKeyOverrides(merged);
                    _calibration.SetLocalOverrides(merged);
                    RefreshCalibrationReferenceMap(slot, device);
                }
            }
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

    public bool RestoreDefaultKeyMapping(string? deviceKey, out CalibrationEventSnapshot snapshot, out string? error)
    {
        var slot = ResolveSlotForCalibrationAction(deviceKey, out string? resolveError);
        if (slot == null)
        {
            snapshot = _calibration.GetEventSnapshot();
            error = resolveError ?? "未检测到设备，无法恢复默认映射";
            return false;
        }
        lock (slot.HwGate)
        {
            var device = slot.Device;
            if (device == null)
            {
                snapshot = _calibration.GetEventSnapshot();
                error = "未检测到设备，无法恢复默认映射";
                return false;
            }
            if (device is not IRawSlotTestable)
            {
                snapshot = _calibration.GetEventSnapshot();
                error = "当前设备不支持键位覆盖";
                return false;
            }
            lock (slot.IoGate)
            {
                _keyOverrideStore.Clear(device.Key);
                device.ApplyKeyOverrides(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
                _calibration.ClearKeyOverrides();
                _calibration.SetLocalOverrides(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
                RefreshCalibrationReferenceMap(slot, device);
            }
        }
        snapshot = _calibration.GetEventSnapshot();
        InvalidateSubmittedFrameAndWake(slot);
        error = null;
        return true;
    }

    public bool TryImportCalibration(string? deviceKey, string? calibrationJson,
        out CalibrationImportOutcome? outcome, out CalibrationOperationStatus status, out string? error)
    {
        outcome = null;
        status = CalibrationOperationStatus.Ok;
        error = null;
        if (string.IsNullOrWhiteSpace(deviceKey))
        {
            status = CalibrationOperationStatus.InvalidInput;
            error = "缺少 deviceKey，无法确定要导入的目标设备";
            return false;
        }
        var slot = ResolveSlotForCalibrationAction(deviceKey, out string? resolveError);
        if (slot == null)
        {
            status = string.Equals(resolveError, "未找到指定设备", StringComparison.Ordinal)
                ? CalibrationOperationStatus.DeviceNotFound
                : CalibrationOperationStatus.Busy;
            error = resolveError ?? "未找到指定设备";
            return false;
        }
        IRawSlotTestable raw;
        int frameSize;
        int slotStride;
        int firstSlotOffset;
        KeyboardLayout layout;
        bool sessionOwnsSlot;
        lock (slot.HwGate)
        {
            if (slot.Device is not IRawSlotTestable candidate)
            {
                status = CalibrationOperationStatus.Unsupported;
                error = "当前设备不支持键位校准";
                return false;
            }
            raw = candidate;
            frameSize = candidate.RawFrameSize;
            slotStride = candidate.RawSlotStride;
            firstSlotOffset = candidate.RawFirstSlotOffset;
            layout = slot.CalibrationLayout;
        }
        lock (_gate) sessionOwnsSlot = ReferenceEquals(_calibrationSlot, slot);

        var existing = _keyOverrideStore.Load(new DeviceKey(slot.Key));
        var validation = CalibrationPackageCodec.Validate(calibrationJson, layout, frameSize, slotStride, firstSlotOffset, existing);
        if (!validation.Ok || validation.SlotOverrides == null || validation.MergedOverrides == null)
        {
            status = CalibrationOperationStatus.InvalidInput;
            error = validation.Errors.Count > 0 ? validation.ErrorText : "校准 JSON 校验失败";
            return false;
        }
        try
        {
            lock (slot.HwGate)
            {
                if (slot.Device is not ILightingDevice currentDevice
                    || currentDevice is not IRawSlotTestable current
                    || !ReferenceEquals(current, raw))
                {
                    status = CalibrationOperationStatus.Unavailable;
                    error = "设备状态已变化，请重试";
                    return false;
                }
                lock (slot.IoGate)
                {
                    _keyOverrideStore.Save(currentDevice.Key, validation.MergedOverrides);
                    currentDevice.ApplyKeyOverrides(validation.MergedOverrides);
                    if (!_calibration.IsActive || sessionOwnsSlot)
                    {
                        _calibration.SetLocalOverrides(validation.MergedOverrides);
                        RefreshCalibrationReferenceMap(slot, currentDevice);
                    }
                }
            }
            InvalidateSubmittedFrameAndWake(slot);
            var snapshot = _calibration.GetEventSnapshot();
            if (_calibration.IsActive) CalibrationChanged?.Invoke(snapshot);
            outcome = new CalibrationImportOutcome(validation.SlotOverrides.Count, validation.MergedOverrides.Count, snapshot);
            status = CalibrationOperationStatus.Ok;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status = CalibrationOperationStatus.Unavailable;
            error = "写入本地键位覆盖失败：" + ex.Message;
            return false;
        }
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
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.Skip(), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "back":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.Back(), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "flash":
                snapshot = _calibration.GetEventSnapshot();
                if (!FlashCurrentCalibrationSlot(owner, out string? flashError))
                {
                    error = flashError ?? "写入校准帧失败";
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "label":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.ApplyManualLabel(label ?? string.Empty), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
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
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.TransitionToSweep(sweepMode), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            }
            case "layout_ok":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.ConfirmLayoutKey(), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "layout_wrong":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.RecordLayoutWrong(label ?? string.Empty), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "layout_unlit":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.RecordLayoutUnlit(), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "apply_overrides":
                if (!ApplyCalibrationOverrides(deviceKey ?? owner?.Key, out snapshot, out error))
                {
                    status = CalibrationOperationStatus.Unavailable;
                    CalibrationChanged?.Invoke(snapshot);
                    return false;
                }
                break;
            case "restore_defaults":
                if (!RestoreDefaultKeyMapping(deviceKey ?? owner?.Key, out snapshot, out error))
                {
                    status = CalibrationOperationStatus.Unavailable;
                    CalibrationChanged?.Invoke(snapshot);
                    return false;
                }
                break;
            case "to_unlit":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.TransitionToUnlitCapture(), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "to_verify":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.TransitionToVerify(), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "verify_light":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.ResolveVerifyTarget(label ?? string.Empty), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "verify_candidate":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.ResolveVerifyCandidate(label ?? string.Empty), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "verify_step":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.StepVerifyTarget(int.TryParse(label, out int delta) ? delta : 1), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "verify_ok":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.RecordVerify("ok", null), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "verify_wrong":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.RecordVerify("wrong", label), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "verify_skip":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.RecordVerify("skip", null), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
                break;
            case "clear_verify":
                if (!TryApplyCalibrationOutputOrFail(owner, _calibration.ClearVerifyTarget(), out snapshot, out error))
                {
                    status = CalibrationOperationStatus.WriteFailed;
                    return false;
                }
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

    public CalibrationExportResult ExportCalibrationDetailed(string? note, bool includeDiagnostics = false)
    {
        TryExportCalibrationDetailed(note, null, includeDiagnostics, out var result, out _);
        return result!;
    }

    public bool TryExportCalibrationDetailed(string? note, string? deviceKey, out CalibrationExportResult? result, out string? error) =>
        TryExportCalibrationDetailed(note, deviceKey, false, out result, out error);

    public bool TryExportCalibrationDetailed(string? note, string? deviceKey, bool includeDiagnostics,
        out CalibrationExportResult? result, out string? error)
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
        result = _calibration.ExportReportDetailed(ctx, note, includeDiagnostics);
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
        if (!_calibration.IsActive) return null;
        return _calibration.Stop();
    }

    private bool IsCalibrationWriteValid(int generation) =>
        Volatile.Read(ref _calibrationGeneration) == generation && _calibration.Phase == KeyCalibrationPhase.Sweep;

    private const string CalibrationWriteFailureMessage = "写入校准帧失败，请检查设备连接或重新进入校准";

    private bool TryApplyCalibrationOutput(DeviceSlot? slot, CalibrationEventSnapshot snapshot, out string? error)
    {
        error = null;
        if (slot == null) return true;
        if (snapshot.Phase == KeyCalibrationPhase.ColorCheck)
        {
            var frame = KeyCalibrationSession.BuildColorCheckFrame(slot.CalibrationLayout);
            lock (slot.HwGate)
            {
                lock (slot.IoGate)
                {
                    if (slot.Device == null)
                    {
                        error = "未检测到设备，无法写入校准帧";
                        return false;
                    }
                    if (slot.Device.SoftwareStreaming && !slot.Device.SubmitFrame(frame))
                    {
                        error = "写入校准彩帧失败，请检查设备连接或重新进入校准";
                        return false;
                    }
                }
            }
            return true;
        }
        if (snapshot.Phase == KeyCalibrationPhase.Sweep)
            return TryWriteCalibrationFrame(slot, _calibration.BuildCurrentRawSweepFrame(), null, out _, out error);
        if (snapshot.Phase == KeyCalibrationPhase.Verify)
            return TryWriteCalibrationFrame(slot, _calibration.BuildCurrentRawVerifyFrame(), null, out _, out error);
        if (snapshot.Phase == KeyCalibrationPhase.UnlitCapture)
        {
            byte[] black;
            lock (slot.HwGate)
            {
                if (slot.Device is not IRawSlotTestable raw)
                {
                    error = "当前设备不支持原始槽位写入";
                    return false;
                }
                black = new byte[raw.RawFrameSize];
            }
            return TryWriteCalibrationFrame(slot, black, null, out _, out error);
        }
        return true;
    }

    private bool TryApplyCalibrationOutputOrFail(DeviceSlot? slot, CalibrationEventSnapshot next,
        out CalibrationEventSnapshot snapshot, out string? error)
    {
        snapshot = next;
        if (TryApplyCalibrationOutput(slot, next, out string? writeError))
        {
            error = null;
            return true;
        }
        error = writeError ?? "写入校准帧失败";
        CalibrationChanged?.Invoke(snapshot);
        return false;
    }

    private bool TryWriteCalibrationFrame(DeviceSlot slot, ReadOnlySpan<byte> frame, int? generation,
        out bool wrote, out string? error)
    {
        wrote = false;
        error = null;
        lock (slot.HwGate)
        {
            if (generation is int g && !IsCalibrationWriteValid(g)) return true;
            lock (slot.IoGate)
            {
                if (generation is int g2 && !IsCalibrationWriteValid(g2)) return true;
                if (slot.Device is not IRawSlotTestable raw)
                {
                    error = "当前设备不支持原始槽位写入";
                    return false;
                }
                if (!raw.TryWriteRawSlotFrame(frame))
                {
                    error = CalibrationWriteFailureMessage;
                    return false;
                }
                wrote = true;
                return true;
            }
        }
    }

    private bool FlashCurrentCalibrationSlot(DeviceSlot? slot, out string? error)
    {
        error = null;
        if (slot == null)
        {
            error = "未检测到设备，无法闪烁校准键";
            return false;
        }
        var snap = _calibration.GetEventSnapshot();
        if (snap.Phase != KeyCalibrationPhase.Sweep) return true;
        var lit = _calibration.BuildCurrentRawSweepFrame();
        var off = new byte[lit.Length];
        int generation = Volatile.Read(ref _calibrationGeneration);
        for (int i = 0; i < 2; i++)
        {
            if (!IsCalibrationWriteValid(generation)) return true;
            if (!TryWriteCalibrationFrame(slot, off, generation, out bool wrote, out error)) return false;
            if (!wrote) return true;
            Thread.Sleep(140);
            if (!IsCalibrationWriteValid(generation)) return true;
            if (!TryWriteCalibrationFrame(slot, lit, generation, out wrote, out error)) return false;
            if (!wrote) return true;
            Thread.Sleep(140);
        }
        return true;
    }

    private void RestoreAfterCalibration()
    {
        DeviceSlot? slot;
        lock (_gate) slot = _calibrationSlot;
        if (slot != null) lock (slot.HwGate) InvalidateSubmittedFrameLocked(slot);
        AppLifecycle lifecycle;
        lock (_gate)
        {
            ResetAutoIdleLocked();
            foreach (var s in _slots) s.Engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
            _nextFrame = 0;
            _forceFrameAll = true;
            foreach (var s in _slots) s.HasLastFrame = false;
            lifecycle = _document.Global.Lifecycle;
            if (lifecycle == AppLifecycle.Active) BeginWakeFadeAllLocked();
        }
        // 校准可能从固件/待机模式启动并直接打开软件流；退出时必须按原运行模式交还或恢复。
        ApplyHardwareModes();
        if (lifecycle == AppLifecycle.Active)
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
            if (!TryApplyCalibrationOutput(slot, snapshot, out string? writeError))
                Report(writeError ?? "写入校准帧失败");
            CalibrationChanged?.Invoke(snapshot);
        }
    }

    private void OnRawKeyChanged(int led, bool pressed)
    {
        if (!_runModeSnapshot || !_useGlobalInputSnapshot) return;
        _inputQueue.Enqueue((led, pressed, _clock.Elapsed.TotalSeconds));
        RequestWake();
    }

    private void Report(string message) => Report(LogLevels.Classify(message), message);

    private void Report(LogSeverity severity, string message)
    {
        if (!LogLevels.Allows(Volatile.Read(ref _logThreshold), severity)) return;
        Log?.Invoke("[toplaprgb] " + message);
    }

    internal bool AllowsLog(LogSeverity severity) => LogLevels.Allows(Volatile.Read(ref _logThreshold), severity);

}
