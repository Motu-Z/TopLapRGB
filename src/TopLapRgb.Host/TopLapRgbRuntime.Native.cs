using System.Globalization;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    /// <summary>辅助设备原厂效果直控：按当前状态计算参数并下发，仅在状态/模式/接入变化时调用。</summary>
    private void SyncNativeDevices()
    {
        if (_slots.Count == 0) return;
        DeviceSlot[] slots;
        lock (_gate)
        {
            if (_stopping) return;
            slots = _slots.ToArray();
        }
        foreach (var slot in slots)
        {
            bool native;
            lock (slot.HwGate) native = slot.Device is INativeEffectDevice;
            if (!native) continue;
            NativeEffectRequest? request;
            lock (_gate)
            {
                if (_stopping) return;
                request = ResolveNativeRequestLocked(slot);
            }
            ApplyNativeRequest(slot, request);
        }
    }

    private NativeEffectRequest? ResolveNativeRequestLocked(DeviceSlot slot)
    {
        var g = _document.Global;
        if (g.RunMode == RunMode.Idle && g.IdleBehavior == IdleBehavior.Blackout) return NativeEffectRequest.Off;
        if (g.RunMode != RunMode.ActiveSoftware) return null;
        if (_idleActive) return NativeEffectRequest.Off;
        var s = slot.State;
        float brightness = (float)Math.Clamp(s.Brightness * (g.MasterBrightness / 100.0), 0, 1);
        if (!s.Enabled || brightness <= 0f) return NativeEffectRequest.Off;
        var layers = ResolveLayersLocked(slot);
        LayerState? layer = null;
        foreach (var item in layers)
        {
            if (item.Visible)
            {
                layer = item;
                break;
            }
        }
        layer ??= layers.Count > 0 ? layers[0] : null;
        string effect = string.IsNullOrWhiteSpace(layer?.Effect) ? "static" : layer!.Effect;
        string color = "#ffffff";
        float speed = 0.5f;
        if (layer?.Params != null)
        {
            if (layer.Params.TryGetValue("color", out string? c) && !string.IsNullOrWhiteSpace(c)) color = c;
            if (layer.Params.TryGetValue("speed", out string? sp)
                && float.TryParse(sp, NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
                speed = Math.Clamp(f, 0f, 1f);
        }
        return new NativeEffectRequest(effect, color, speed, brightness, true);
    }

    private void ApplyNativeRequest(DeviceSlot slot, NativeEffectRequest? request)
    {
        if (request == null) return;
        List<string>? reports = null;
        bool failed = false;
        lock (slot.HwGate)
        {
            if (slot.Device is not INativeEffectDevice native) return;
            if (_hardwareSuspended || !_hardwareOutputEnabled || _calibration.IsActive || slot.Faulted) return;
            if (!slot.Device.SoftwareStreaming && !slot.Device.BeginSoftwareStreaming())
            {
                if (slot.Device.Faulted)
                {
                    StopHardwareWithoutHandBackLocked(slot, ref reports);
                    failed = true;
                }
                else if (!slot.StartFailLogged)
                {
                    slot.StartFailLogged = true;
                    AddReport(ref reports, "进入原厂灯效模式失败，硬件输出已跳过");
                }
            }
            else if (slot.LastNativeRequest is { } last && last == request)
            {
                slot.StartFailLogged = false;
            }
            else if (!native.ApplyNativeEffect(request))
            {
                AddReport(ref reports, "辅助设备灯效写入失败，已停止硬件输出");
                StopHardwareWithoutHandBackLocked(slot, ref reports);
                failed = true;
            }
            else
            {
                slot.LastNativeRequest = request;
                slot.StartFailLogged = false;
            }
        }
        FlushReports(reports);
        if (failed) TryStartRecovery(slot);
    }
}
