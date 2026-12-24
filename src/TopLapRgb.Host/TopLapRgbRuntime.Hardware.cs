using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    private bool SubmitHardware(DeviceSlot slot, double minInterval)
    {
        WakeDeviceFromIdle(slot);
        List<string>? reports = null;
        bool resolved;
        lock (slot.HwGate)
        {
            resolved = SubmitHardwareLocked(slot, minInterval, ref reports);
        }
        FlushReports(reports);
        TryStartRecovery(slot);
        return resolved;
    }

    private void TryStartRecovery()
    {
        foreach (var slot in SnapshotSlots()) TryStartRecovery(slot);
    }

    private void TryStartRecovery(DeviceSlot slot)
    {
        if (_hardwareRecoverer == null) return;
        bool start;
        bool immediate;
        lock (slot.HwGate)
        {
            start = slot.RecoveryNeeded;
            immediate = slot.RecoveryImmediate;
            slot.RecoveryNeeded = false;
            slot.RecoveryImmediate = false;
        }
        if (start) StartRecovery(slot, immediate);
    }

    /// <summary>返回 true 表示本次提交已解决（写入、脏帧跳过或无需硬件）；false 表示被最小间隔节流，待下帧重试。</summary>
    private bool SubmitHardwareLocked(DeviceSlot slot, double minInterval, ref List<string>? reports)
    {
        if (slot.Device == null) return true;
        if (slot.Device is INativeEffectDevice) return true;
        if (_calibration.IsActive) return true;
        if (!_hardwareOutputEnabled || _hardwareSuspended || slot.Faulted) return true;
        try
        {
            if (slot.Device.Faulted)
            {
                StopHardwareWithoutHandBackLocked(slot, ref reports);
                return true;
            }
            if (!slot.Device.SoftwareStreaming)
            {
                if (!slot.Device.BeginSoftwareStreaming())
                {
                    if (slot.Device.Faulted)
                    {
                        StopHardwareWithoutHandBackLocked(slot, ref reports);
                        return true;
                    }
                    if (!slot.StartFailLogged)
                    {
                        slot.StartFailLogged = true;
                        AddReport(ref reports, "进入软件灯效模式失败，硬件输出已跳过");
                    }
                    return true;
                }
                InvalidateSubmittedFrameLocked(slot);
                SetSoftwareOutputLocked(slot, true);
            }
            else if (!slot.SoftwareOutput)
            {
                InvalidateSubmittedFrameLocked(slot);
                SetSoftwareOutputLocked(slot, true);
            }
            if (slot.HasSubmittedFrame && slot.HwFrame.AsSpan().SequenceEqual(slot.LastSubmittedFrame))
                return true;
            double submitAt = _clock.Elapsed.TotalSeconds;
            if (slot.HasSubmittedFrame && submitAt - slot.LastSubmitTime < minInterval)
                return false;
            if (!slot.Device.SubmitFrame(slot.HwFrame))
            {
                AddReport(ref reports, "硬件帧写入失败，已停止硬件输出");
                StopHardwareWithoutHandBackLocked(slot, ref reports);
                return true;
            }
            slot.HwFrame.AsSpan().CopyTo(slot.LastSubmittedFrame);
            slot.HasSubmittedFrame = true;
            slot.LastSubmitTime = submitAt;
            return true;
        }
        catch (Exception ex)
        {
            AddReport(ref reports, "硬件帧写入异常：" + ex.GetType().Name + " " + ex.Message);
            StopHardwareWithoutHandBackLocked(slot, ref reports);
            return true;
        }
    }

    private static void InvalidateSubmittedFrameLocked(DeviceSlot slot)
    {
        slot.HasSubmittedFrame = false;
        slot.LastSubmitTime = 0;
    }

    private void NotifyDevicePowerSourceChanged()
    {
        foreach (var slot in SnapshotSlots())
        {
            IDeviceMaintenance? maintenance;
            lock (slot.HwGate)
            {
                if (_stopping || _hardwareSuspended || slot.Faulted) continue;
                maintenance = slot.Device as IDeviceMaintenance;
            }
            if (maintenance == null) continue;
            try { maintenance.NotifyPowerSourceChanged(); }
            catch (Exception ex) { Report("设备电源状态通知异常：" + ex.GetType().Name + " " + ex.Message); }
        }
    }

    private void RunDeviceMaintenance()
    {
        foreach (var slot in SnapshotSlots())
        {
            IDeviceMaintenance? maintenance;
            lock (slot.HwGate)
            {
                if (_stopping || _calibration.IsActive || _hardwareSuspended || slot.Faulted) continue;
                maintenance = slot.Device as IDeviceMaintenance;
            }
            if (maintenance == null) continue;
            DeviceMaintenanceResult result;
            int percent;
            try
            {
                result = maintenance.Maintain(out percent);
            }
            catch (Exception ex)
            {
                Report("设备维护异常：" + ex.GetType().Name + " " + ex.Message);
                continue;
            }
            ApplyMaintenanceResult(slot, maintenance, result, percent);
        }
    }

    private void ApplyMaintenanceResult(DeviceSlot slot, IDeviceMaintenance maintenance, DeviceMaintenanceResult result, int percent)
    {
        if (result == DeviceMaintenanceResult.Ok) return;
        List<string>? reports = null;
        bool external = false;
        lock (slot.HwGate)
        {
            if (!ReferenceEquals(slot.Device, maintenance)) return;
            switch (result)
            {
                case DeviceMaintenanceResult.ExternalControlDetected:
                    AddReport(ref reports, "检测到外部灯效接管");
                    external = true;
                    break;
                case DeviceMaintenanceResult.Disconnected:
                    AddReport(ref reports, "设备通道已断开，停止硬件输出");
                    StopHardwareWithoutHandBackLocked(slot, ref reports);
                    break;
                case DeviceMaintenanceResult.OutcomeUnknown:
                    AddReport(ref reports, "设备控制结果未知，已停止写入");
                    StopHardwareWithoutHandBackLocked(slot, ref reports);
                    break;
            }
        }
        FlushReports(reports);
        if (external) ExternalControlDetected?.Invoke();
        else if (result == DeviceMaintenanceResult.BrightnessChanged && percent >= 0)
            HardwareBrightnessChanged?.Invoke(percent);
    }

    private bool TryEnterDeviceIdleSleep(DeviceSlot slot, IDeviceIdleControl control)
    {
        bool slept;
        try { slept = control.TryEnterIdleSleep(); }
        catch (Exception ex)
        {
            Report("空闲熄灯异常：" + ex.GetType().Name + " " + ex.Message);
            slept = false;
        }
        List<string>? reports = null;
        lock (slot.HwGate)
        {
            if (!ReferenceEquals(slot.Device, control) || _hardwareSuspended || slot.Faulted) return false;
            if (slept)
            {
                SetSoftwareOutputLocked(slot, false);
                InvalidateSubmittedFrameLocked(slot);
            }
            else if (slot.Device.Faulted)
            {
                AddReport(ref reports, "空闲熄灯失败，已停止硬件输出");
                StopHardwareWithoutHandBackLocked(slot, ref reports);
            }
        }
        FlushReports(reports);
        return slept;
    }

    private void WakeDeviceFromIdle(DeviceSlot slot)
    {
        IDeviceIdleControl? control = null;
        lock (slot.HwGate)
        {
            if (_stopping || _hardwareSuspended || slot.Faulted) return;
            if (slot.Device is IDeviceIdleControl idle && idle.IsIdleSleeping) control = idle;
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
        lock (slot.HwGate)
        {
            if (!ReferenceEquals(slot.Device, control)) return;
            if (woke)
            {
                InvalidateSubmittedFrameLocked(slot);
            }
            else
            {
                AddReport(ref reports, "空闲唤醒恢复失败，已停止硬件输出");
                StopHardwareWithoutHandBackLocked(slot, ref reports);
            }
        }
        FlushReports(reports);
    }

    /// <summary>写入失败后立即停写并隔离硬件，不再向可能已卡死的通道补写交还帧。</summary>
    private void StopHardwareWithoutHandBackLocked(DeviceSlot slot, ref List<string>? reports)
    {
        bool wasFaulted = slot.Faulted;
        slot.Faulted = true;
        InvalidateSubmittedFrameLocked(slot);
        if (_hardwareRecoverer != null && !slot.RecoveryRunning) slot.RecoveryNeeded = true;
        SetSoftwareOutputLocked(slot, false);
        if (!wasFaulted) QueueDeviceStateChange(slot, "faulted", attached: slot.Device != null, faulted: true);
    }

    private void StartRecovery(DeviceSlot slot, bool immediate = false)
    {
        if (_hardwareRecoverer == null) return;
        var token = _loopCts.Token;
        if (token.IsCancellationRequested) return;
        lock (slot.HwGate)
        {
            if (slot.RecoveryRunning || token.IsCancellationRequested) return;
            slot.RecoveryRunning = true;
            slot.RecoveryTask = Task.Run(() => RecoveryLoopAsync(slot, token, immediate), CancellationToken.None);
        }
    }

    private async Task RecoveryLoopAsync(DeviceSlot slot, CancellationToken token, bool immediateFirstProbe)
    {
        try
        {
            int startGeneration;
            lock (slot.HwGate) startGeneration = slot.HardwareGeneration;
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
                lock (slot.HwGate)
                {
                    if (_hardwareSuspended || startGeneration != slot.HardwareGeneration)
                    {
                        exhausted = false;
                        return;
                    }
                    previous = slot.Device;
                }
                if (previous == null)
                {
                    exhausted = false;
                    break;
                }
                HardwareRecoveryResult? result = null;
                await _deviceAccessGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    result = _hardwareRecoverer!(previous);
                }
                catch (Exception ex)
                {
                    lastError = ex.GetType().Name + " " + ex.Message;
                }
                finally
                {
                    _deviceAccessGate.Release();
                }
                if (result is { Device: not null })
                {
                    bool accepted = false;
                    ILightingDevice? replaced = null;
                    string oldKey = slot.Key;
                    string newKey = result.Device.Key.Value;
                    bool keyChanged = !string.Equals(oldKey, newKey, StringComparison.Ordinal);
                    lock (slot.HwGate)
                    {
                        if (!token.IsCancellationRequested && !_hardwareSuspended && startGeneration == slot.HardwareGeneration)
                        {
                            replaced = slot.Device;
                            slot.Device = result.Device;
                            slot.Firmware = result.Device.Firmware ?? NullFirmwareController.Instance;
                            slot.Capabilities = result.Device.Capabilities;
                            slot.DriverId = result.Device.DriverId;
                            slot.Faulted = false;
                            slot.StartFailLogged = false;
                            slot.RecoveryNeeded = false;
                            slot.RecoveryImmediate = false;
                            InvalidateSubmittedFrameLocked(slot);
                            slot.HardwareEpoch++;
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
                    int? epoch = null;
                    lock (_gate)
                    {
                        if (keyChanged && _slots.Contains(slot))
                        {
                            if (_document.Devices.TryGetValue(newKey, out var existingState) && existingState != null)
                            {
                                slot.State = existingState;
                            }
                            else
                            {
                                var moved = CloneDevice(slot.State);
                                slot.State = moved;
                                _document.Devices[newKey] = moved;
                            }
                            slot.Key = newKey;
                            slot.State.LayoutId = slot.Layout.Id;
                            epoch = BumpTopologyLocked();
                        }
                        ApplyEngineToSlotLocked(slot);
                    }
                    if (epoch is { } newEpoch) DevicesChanged?.Invoke(newEpoch);
                    QueueDeviceStateChange(slot, "recovered", attached: true, faulted: false);
                    DrainDeviceStateEvents();
                    _rawInput?.ClearPressed();
                    Report("硬件已恢复");
                    bool activeSoftware;
                    lock (_gate) activeSoftware = _document.Global.RunMode == RunMode.ActiveSoftware;
                    if (activeSoftware) RequestFrameNow();
                    else RequestWake();
                    SyncNativeDevices();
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
            lock (slot.HwGate) slot.RecoveryRunning = false;
        }
    }

    private Task DelayRecoveryAsync(TimeSpan delay, CancellationToken token)
    {
        var custom = RecoveryDelay;
        return custom != null ? custom(delay, token) : Task.Delay(delay, token);
    }

    private bool ApplyHardwareMode(RunMode mode)
    {
        bool keepSoftware;
        lock (_gate) keepSoftware = HardwareOutputEnabled(mode, _document.Global.IdleBehavior);
        List<string>? reports = null;
        bool frameNow = false;
        bool ok = true;
        foreach (var slot in SnapshotSlots())
        {
            lock (slot.HwGate)
            {
                slot.Faulted = false;
                slot.StartFailLogged = false;
                if (slot.Device != null)
                {
                    if (keepSoftware)
                    {
                        if (!_hardwareSuspended) frameNow = true;
                    }
                    else
                    {
                        ok &= StopHardwareLocked(slot, handBack: true, ref reports);
                    }
                }
            }
        }
        FlushReports(reports);
        SyncNativeDevices();
        if (frameNow) RequestFrameNow();
        return ok;
    }

    private void StopHardware(bool handBack)
    {
        List<string>? reports = null;
        foreach (var slot in SnapshotSlots())
            lock (slot.HwGate) StopHardwareLocked(slot, handBack, ref reports);
        FlushReports(reports);
    }

    private bool StopHardwareLocked(DeviceSlot slot, bool handBack, ref List<string>? reports)
    {
        bool ok = true;
        bool wasStreaming = slot.SoftwareOutput || (slot.Device?.SoftwareStreaming ?? false);
        if (slot.Device != null && wasStreaming)
        {
            if (handBack && slot.Device.Faulted)
            {
                AddReport(ref reports, "设备通道已失效，跳过交还固件写入");
                handBack = false;
                ok = false;
            }
            try
            {
                if (handBack)
                {
                    if (!slot.Device.HandBackToFirmware())
                    {
                        AddReport(ref reports, "交还固件失败，键盘可能仍处于自定义帧模式");
                        ok = false;
                    }
                }
                else if (!slot.Device.Faulted)
                {
                    slot.Device.StopSoftwareStreaming();
                }
            }
            catch (Exception ex)
            {
                AddReport(ref reports, "交还固件异常：" + ex.GetType().Name + " " + ex.Message);
                ok = false;
            }
        }
        SetSoftwareOutputLocked(slot, false);
        InvalidateSubmittedFrameLocked(slot);
        slot.LastNativeRequest = null;
        return ok;
    }

    // SoftwareOutputChanged 在 HwGate 内同步触发：必须先于首帧提交（MRT 门控依赖），此时已脱离 _gate。
    private void SetSoftwareOutputLocked(DeviceSlot slot, bool active)
    {
        if (slot.SoftwareOutput == active) return;
        slot.SoftwareOutput = active;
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

    private void TryStartDiscovery()
    {
        if (_deviceDiscoverer == null) return;
        var token = _loopCts.Token;
        if (token.IsCancellationRequested) return;
        bool start;
        string? path;
        lock (_gate)
        {
            start = _discoveryPending && !_discoveryRunning && !_stopping;
            path = _discoveryPath;
            if (start)
            {
                _discoveryPending = false;
                _discoveryPath = null;
                _discoveryRunning = true;
            }
        }
        if (start) _discoveryTask = Task.Run(() => DiscoveryLoopAsync(token, path), CancellationToken.None);
    }

    private async Task DiscoveryLoopAsync(CancellationToken token, string? path)
    {
        IReadOnlyList<RuntimeDeviceOptions>? discovered = null;
        try
        {
            await _deviceAccessGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!token.IsCancellationRequested && !_stopping)
                {
                    try { discovered = _deviceDiscoverer!(path); }
                    catch (Exception ex) { Report("设备发现异常：" + ex.GetType().Name + " " + ex.Message); }
                }
            }
            finally
            {
                _deviceAccessGate.Release();
            }
            if (token.IsCancellationRequested)
            {
                DisposeDiscovered(discovered);
                return;
            }
            IntegrateDiscovered(discovered);
        }
        catch (OperationCanceledException)
        {
            DisposeDiscovered(discovered);
        }
        finally
        {
            bool rerun;
            lock (_gate)
            {
                _discoveryRunning = false;
                rerun = _discoveryPending && !_stopping;
            }
            if (rerun) RequestWake();
        }
    }

    private void IntegrateDiscovered(IReadOnlyList<RuntimeDeviceOptions>? discovered)
    {
        if (discovered == null || discovered.Count == 0) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in discovered)
        {
            ILightingDevice? device = option.Device;
            if (device == null) continue;
            string key = device.Key.Value;
            if (!seen.Add(key))
            {
                DisposeQuietly(device);
                continue;
            }
            try
            {
                DeviceSlot? existing;
                lock (_gate) existing = FindSlotByKeyLocked(key);
                if (existing != null)
                {
                    bool replace;
                    lock (existing.HwGate)
                        replace = existing.Device == null || (existing.Faulted && _hardwareRecoverer == null);
                    if (!replace)
                    {
                        DisposeQuietly(device);
                        continue;
                    }
                }
                if (AttachDevice(device, option.Layout, option.LeaseWarning ?? ""))
                    Report($"发现设备 {device.DriverId}（{key}）");
                else
                    DisposeQuietly(device);
            }
            catch (Exception ex)
            {
                Report("设备接入异常：" + ex.GetType().Name + " " + ex.Message);
                DisposeQuietly(device);
            }
        }
    }

    private static void DisposeDiscovered(IReadOnlyList<RuntimeDeviceOptions>? discovered)
    {
        if (discovered == null) return;
        foreach (var option in discovered) DisposeQuietly(option.Device);
    }

    private static void DisposeQuietly(ILightingDevice? device)
    {
        if (device == null) return;
        try { device.Dispose(); }
        catch { }
    }
}
