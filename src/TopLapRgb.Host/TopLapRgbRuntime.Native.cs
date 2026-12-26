using System.Globalization;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    private static readonly HashSet<string> StaticSourceEffects = new(StringComparer.OrdinalIgnoreCase)
    {
        "static", "static-solid", "static-gradient", "static-zone", "custom-paint",
    };

    /// <summary>辅助设备原厂效果直控：按当前状态计算参数并下发，仅在状态/模式/接入变化时调用；平滑动画交给硬件自己渲染，不按帧周期写入。</summary>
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
        string sourceEffect = string.IsNullOrWhiteSpace(layer?.Effect) ? "static" : layer!.Effect.Trim();
        bool linkedToPrimary = string.Equals(s.SyncMode, "linked", StringComparison.Ordinal)
            && !string.Equals(g.PrimaryDeviceKey, slot.Key, StringComparison.Ordinal)
            && FindSlotByKeyLocked(g.PrimaryDeviceKey)?.Device != null;
        bool multiColor = TryResolveLayerColor(layer, out string color);
        string effect = ResolveNativeEffect(sourceEffect, slot.Capabilities, linkedToPrimary, multiColor);
        float speed = 0.5f;
        if (layer?.Params != null
            && layer.Params.TryGetValue("speed", out string? sp)
            && float.TryParse(sp, NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
            speed = Math.Clamp(f, 0f, 1f);
        return new NativeEffectRequest(effect, color, speed, brightness, true);
    }

    private static string ResolveNativeEffect(string sourceEffect, DeviceCapabilities caps, bool linkedToPrimary, bool multiColor)
    {
        // 先看颜色：跟随主键盘且主键盘无单一主色时，附属灯只要支持混色循环就交给硬件原生循环，避免被呼吸等直通效果截胡。
        if (linkedToPrimary && multiColor && IsNativeEffectSupported(caps, "color-cycle")) return "color-cycle";
        string? direct = MapDirectNativeEffect(sourceEffect);
        if (direct != null && IsNativeEffectSupported(caps, direct)) return direct;
        if (!linkedToPrimary) return sourceEffect;
        // 单色或附属灯不支持混色：静态源退回静态，动态源退回呼吸，把平滑动画交给硬件，绝不硬切固定七彩。
        string preferred = StaticSourceEffects.Contains(sourceEffect) ? "static" : "breathing";
        return PickFallbackNativeEffect(preferred, caps.SupportedEffects);
    }

    private static string? MapDirectNativeEffect(string sourceEffect) => sourceEffect.Trim().ToLowerInvariant() switch
    {
        "static" or "static-solid" => "static",
        "breathing" => "breathing",
        "wave" => "wave",
        "rain" => "rain",
        "color-cycle" => "color-cycle",
        _ => null,
    };

    private static bool IsNativeEffectSupported(DeviceCapabilities caps, string effect)
    {
        string[]? supported = caps.SupportedEffects;
        return supported == null || supported.Contains(effect, StringComparer.OrdinalIgnoreCase);
    }

    private static string PickFallbackNativeEffect(string preferred, string[]? supported)
    {
        if (supported == null || supported.Length == 0) return preferred;
        if (supported.Contains(preferred, StringComparer.OrdinalIgnoreCase)) return preferred;
        string alternate = preferred == "static" ? "breathing" : "static";
        if (supported.Contains(alternate, StringComparer.OrdinalIgnoreCase)) return alternate;
        foreach (string id in supported)
            if (!string.Equals(id, "color-cycle", StringComparison.OrdinalIgnoreCase)) return id.ToLowerInvariant();
        return preferred;
    }

    /// <summary>解析图层代表色，返回是否为无单一主色的多色；多色时取饱和度最高的一色，不做 RGB 平均。</summary>
    private static bool TryResolveLayerColor(LayerState? layer, out string color)
    {
        color = "#ffffff";
        var p = layer?.Params;
        if (p == null) return false;
        string mode = p.TryGetValue("colorMode", out string? rawMode) ? (rawMode ?? "").Trim().ToLowerInvariant() : "";
        int count;
        if (mode == "single")
        {
            count = CountColors([p.GetValueOrDefault("color")], out color);
        }
        else if (mode == "dual")
        {
            // 次色仅作暗部/谷底修饰的灯效按主色处理，避免辅色很轻也被当成多彩。
            if (EffectCatalog.IsDualSecondaryShading(layer?.Effect))
            {
                count = CountColors([p.GetValueOrDefault("color")], out color);
            }
            else
            {
                count = CountColors([p.GetValueOrDefault("color"), p.GetValueOrDefault("color2")], out color);
            }
        }
        else
        {
            count = CountPaletteColors(p.GetValueOrDefault("palette"), out color);
            if (count == 0)
            {
                string?[] fallback = mode == "multi"
                    ? [p.GetValueOrDefault("color")]
                    : [p.GetValueOrDefault("color"), p.GetValueOrDefault("color2")];
                count = CountColors(fallback, out color);
            }
        }
        return count > 1;
    }

    private static int CountPaletteColors(string? palette, out string dominant)
    {
        if (string.IsNullOrWhiteSpace(palette))
        {
            dominant = "#ffffff";
            return 0;
        }
        return CountColors(palette.Split(','), out dominant);
    }

    private static int CountColors(IEnumerable<string?> raws, out string dominant)
    {
        var colors = new List<RgbColor>();
        foreach (string? raw in raws)
        {
            if (!IsColorValue(raw) || !RgbColor.TryFromHex(raw!.Trim(), out var c)) continue;
            if (!colors.Contains(c)) colors.Add(c);
        }
        dominant = colors.Count == 0 ? "#ffffff" : MostSaturated(colors);
        return colors.Count;
    }

    private static string MostSaturated(List<RgbColor> colors)
    {
        var best = colors[0];
        double bestSat = Saturation(best);
        for (int i = 1; i < colors.Count; i++)
        {
            double sat = Saturation(colors[i]);
            if (sat > bestSat + 1e-9)
            {
                best = colors[i];
                bestSat = sat;
            }
        }
        return $"#{best.R:X2}{best.G:X2}{best.B:X2}";
    }

    private static double Saturation(RgbColor c)
    {
        int max = Math.Max(c.R, Math.Max(c.G, c.B));
        int min = Math.Min(c.R, Math.Min(c.G, c.B));
        return max == 0 ? 0 : (max - min) / (double)max;
    }

    private static bool IsColorValue(string? raw) => !string.IsNullOrWhiteSpace(raw) && RgbColor.TryFromHex(raw.Trim(), out _);

    private void ApplyNativeRequest(DeviceSlot slot, NativeEffectRequest? request)
    {
        if (request == null) return;
        List<string>? reports = null;
        bool failed = false;
        bool visualChanged = false;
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
                NativeEffectRequest? prev = slot.LastNativeRequest;
                slot.LastNativeRequest = request;
                slot.StartFailLogged = false;
                visualChanged = !string.Equals(prev?.Color, request.Color, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(prev?.Effect, request.Effect, StringComparison.OrdinalIgnoreCase);
            }
        }
        FlushReports(reports);
        if (visualChanged) NativeRequestChanged?.Invoke(slot.Key, request.Color, request.Effect);
        if (failed) TryStartRecovery(slot);
    }
}
