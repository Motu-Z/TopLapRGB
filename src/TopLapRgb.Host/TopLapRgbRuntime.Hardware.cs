using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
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

}
