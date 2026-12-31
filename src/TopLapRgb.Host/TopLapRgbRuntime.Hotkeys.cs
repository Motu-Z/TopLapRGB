using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    private void EnqueueStatePersist(LightingStateDocument state) => _statePersist?.Enqueue(state);

    private void StartHotkeys()
    {
        _hotkeyGate.Wait();
        try
        {
            StartHotkeysCore();
        }
        finally
        {
            _hotkeyGate.Release();
        }
    }

    private void StartHotkeysCore()
    {
        var config = _hotkeyConfig;
        if (config is not { Enabled: true }) return;
        var actions = _hotkeyActions;
        if (actions.Count > 0)
        {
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
            foreach (int code in actions.Keys)
            {
                try { _hotkeySubscriptions.Add(source.Subscribe(code, HandleAcpiKeyCode)); }
                catch (Exception ex)
                {
                    Report("订阅 ACPI 热键失败：" + ex.GetType().Name + " " + ex.Message);
                }
            }
            if (_ownedKeySource != null) _ownedKeySource.Start();
        }
        var globalBindings = config.GlobalBindings;
        if (globalBindings is not { Count: > 0 }) return;
        IGlobalHotkeySource globalSource;
        if (_injectedGlobalHotkeySource != null)
        {
            globalSource = _injectedGlobalHotkeySource;
        }
        else
        {
            var owned = new Win32GlobalHotkeySource(Report);
            _ownedGlobalHotkeySource = owned;
            globalSource = owned;
        }
        try { globalSource.Start(); }
        catch (Exception ex)
        {
            Report("启动全局热键源失败：" + ex.GetType().Name + " " + ex.Message);
        }
        foreach (var binding in globalBindings)
        {
            var action = binding.Action;
            try
            {
                var subscription = globalSource.Subscribe(binding.Modifiers, binding.VirtualKey, () => HandleGlobalHotkey(action));
                if (subscription == null)
                {
                    Report($"全局热键注册失败，已跳过（modifiers={binding.Modifiers}，vk={binding.VirtualKey}，action={action}）");
                    continue;
                }
                _globalHotkeySubscriptions.Add(subscription);
                Report($"全局热键已注册（modifiers={binding.Modifiers}，vk={binding.VirtualKey}，action={action}）");
            }
            catch (Exception ex)
            {
                Report($"订阅全局热键失败（modifiers={binding.Modifiers}，vk={binding.VirtualKey}）：{ex.GetType().Name} {ex.Message}");
            }
        }
    }

    public HotkeyConfig GetHotkeys() => _hotkeyConfig ?? new HotkeyConfig
    {
        Enabled = false,
        BrightnessStepPercent = HotkeyConfig.DefaultBrightnessStepPercent,
        Bindings = [],
    };

    public async Task<HotkeyConfig> ApplyHotkeysAsync(HotkeyConfig? config)
    {
        var normalized = ApplyDefaultHotkeyBindings((config ?? HotkeyConfig.CreateDefault()).Normalize());
        await _hotkeyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopHotkeysCoreAsync().ConfigureAwait(false);
            var actions = new Dictionary<int, HotkeyAction>();
            if (normalized.Enabled)
            {
                foreach (var binding in normalized.Bindings ?? [])
                    actions[binding.Code] = binding.Action;
            }
            _hotkeyConfig = normalized;
            _hotkeyActions = actions;
            if (!_stopping) StartHotkeysCore();
        }
        finally
        {
            _hotkeyGate.Release();
        }
        Report(normalized.Enabled
            ? $"热键配置已更新：启用 {normalized.Bindings?.Count ?? 0} 项，步长 {normalized.BrightnessStepPercent}%"
            : "热键配置已更新：已关闭");
        return normalized;
    }

    private async Task StopHotkeysAsync()
    {
        await _hotkeyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopHotkeysCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _hotkeyGate.Release();
        }
    }

    private async Task StopHotkeysCoreAsync()
    {
        foreach (var subscription in _hotkeySubscriptions)
        {
            try { subscription.Dispose(); }
            catch (Exception ex) { Report(LogSeverity.Debug, "释放热键订阅异常：" + ex.GetType().Name + " " + ex.Message); }
        }
        _hotkeySubscriptions.Clear();
        var owned = _ownedKeySource;
        if (owned != null)
        {
            try { await owned.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { Report(LogSeverity.Debug, "释放热键源异常：" + ex.GetType().Name + " " + ex.Message); }
            _ownedKeySource = null;
        }
        foreach (var subscription in _globalHotkeySubscriptions)
        {
            try { subscription.Dispose(); }
            catch (Exception ex) { Report(LogSeverity.Debug, "释放全局热键订阅异常：" + ex.GetType().Name + " " + ex.Message); }
        }
        _globalHotkeySubscriptions.Clear();
        var ownedGlobal = _ownedGlobalHotkeySource;
        if (ownedGlobal != null)
        {
            try { await ownedGlobal.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { Report(LogSeverity.Debug, "释放全局热键源异常：" + ex.GetType().Name + " " + ex.Message); }
            _ownedGlobalHotkeySource = null;
        }
    }

    internal void HandleAcpiKeyCode(int code)
    {
        if (!_hotkeyActions.TryGetValue(code, out var action)) return;
        var config = _hotkeyConfig;
        if (config == null) return;
        switch (action)
        {
            case HotkeyAction.RestoreSoftware:
            case HotkeyAction.RestoreAndNextEffect:
                HandleAcpiRestoreKey(code, action);
                return;
            case HotkeyAction.BrightnessDown:
            case HotkeyAction.BrightnessUp:
                break;
            default:
                return;
        }
        int currentPercent = 0;
        int nextPercent = 0;
        (LightingStateDocument Changed, bool HardwareChanged, AppLifecycle Lifecycle)? result = null;
        lock (_gate)
        {
            if (_stopping) return;
            currentPercent = Math.Clamp(_document.Global.MasterBrightness, 0, 100);
            nextPercent = IsBrightnessCycleKey(code) && action == HotkeyAction.BrightnessUp
                ? NextCycleBrightnessPercent(currentPercent, config.BrightnessStepPercent)
                : NextBrightnessPercent(currentPercent, action, config.BrightnessStepPercent);
            result = ApplyHotkeyDocumentLocked(doc => doc.Global.MasterBrightness = nextPercent);
        }
        if (result == null) return;
        FinishHotkeyChange(result.Value, "hotkey");
        CompleteAcpiHotkey($"ACPI 热键 {code}：亮度 {currentPercent}% → {nextPercent}%");
    }

    private void HandleAcpiRestoreKey(int code, HotkeyAction action)
    {
        string message = "";
        (LightingStateDocument Changed, bool HardwareChanged, AppLifecycle Lifecycle)? result = null;
        lock (_gate)
        {
            if (_stopping) return;
            var previous = _document.Global.Lifecycle;
            string from = "";
            string to = "";
            result = ApplyHotkeyDocumentLocked(doc =>
            {
                doc.Global.Lifecycle = AppLifecycle.Active;
                RestoreFirmwareSourcesToSoftware(doc);
                if (action == HotkeyAction.RestoreAndNextEffect)
                {
                    var first = FirstVisibleLayer(doc);
                    if (first != null)
                    {
                        from = first.Effect;
                        to = NextEffectId(from);
                    }
                    AdvanceVisibleEffects(doc);
                }
            });
            if (action == HotkeyAction.RestoreAndNextEffect)
            {
                message = from.Length > 0
                    ? $"ACPI 热键 {code}：restoreAndNextEffect {previous}→Active，灯效 {from}→{to}"
                    : $"ACPI 热键 {code}：restoreAndNextEffect {previous}→Active，无可见图层跳过灯效切换";
            }
            else
            {
                message = $"ACPI 热键 {code}：restoreSoftware {previous}→Active";
            }
            if (result != null && action == HotkeyAction.RestoreAndNextEffect)
                NotifyManualSystemRuleSwitchLocked();
        }
        if (result == null)
        {
            Report(message);
            return;
        }
        FinishHotkeyChange(result.Value, "hotkey");
        CompleteAcpiHotkey(message);
    }

    private static void RestoreFirmwareSourcesToSoftware(LightingStateDocument doc)
    {
        foreach (var state in doc.Devices.Values)
            if (state.ControlSource == DeviceControlSource.Firmware)
                state.ControlSource = DeviceControlSource.Software;
    }

    private void CompleteAcpiHotkey(string message)
    {
        List<string>? reports = null;
        List<(DeviceSlot Slot, bool Immediate)> recoveries = new();
        foreach (var slot in SnapshotSlots())
        {
            lock (slot.HwGate)
            {
                if (slot.SoftwareOutputDesired && slot.Device != null && slot.Device.SoftwareStreaming
                    && !_hardwareSuspended && !slot.Faulted)
                {
                    BumpOutputEpochLocked(slot);
                    bool reentered;
                    lock (slot.IoGate) reentered = slot.Device.ReenterSoftwareStreaming();
                    if (!reentered)
                    {
                        if (slot.Device.Faulted) StopHardwareWithoutHandBackLocked(slot, ref reports);
                        else AddReport(ref reports, "ACPI 热键后重进软件流失败");
                    }
                    else
                    {
                        InvalidateSubmittedFrameLocked(slot);
                    }
                }
                if (slot.RecoveryNeeded)
                {
                    slot.RecoveryNeeded = false;
                    recoveries.Add((slot, slot.RecoveryImmediate));
                    slot.RecoveryImmediate = false;
                }
            }
        }
        RequestFrameNow();
        FlushReports(reports);
        foreach (var (slot, immediate) in recoveries) StartRecovery(slot, immediate);
        Report(message);
    }

    internal void HandleGlobalHotkey(HotkeyAction action)
    {
        if (action is HotkeyAction.PeekSystemRule or HotkeyAction.ToggleSystemRule)
        {
            HandleSystemRuleHotkey(action);
            return;
        }
        switch (action)
        {
            case HotkeyAction.ToggleLighting:
            case HotkeyAction.NextEffect:
            case HotkeyAction.RestoreSoftware:
            case HotkeyAction.RestoreAndNextEffect:
                break;
            default:
                return;
        }
        string message = "";
        (LightingStateDocument Changed, bool HardwareChanged, AppLifecycle Lifecycle)? result = null;
        lock (_gate)
        {
            if (_stopping) return;
            var previousLifecycle = _document.Global.Lifecycle;
            if (action == HotkeyAction.NextEffect)
            {
                bool any = _slots.Any(s => s.State.Layers.Any(l => l.Visible));
                if (!any)
                {
                    message = "全局热键：切换灯效跳过（无可见图层）";
                }
                else
                {
                    string from = "", to = "";
                    result = ApplyHotkeyDocumentLocked(doc =>
                    {
                        var first = FirstVisibleLayer(doc);
                        if (first != null)
                        {
                            from = first.Effect;
                            to = NextEffectId(from);
                        }
                        AdvanceVisibleEffects(doc);
                    });
                    message = $"全局热键：切换灯效 {from}→{to}";
                }
            }
            else if (action == HotkeyAction.ToggleLighting)
            {
                var target = previousLifecycle == AppLifecycle.Active ? AppLifecycle.Idle : AppLifecycle.Active;
                result = ApplyHotkeyDocumentLocked(doc => doc.Global.Lifecycle = target);
                message = $"全局热键：灯效开关 {previousLifecycle}→{target}";
            }
            else
            {
                string from = "", to = "";
                result = ApplyHotkeyDocumentLocked(doc =>
                {
                    doc.Global.Lifecycle = AppLifecycle.Active;
                    RestoreFirmwareSourcesToSoftware(doc);
                    if (action == HotkeyAction.RestoreAndNextEffect)
                    {
                        var first = FirstVisibleLayer(doc);
                        if (first != null)
                        {
                            from = first.Effect;
                            to = NextEffectId(from);
                        }
                        AdvanceVisibleEffects(doc);
                    }
                });
                if (action == HotkeyAction.RestoreAndNextEffect)
                {
                    message = from.Length > 0
                        ? $"全局热键：restoreAndNextEffect {previousLifecycle}→Active，灯效 {from}→{to}"
                        : $"全局热键：restoreAndNextEffect {previousLifecycle}→Active，无可见图层跳过灯效切换";
                }
                else
                {
                    message = $"全局热键：restoreSoftware {previousLifecycle}→Active";
                }
            }
            if (result != null && action is HotkeyAction.NextEffect or HotkeyAction.RestoreAndNextEffect)
                NotifyManualSystemRuleSwitchLocked();
        }
        if (result == null)
        {
            Report(message);
            return;
        }
        FinishHotkeyChange(result.Value, "hotkey");
        RequestFrameNow();
        Report(message);
    }

    private static DeviceLightingState? FirstVisibleDevice(LightingStateDocument doc)
    {
        foreach (var state in doc.Devices.Values)
            if (state.Layers.Any(l => l.Visible)) return state;
        return null;
    }

    private static LayerState? FirstVisibleLayer(LightingStateDocument doc) =>
        FirstVisibleDevice(doc)?.Layers.FirstOrDefault(l => l.Visible);

    private void AdvanceVisibleEffects(LightingStateDocument doc)
    {
        foreach (var state in doc.Devices.Values)
        {
            var layer = state.Layers.FirstOrDefault(l => l.Visible);
            if (layer != null) layer.Effect = NextEffectId(layer.Effect);
        }
    }

    private string NextEffectId(string currentEffect) => NextEffectIdStatic(currentEffect);

    private string NextEffectIdStatic(string currentEffect) => NextEffectIdCore(Effects, currentEffect);

    private static string NextEffectIdCore(IReadOnlyList<LightEffect> effects, string currentEffect)
    {
        if (effects.Count == 0) return currentEffect;
        int index = -1;
        for (int i = 0; i < effects.Count; i++)
        {
            if (string.Equals(effects[i].Id, currentEffect, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        return effects[(index + 1) % effects.Count].Id;
    }

    private (LightingStateDocument Changed, bool HardwareChanged, AppLifecycle Lifecycle)? ApplyHotkeyDocumentLocked(Action<LightingStateDocument> mutate)
    {
        if (_stopping) return null;
        var next = CloneDocumentLocked();
        mutate(next);
        NormalizeDocumentInPlace(next);
        next.Global.LastUsedPort = _document.Global.LastUsedPort;
        bool lifecycleChanged = next.Global.Lifecycle != _document.Global.Lifecycle;
        bool sourceChanged = false;
        foreach (var slot in _slots)
        {
            if (next.Devices.TryGetValue(slot.Key, out var state) && state != null && state.ControlSource != slot.State.ControlSource)
            {
                sourceChanged = true;
                break;
            }
        }
        bool enteringActive = _document.Global.Lifecycle != AppLifecycle.Active && next.Global.Lifecycle == AppLifecycle.Active;
        bool wasIdle = _slots.Any(s => s.IdleActive);
        bool inputDisabled = _document.Global.UseGlobalInput && !next.Global.UseGlobalInput;
        _document = next;
        _runModeSnapshot = next.Global.Lifecycle == AppLifecycle.Active;
        _useGlobalInputSnapshot = next.Global.UseGlobalInput;
        ResetAutoIdleLocked();
        RebindAndApplyEnginesLocked();
        if (inputDisabled)
            foreach (var s in _slots) s.Engine.ReleaseAll();
        foreach (var s in _slots) s.Engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
        BeginWakeFadeAfterStateApplyLocked(wasIdle, enteringActive);
        return (CloneDocumentLocked(), lifecycleChanged || sourceChanged, next.Global.Lifecycle);
    }

    private void FinishHotkeyChange((LightingStateDocument Changed, bool HardwareChanged, AppLifecycle Lifecycle) result, string dirtyReason)
    {
        if (result.HardwareChanged) ApplyHardwareModes();
        SyncNativeDevices();
        SyncSignalSources();
        RequestFrameNow();
        StateChanged?.Invoke(result.Changed);
        EnqueueStatePersist(result.Changed);
        StateDirty?.Invoke(dirtyReason);
    }

    /// <summary>单键循环亮度键（如 185）：每次按键跳到下一档，满档后回到 0。</summary>
    internal static bool IsBrightnessCycleKey(int code) => code == 185;

    internal static int NextCycleBrightnessPercent(int currentPercent, int stepPercent)
    {
        int current = Math.Clamp(currentPercent, 0, 100);
        int step = stepPercent is >= 1 and <= 100 ? stepPercent : HotkeyConfig.DefaultBrightnessStepPercent;
        if (current >= 100) return 0;
        return Math.Clamp(((current / step) + 1) * step, 0, 100);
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

    private static void NormalizeDocumentInPlace(LightingStateDocument doc)
    {
        LightingStateNormalizer.NormalizeGlobal(doc.Global ??= new GlobalLightingState());
        if (doc.Devices == null) doc.Devices = new Dictionary<string, DeviceLightingState>(StringComparer.Ordinal);
        foreach (var state in doc.Devices.Values)
            if (state != null) LightingStateNormalizer.NormalizeDevice(state);
    }

    private static GlobalLightingState CloneGlobal(GlobalLightingState g) => HotkeyConfigJson.CloneGlobal(g);

    private static DeviceLightingState CloneDevice(DeviceLightingState s) => HotkeyConfigJson.CloneDevice(s);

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
        IdleFadeSeconds = s.IdleFadeSeconds,
        WakeFadeSeconds = s.WakeFadeSeconds,
        IdleAction = s.IdleAction,
        IdleEcoMaxFps = s.IdleEcoMaxFps,
        IdleEcoBrightnessCap = s.IdleEcoBrightnessCap,
        IdleEcoSpeedScale = s.IdleEcoSpeedScale,
        DcPolicy = s.DcPolicy,
        DcMaxFps = s.DcMaxFps,
        DcBrightnessCap = s.DcBrightnessCap,
        DcSpeedScale = s.DcSpeedScale,
        OpenInAppWindow = s.OpenInAppWindow,
        PreferredPort = s.PreferredPort,
        LastUsedPort = s.LastUsedPort,
        KeyGroups = KeyGroupRules.Clone(s.KeyGroups),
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

    private static void NormalizeState(LightingState state)
    {
        state.Brightness = Math.Clamp(state.Brightness, 0, 1);
        state.TargetFps = Math.Clamp(state.TargetFps <= 0 ? 15 : state.TargetFps, 1, 60);
        state.GlobalSpeedScale = Math.Clamp(state.GlobalSpeedScale, 0.1, 2.0);
        state.IdleTimeoutSeconds = Math.Max(0, state.IdleTimeoutSeconds);
        state.IdleFadeSeconds = Math.Clamp(state.IdleFadeSeconds, 0, 60);
        state.WakeFadeSeconds = Math.Clamp(state.WakeFadeSeconds, 0, 60);
        state.IdleAction = LightingOptions.NormalizeIdleAction(state.IdleAction);
        state.IdleEcoMaxFps = Math.Clamp(state.IdleEcoMaxFps <= 0 ? 8 : state.IdleEcoMaxFps, 1, 30);
        state.IdleEcoBrightnessCap = double.IsFinite(state.IdleEcoBrightnessCap) ? Math.Clamp(state.IdleEcoBrightnessCap, 0.05, 1.0) : 0.30;
        state.IdleEcoSpeedScale = double.IsFinite(state.IdleEcoSpeedScale) ? Math.Clamp(state.IdleEcoSpeedScale, 0.2, 1.5) : 0.8;
        state.DcMaxFps = Math.Clamp(state.DcMaxFps <= 0 ? 8 : state.DcMaxFps, 1, 30);
        state.DcBrightnessCap = double.IsFinite(state.DcBrightnessCap) ? Math.Clamp(state.DcBrightnessCap, 0, 1) : 0.30;
        state.DcSpeedScale = double.IsFinite(state.DcSpeedScale) ? Math.Clamp(state.DcSpeedScale, 0.1, 2.0) : 0.8;
        state.PreferredPort = LightingStateNormalizer.IsValidPort(state.PreferredPort) ? state.PreferredPort : 0;
        state.LastUsedPort = LightingStateNormalizer.IsValidPort(state.LastUsedPort) ? state.LastUsedPort : 0;
        state.Layers ??= new List<LayerState>();
        state.Layers.RemoveAll(l => l == null);
    }
}
