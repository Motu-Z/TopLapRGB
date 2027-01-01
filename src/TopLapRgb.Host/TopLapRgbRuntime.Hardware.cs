using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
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
                if (slot.Device is IDeviceIdleControl { IsIdleSleeping: true }) continue;
                maintenance = slot.Device as IDeviceMaintenance;
            }
            if (maintenance == null) continue;
            lock (slot.IoGate)
            {
                try { maintenance.NotifyPowerSourceChanged(); }
                catch (Exception ex) { Report("设备电源状态通知异常：" + ex.GetType().Name + " " + ex.Message); }
            }
        }
    }

    private static void BumpOutputEpochLocked(DeviceSlot slot)
    {
        Interlocked.Increment(ref slot.OutputEpoch);
        slot.Pump?.DiscardPending();
    }

    private bool TryEnterDeviceIdleSleep(DeviceSlot slot, IDeviceIdleControl control)
    {
        int epoch;
        lock (slot.HwGate)
        {
            if (!ReferenceEquals(slot.Device, control) || _hardwareSuspended || slot.Faulted) return false;
            BumpOutputEpochLocked(slot);
            epoch = Volatile.Read(ref slot.OutputEpoch);
        }
        bool slept = false;
        Exception? error = null;
        lock (slot.IoGate)
        {
            try { slept = control.TryEnterIdleSleep(); }
            catch (Exception ex) { error = ex; }
        }
        if (error != null) Report("空闲熄灯异常：" + error.GetType().Name + " " + error.Message);
        List<string>? reports = null;
        lock (slot.HwGate)
        {
            if (epoch != Volatile.Read(ref slot.OutputEpoch) || !ReferenceEquals(slot.Device, control)) return false;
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
        int epoch;
        lock (slot.HwGate)
        {
            if (_stopping || _hardwareSuspended || slot.Faulted) return;
            if (slot.Device is not IDeviceIdleControl idle || !idle.IsIdleSleeping) return;
            control = idle;
            BumpOutputEpochLocked(slot);
            epoch = Volatile.Read(ref slot.OutputEpoch);
        }
        bool woke = false;
        Exception? error = null;
        lock (slot.IoGate)
        {
            try { woke = control.ExitIdleSleep(); }
            catch (Exception ex) { error = ex; }
        }
        List<string>? reports = null;
        lock (slot.HwGate)
        {
            if (epoch != Volatile.Read(ref slot.OutputEpoch) || !ReferenceEquals(slot.Device, control)) return;
            if (woke || !control.IsIdleSleeping)
            {
                InvalidateSubmittedFrameLocked(slot);
                slot.ForceFrame = true;
            }
            else
            {
                AddReport(ref reports, error != null
                    ? "空闲唤醒恢复异常：" + error.GetType().Name + " " + error.Message
                    : "空闲唤醒恢复失败，已停止硬件输出");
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
        BumpOutputEpochLocked(slot);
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
                            BumpOutputEpochLocked(slot);
                            lock (slot.IoGate) { }
                            replaced = slot.Device;
                            slot.Device = result.Device;
                            slot.Firmware = result.Device.Firmware ?? NullFirmwareController.Instance;
                            slot.Capabilities = NormalizeCapabilities(result.Device.Capabilities, result.Device);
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
                    bool desired = false;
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
                        NormalizeSlotStateLocked(slot, slot.State);
                        ReapplyLinkedLocked();
                        desired = slot.SoftwareOutputDesired;
                    }
                    if (epoch is { } newEpoch) DevicesChanged?.Invoke(newEpoch);
                    QueueDeviceStateChange(slot, "recovered", attached: true, faulted: false);
                    DrainDeviceStateEvents();
                    _rawInput?.ClearPressed();
                    Report("硬件已恢复");
                    if (desired) RequestFrameNow();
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

    private bool ApplyHardwareModes()
    {
        List<string>? reports = null;
        bool frameNow = false;
        bool ok = true;
        foreach (var slot in SnapshotSlots())
        {
            bool keep;
            DeviceControlSource source;
            lock (_gate)
            {
                keep = SlotKeepsAppControlLocked(slot);
                source = slot.State.ControlSource;
            }
            lock (slot.HwGate)
            {
                slot.Faulted = false;
                slot.StartFailLogged = false;
                if (slot.Device != null)
                {
                    if (keep)
                    {
                        if (!_hardwareSuspended && source == DeviceControlSource.Software) frameNow = true;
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

    private bool ApplySlotHardwareMode(DeviceSlot slot, bool handBack)
    {
        bool keep;
        DeviceControlSource source;
        lock (_gate)
        {
            keep = SlotKeepsAppControlLocked(slot);
            source = slot.State.ControlSource;
        }
        List<string>? reports = null;
        bool ok = true;
        bool frameNow = false;
        lock (slot.HwGate)
        {
            slot.Faulted = false;
            slot.StartFailLogged = false;
            if (slot.Device != null)
            {
                if (keep)
                {
                    if (!_hardwareSuspended && source == DeviceControlSource.Software) frameNow = true;
                }
                else
                {
                    ok = StopHardwareLocked(slot, handBack, ref reports);
                }
            }
        }
        FlushReports(reports);
        if (frameNow) RequestFrameNow();
        else RequestWake();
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
        ILightingDevice? device = slot.Device;
        bool idleSleeping = device is IDeviceIdleControl { IsIdleSleeping: true };
        bool wasStreaming = slot.SoftwareOutput || (device?.SoftwareStreaming ?? false) || idleSleeping;
        BumpOutputEpochLocked(slot);
        if (device != null && wasStreaming)
        {
            if (handBack && _powerExitRequested)
            {
                // 关机/注销熄灯后不再交回，避免重放保存画面点亮键盘。
                handBack = false;
            }
            if (handBack && device.Faulted)
            {
                AddReport(ref reports, "设备通道已失效，跳过交还固件写入");
                handBack = false;
                ok = false;
            }
            lock (slot.IoGate)
            {
                try
                {
                    if (handBack)
                    {
                        bool handed = false;
                        for (int attempt = 0; attempt < 2 && !handed; attempt++) handed = device.HandBackToFirmware();
                        if (!handed)
                        {
                            bool bestEffort = false;
                            try { bestEffort = device.HandBackBestEffort(); }
                            catch (Exception ex) { AddReport(ref reports, "兜底交还异常：" + ex.GetType().Name + " " + ex.Message); }
                            if (bestEffort) AddReport(ref reports, "常规交还未通过，已用兜底写入恢复固件灯效");
                            else
                            {
                                AddReport(ref reports, "交还固件失败，键盘可能仍处于自定义帧模式");
                                ok = false;
                            }
                        }
                    }
                    else if (!device.Faulted)
                    {
                        device.StopSoftwareStreaming();
                    }
                }
                catch (Exception ex)
                {
                    AddReport(ref reports, "交还固件异常：" + ex.GetType().Name + " " + ex.Message);
                    ok = false;
                }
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

    private void RequestWake() => _wake.Wake();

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
