using TopLapRgb.Core;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    private const int PumpMaintenanceIntervalMs = 250;
    private const int PumpIdleWaitMs = 250;

    /// <summary>帧输出泵：独占单槽的后台写帧与周期性维护，渲染线程只投递最新帧，不被 HID 长尾阻塞。</summary>
    private sealed class SlotOutputPump
    {
        private readonly TopLapRgbRuntime _runtime;
        private readonly DeviceSlot _slot;
        private readonly object _mailGate = new();
        private readonly AutoResetEvent _signal = new(false);
        private LinearRgba[] _mailFrame = [];
        private LinearRgba[] _workFrame = [];
        private int _pendingVersion;
        private int _completedVersion;
        private double _pendingMinInterval = 0.1;
        private double _postAtMs;
        private int _lastPickupLagMs;
        private long _writeTotalMicros;
        private int _writeCount;
        private int _writeFailureCount;
        private int _dirtySkipped;
        private int _heartbeatCount;
        private volatile bool _stopping;
        private Thread? _thread;
        private long _nextMaintenanceMs;

        public SlotOutputPump(TopLapRgbRuntime runtime, DeviceSlot slot)
        {
            _runtime = runtime;
            _slot = slot;
        }

        public void Start()
        {
            lock (_mailGate)
            {
                if (_stopping || _thread != null) return;
                _thread = new Thread(Run)
                {
                    IsBackground = true,
                    Name = "TopLapRgb.HwOut",
                    Priority = ThreadPriority.AboveNormal,
                };
                _thread.Start();
            }
        }

        public void Stop()
        {
            Thread? thread;
            lock (_mailGate)
            {
                if (_stopping) return;
                _stopping = true;
                thread = _thread;
            }
            try { _signal.Set(); }
            catch (ObjectDisposedException) { }
            if (thread != null && thread != Thread.CurrentThread)
            {
                if (!thread.Join(3000)) return;
            }
            try { _signal.Dispose(); }
            catch (ObjectDisposedException) { }
        }

        public int LastPickupLagMs => Volatile.Read(ref _lastPickupLagMs);
        public long WriteTotalMicros => Interlocked.Read(ref _writeTotalMicros);
        public int WriteCount => Volatile.Read(ref _writeCount);
        public int WriteFailureCount => Volatile.Read(ref _writeFailureCount);
        public int DirtySkipped => Volatile.Read(ref _dirtySkipped);
        public int HeartbeatCount => Volatile.Read(ref _heartbeatCount);

        public void Post(ReadOnlySpan<LinearRgba> frame, double minInterval)
        {
            lock (_mailGate)
            {
                if (_stopping) return;
                if (_mailFrame.Length != frame.Length) _mailFrame = new LinearRgba[frame.Length];
                frame.CopyTo(_mailFrame);
                _pendingMinInterval = minInterval;
                _postAtMs = _runtime._clock.Elapsed.TotalMilliseconds;
                _pendingVersion++;
                Volatile.Write(ref _slot.HwPending, 1);
            }
            try { _signal.Set(); }
            catch (ObjectDisposedException) { }
        }

        public void DiscardPending()
        {
            lock (_mailGate)
            {
                _completedVersion = _pendingVersion;
                Volatile.Write(ref _slot.HwPending, 0);
            }
        }

        private void Run()
        {
            while (!_stopping)
            {
                try
                {
                    bool handled = SubmitLatest();
                    RunMaintenance();
                    if (!_stopping && !handled && !HasPending())
                    {
                        try { _signal.WaitOne(PumpIdleWaitMs); }
                        catch (ObjectDisposedException) { break; }
                    }
                }
                catch (Exception ex)
                {
                    _runtime.Report("硬件输出线程异常：" + ex.GetType().Name + " " + ex.Message);
                    try { _signal.WaitOne(50); }
                    catch (ObjectDisposedException) { break; }
                }
            }
        }

        private bool HasPending()
        {
            lock (_mailGate) return _pendingVersion > _completedVersion;
        }

        private bool TryTakeJob(out int version, out double minInterval)
        {
            lock (_mailGate)
            {
                version = _pendingVersion;
                minInterval = _pendingMinInterval;
                if (_pendingVersion <= _completedVersion) return false;
                if (_workFrame.Length != _mailFrame.Length) _workFrame = new LinearRgba[_mailFrame.Length];
                _mailFrame.CopyTo(_workFrame);
                double lag = _runtime._clock.Elapsed.TotalMilliseconds - _postAtMs;
                Volatile.Write(ref _lastPickupLagMs, (int)Math.Clamp(lag, 0.0, 1_000_000.0));
                return true;
            }
        }

        private void Complete(int version)
        {
            lock (_mailGate)
            {
                if (version > _completedVersion) _completedVersion = version;
                Volatile.Write(ref _slot.HwPending, _pendingVersion > _completedVersion ? 1 : 0);
            }
        }

        /// <summary>尝试处理 mailbox 中的最新帧；返回 false 表示当前没有可处理的任务。</summary>
        private bool SubmitLatest()
        {
            if (!TryTakeJob(out int version, out double minInterval)) return false;
            DeviceSlot slot = _slot;

            // 0 = drop/dedup, 1 = throttle wait, 2 = wake idle, 3 = begin streaming, 4 = submit frame
            int action;
            int epoch = 0;
            ILightingDevice? device = null;
            int waitMs = 0;
            double submitAt = 0;
            List<string>? preReports = null;
            bool preFaulted = false;
            lock (slot.HwGate)
            {
                if (_stopping || !slot.SoftwareOutputDesired || _runtime._hardwareSuspended || slot.Faulted
                    || slot.Device == null || slot.Device is INativeEffectDevice || _runtime._calibration.IsActive)
                {
                    action = 0;
                }
                else if (slot.Device.Faulted)
                {
                    _runtime.StopHardwareWithoutHandBackLocked(slot, ref preReports);
                    preFaulted = true;
                    action = 0;
                }
                else
                {
                    device = slot.Device;
                    epoch = Volatile.Read(ref slot.OutputEpoch);
                    if (device is IDeviceIdleControl { IsIdleSleeping: true })
                    {
                        action = 2;
                    }
                    else if (!device.SoftwareStreaming)
                    {
                        action = 3;
                    }
                    else
                    {
                        if (!slot.SoftwareOutput)
                        {
                            InvalidateSubmittedFrameLocked(slot);
                            _runtime.SetSoftwareOutputLocked(slot, true);
                        }
                        bool sameFrame = slot.HasSubmittedFrame && slot.LastSubmittedFrame.AsSpan().SequenceEqual(_workFrame);
                        IFrameWritePolicy? policy = device as IFrameWritePolicy;
                        int heartbeatSec = policy?.FrameHeartbeatSeconds ?? 0;
                        bool heartbeatDue = slot.HasSubmittedFrame && heartbeatSec > 0
                            && _runtime._clock.Elapsed.TotalSeconds - slot.LastSubmitTime >= heartbeatSec;
                        bool withinTolerance = !sameFrame && slot.HasSubmittedFrame && policy != null && policy.FrameToleranceRgb > 0
                            && FramesWithinTolerance(slot.LastSubmittedFrame, _workFrame, Math.Clamp(policy.FrameToleranceRgb, 0, 255));
                        if (sameFrame && !heartbeatDue)
                        {
                            action = 0;
                        }
                        else if (withinTolerance && !heartbeatDue)
                        {
                            Interlocked.Increment(ref _dirtySkipped);
                            action = 0;
                        }
                        else if (slot.HasSubmittedFrame && minInterval > 0
                            && _runtime._clock.Elapsed.TotalSeconds - slot.LastSubmitTime < minInterval)
                        {
                            double remaining = slot.LastSubmitTime + minInterval - _runtime._clock.Elapsed.TotalSeconds;
                            waitMs = Math.Max(1, (int)Math.Ceiling(remaining * 1000.0));
                            action = 1;
                        }
                        else
                        {
                            submitAt = _runtime._clock.Elapsed.TotalSeconds;
                            if (heartbeatDue) Interlocked.Increment(ref _heartbeatCount);
                            action = 4;
                        }
                    }
                }
            }

            if (action == 0)
            {
                if (preFaulted)
                {
                    _runtime.FlushReports(preReports);
                    _runtime.TryStartRecovery(slot);
                    _runtime.RequestWake();
                }
                Complete(version);
                return true;
            }
            if (action == 1)
            {
                try { _signal.WaitOne(waitMs); }
                catch (ObjectDisposedException) { return false; }
                return true;
            }
            if (action == 2)
            {
                var idle = (IDeviceIdleControl)device!;
                bool woke = false;
                Exception? error = null;
                lock (slot.IoGate)
                {
                    if (Volatile.Read(ref slot.OutputEpoch) == epoch && !_stopping)
                    {
                        try { woke = idle.ExitIdleSleep(); }
                        catch (Exception ex) { error = ex; }
                    }
                    else
                    {
                        return true;
                    }
                }
                List<string>? reports = null;
                bool faulted = false;
                lock (slot.HwGate)
                {
                    if (epoch == Volatile.Read(ref slot.OutputEpoch) && ReferenceEquals(slot.Device, device) && !_stopping)
                    {
                        if (woke || !idle.IsIdleSleeping)
                        {
                            InvalidateSubmittedFrameLocked(slot);
                        }
                        else
                        {
                            AddReport(ref reports, error != null
                                ? "空闲唤醒恢复异常：" + error.GetType().Name + " " + error.Message
                                : "空闲唤醒恢复失败，已停止硬件输出");
                            _runtime.StopHardwareWithoutHandBackLocked(slot, ref reports);
                            faulted = true;
                        }
                    }
                }
                _runtime.FlushReports(reports);
                if (faulted)
                {
                    _runtime.TryStartRecovery(slot);
                    _runtime.RequestWake();
                }
                return true;
            }
            if (action == 3)
            {
                ILightingDevice target = device!;
                bool begun = false;
                Exception? error = null;
                lock (slot.IoGate)
                {
                    if (Volatile.Read(ref slot.OutputEpoch) == epoch && !_stopping)
                    {
                        try { begun = target.BeginSoftwareStreaming(); }
                        catch (Exception ex) { error = ex; }
                    }
                    else
                    {
                        return true;
                    }
                }
                List<string>? reports = null;
                bool faulted = false;
                lock (slot.HwGate)
                {
                    if (epoch == Volatile.Read(ref slot.OutputEpoch) && ReferenceEquals(slot.Device, target) && !_stopping)
                    {
                        if (begun)
                        {
                            InvalidateSubmittedFrameLocked(slot);
                            _runtime.SetSoftwareOutputLocked(slot, true);
                            slot.StartFailLogged = false;
                        }
                        else
                        {
                            if (error != null) AddReport(ref reports, "进入软件灯效模式异常：" + error.GetType().Name + " " + error.Message);
                            if (target.Faulted)
                            {
                                _runtime.StopHardwareWithoutHandBackLocked(slot, ref reports);
                                faulted = true;
                            }
                            else if (!slot.StartFailLogged)
                            {
                                slot.StartFailLogged = true;
                                AddReport(ref reports, "进入软件灯效模式失败，硬件输出已跳过");
                            }
                        }
                    }
                }
                _runtime.FlushReports(reports);
                if (faulted)
                {
                    _runtime.TryStartRecovery(slot);
                    _runtime.RequestWake();
                }
                if (!begun) Complete(version);
                return true;
            }

            ILightingDevice currentDevice = device!;
            bool submitted = false;
            Exception? submitError = null;
            double writeStartMs = _runtime._clock.Elapsed.TotalMilliseconds;
            lock (slot.IoGate)
            {
                if (Volatile.Read(ref slot.OutputEpoch) != epoch || _stopping) return true;
                try { submitted = currentDevice.SubmitFrame(_workFrame); }
                catch (Exception ex) { submitError = ex; }
            }
            double writeMs = _runtime._clock.Elapsed.TotalMilliseconds - writeStartMs;
            Interlocked.Add(ref _writeTotalMicros, (long)(Math.Max(0.0, writeMs) * 1000.0));
            Interlocked.Increment(ref _writeCount);
            if (submitError != null || !submitted) Interlocked.Increment(ref _writeFailureCount);
            List<string>? reports2 = null;
            bool faulted2 = false;
            lock (slot.HwGate)
            {
                if (epoch == Volatile.Read(ref slot.OutputEpoch) && ReferenceEquals(slot.Device, currentDevice) && !_stopping)
                {
                    if (submitError != null)
                    {
                        AddReport(ref reports2, "硬件帧写入异常：" + submitError.GetType().Name + " " + submitError.Message);
                        _runtime.StopHardwareWithoutHandBackLocked(slot, ref reports2);
                        faulted2 = true;
                    }
                    else if (!submitted)
                    {
                        AddReport(ref reports2, "硬件帧写入失败，已停止硬件输出");
                        _runtime.StopHardwareWithoutHandBackLocked(slot, ref reports2);
                        faulted2 = true;
                    }
                    else
                    {
                        if (slot.LastSubmittedFrame.Length != _workFrame.Length)
                            slot.LastSubmittedFrame = new LinearRgba[_workFrame.Length];
                        _workFrame.CopyTo(slot.LastSubmittedFrame, 0);
                        slot.HasSubmittedFrame = true;
                        slot.LastSubmitTime = submitAt;
                        slot.StartFailLogged = false;
                        _runtime.SetSoftwareOutputLocked(slot, true);
                    }
                }
            }
            _runtime.FlushReports(reports2);
            if (faulted2)
            {
                _runtime.TryStartRecovery(slot);
                _runtime.RequestWake();
            }
            Complete(version);
            return true;
        }

        private void RunMaintenance()
        {
            if (!_runtime._started) return;
            long nowMs = Environment.TickCount64;
            if (nowMs < _nextMaintenanceMs) return;
            _nextMaintenanceMs = nowMs + PumpMaintenanceIntervalMs;
            DeviceSlot slot = _slot;
            IDeviceMaintenance maintenance;
            int epoch;
            lock (slot.HwGate)
            {
                if (_stopping || _runtime._hardwareSuspended || slot.Faulted
                    || _runtime._calibration.IsActive || slot.Device is not IDeviceMaintenance target)
                    return;
                maintenance = target;
                epoch = Volatile.Read(ref slot.OutputEpoch);
            }
            DeviceMaintenanceResult result = DeviceMaintenanceResult.Ok;
            int percent = -1;
            Exception? error = null;
            lock (slot.IoGate)
            {
                if (Volatile.Read(ref slot.OutputEpoch) != epoch || _stopping) return;
                try { result = maintenance.Maintain(out percent); }
                catch (Exception ex) { error = ex; }
            }
            List<string>? reports = null;
            bool external = false;
            bool brightness = false;
            bool faulted = false;
            lock (slot.HwGate)
            {
                if (error != null)
                {
                    AddReport(ref reports, "设备维护异常：" + error.GetType().Name + " " + error.Message);
                }
                else if (epoch == Volatile.Read(ref slot.OutputEpoch) && ReferenceEquals(slot.Device, maintenance) && !_stopping)
                {
                    switch (result)
                    {
                        case DeviceMaintenanceResult.ExternalControlDetected:
                            AddReport(ref reports, "检测到外部灯效接管");
                            external = true;
                            break;
                        case DeviceMaintenanceResult.Disconnected:
                            AddReport(ref reports, "设备通道已断开，停止硬件输出");
                            _runtime.StopHardwareWithoutHandBackLocked(slot, ref reports);
                            faulted = true;
                            break;
                        case DeviceMaintenanceResult.OutcomeUnknown:
                            AddReport(ref reports, "设备控制结果未知，已停止写入");
                            _runtime.StopHardwareWithoutHandBackLocked(slot, ref reports);
                            faulted = true;
                            break;
                        case DeviceMaintenanceResult.BrightnessChanged:
                            brightness = percent >= 0;
                            break;
                    }
                }
            }
            _runtime.FlushReports(reports);
            if (external) _runtime.ExternalControlDetected?.Invoke();
            else if (brightness) _runtime.HardwareBrightnessChanged?.Invoke(percent);
            if (faulted)
            {
                _runtime.TryStartRecovery(slot);
                _runtime.RequestWake();
            }
        }
    }

    private static bool FramesWithinTolerance(ReadOnlySpan<LinearRgba> a, ReadOnlySpan<LinearRgba> b, int toleranceRgb)
    {
        if (a.Length != b.Length || toleranceRgb <= 0) return false;
        bool aBlack = true, bBlack = true;
        for (int i = 0; i < a.Length; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.R > 0f || x.G > 0f || x.B > 0f) aBlack = false;
            if (y.R > 0f || y.G > 0f || y.B > 0f) bBlack = false;
            if (Math.Abs(LinearRgba.ToSrgbByte(x.R) - LinearRgba.ToSrgbByte(y.R)) > toleranceRgb
                || Math.Abs(LinearRgba.ToSrgbByte(x.G) - LinearRgba.ToSrgbByte(y.G)) > toleranceRgb
                || Math.Abs(LinearRgba.ToSrgbByte(x.B) - LinearRgba.ToSrgbByte(y.B)) > toleranceRgb)
                return false;
        }
        // 全黑帧视为关键状态，始终精确下发。
        return !aBlack && !bBlack;
    }

    private void PostHardwareFrame(DeviceSlot slot, double minInterval)
    {
        slot.Pump?.Post(slot.HwFrame, minInterval);
    }

    private void StartSlotPumps()
    {
        foreach (var slot in SnapshotSlots()) slot.Pump?.Start();
    }

    private void StopSlotPumps()
    {
        foreach (var slot in SnapshotSlots())
        {
            try { slot.Pump?.Stop(); }
            catch (Exception ex) { Report("停止帧泵异常：" + ex.GetType().Name + " " + ex.Message); }
        }
    }
}
