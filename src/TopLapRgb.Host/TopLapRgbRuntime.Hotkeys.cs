using System.Threading.Channels;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    private void EnqueueStatePersist(LightingStateDocument state)
    {
        var channel = _statePersist;
        if (channel != null) channel.Writer.TryWrite(state);
    }

    private async Task PersistStateLoopAsync(ChannelReader<LightingStateDocument> reader,
        Func<LightingStateDocument, CancellationToken, Task> persist, CancellationToken token)
    {
        try
        {
            while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                if (!reader.TryRead(out var state)) continue;
                while (reader.TryRead(out var newer)) state = newer;
                try
                {
                    await persist(state, token).ConfigureAwait(false);
                    Report(LogSeverity.Debug, "状态已落盘");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Report("状态落盘失败：" + ex.GetType().Name + " " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Report("状态落盘任务异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private async Task DrainStatePersistAsync()
    {
        var task = _statePersistTask;
        if (task == null) return;
        _statePersist!.Writer.TryComplete();
        try
        {
            await task.WaitAsync(TimeSpan.FromMilliseconds(StatePersistShutdownTimeoutMs)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _persistCts?.Cancel();
            Report("状态落盘关闭超时，已取消等待");
            return;
        }
        catch (Exception ex)
        {
            Report("状态落盘任务异常：" + ex.GetType().Name + " " + ex.Message);
        }
        if (task.IsCompleted) _persistCts?.Dispose();
    }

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
        (LightingStateDocument Changed, bool ModeChanged, RunMode Mode)? result = null;
        lock (_gate)
        {
            if (_stopping) return;
            currentPercent = Math.Clamp(_document.Global.MasterBrightness, 0, 100);
            nextPercent = NextBrightnessPercent(currentPercent, action, config.BrightnessStepPercent);
            result = ApplyHotkeyDocumentLocked(doc => doc.Global.MasterBrightness = nextPercent);
        }
        if (result == null) return;
        FinishHotkeyChange(result.Value, "hotkey");
        CompleteAcpiHotkey($"ACPI 热键 {code}：亮度 {currentPercent}% → {nextPercent}%");
    }

    private void HandleAcpiRestoreKey(int code, HotkeyAction action)
    {
        string message = "";
        (LightingStateDocument Changed, bool ModeChanged, RunMode Mode)? result = null;
        lock (_gate)
        {
            if (_stopping) return;
            var previous = _document.Global.RunMode;
            string from = "";
            string to = "";
            result = ApplyHotkeyDocumentLocked(doc =>
            {
                doc.Global.RunMode = RunMode.ActiveSoftware;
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
                    ? $"ACPI 热键 {code}：restoreAndNextEffect {previous}→ActiveSoftware，灯效 {from}→{to}"
                    : $"ACPI 热键 {code}：restoreAndNextEffect {previous}→ActiveSoftware，无可见图层跳过灯效切换";
            }
            else
            {
                message = $"ACPI 热键 {code}：restoreSoftware {previous}→ActiveSoftware";
            }
        }
        if (result == null)
        {
            Report(message);
            return;
        }
        FinishHotkeyChange(result.Value, "hotkey");
        CompleteAcpiHotkey(message);
    }

    private void CompleteAcpiHotkey(string message)
    {
        List<string>? reports = null;
        List<(DeviceSlot Slot, bool Immediate)> recoveries = new();
        foreach (var slot in SnapshotSlots())
        {
            lock (slot.HwGate)
            {
                if (_hardwareOutputEnabled && slot.Device != null && slot.Device.SoftwareStreaming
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
        (LightingStateDocument Changed, bool ModeChanged, RunMode Mode)? result = null;
        lock (_gate)
        {
            if (_stopping) return;
            var previousMode = _document.Global.RunMode;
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
                var target = previousMode == RunMode.ActiveSoftware ? RunMode.Idle : RunMode.ActiveSoftware;
                result = ApplyHotkeyDocumentLocked(doc => doc.Global.RunMode = target);
                message = $"全局热键：灯效开关 {previousMode}→{target}";
            }
            else
            {
                string from = "", to = "";
                result = ApplyHotkeyDocumentLocked(doc =>
                {
                    doc.Global.RunMode = RunMode.ActiveSoftware;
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
                        ? $"全局热键：restoreAndNextEffect {previousMode}→ActiveSoftware，灯效 {from}→{to}"
                        : $"全局热键：restoreAndNextEffect {previousMode}→ActiveSoftware，无可见图层跳过灯效切换";
                }
                else
                {
                    message = $"全局热键：restoreSoftware {previousMode}→ActiveSoftware";
                }
            }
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

    private (LightingStateDocument Changed, bool ModeChanged, RunMode Mode)? ApplyHotkeyDocumentLocked(Action<LightingStateDocument> mutate)
    {
        if (_stopping) return null;
        var next = CloneDocumentLocked();
        mutate(next);
        NormalizeDocumentInPlace(next);
        next.Global.LastUsedPort = _document.Global.LastUsedPort;
        bool modeChanged = next.Global.RunMode != _document.Global.RunMode;
        bool enteringSoftware = _document.Global.RunMode != RunMode.ActiveSoftware && next.Global.RunMode == RunMode.ActiveSoftware;
        bool wasIdle = _idleActive;
        bool inputDisabled = _document.Global.UseGlobalInput && !next.Global.UseGlobalInput;
        _document = next;
        _runModeSnapshot = next.Global.RunMode == RunMode.ActiveSoftware;
        _hardwareOutputEnabled = HardwareOutputEnabled(next.Global.RunMode, next.Global.IdleBehavior);
        _useGlobalInputSnapshot = next.Global.UseGlobalInput;
        _idleActive = false;
        _idleSettled = false;
        RebindAndApplyEnginesLocked();
        if (inputDisabled)
            foreach (var s in _slots) s.Engine.ReleaseAll();
        foreach (var s in _slots) s.Engine.NotifyUserActivity(_clock.Elapsed.TotalSeconds);
        BeginWakeFadeAfterStateApplyLocked(wasIdle, enteringSoftware);
        return (CloneDocumentLocked(), modeChanged, next.Global.RunMode);
    }

    private void FinishHotkeyChange((LightingStateDocument Changed, bool ModeChanged, RunMode Mode) result, string dirtyReason)
    {
        if (result.ModeChanged) ApplyHardwareMode(result.Mode);
        SyncNativeDevices();
        SyncSignalSources();
        RequestFrameNow();
        StateChanged?.Invoke(result.Changed);
        EnqueueStatePersist(result.Changed);
        StateDirty?.Invoke(dirtyReason);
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
        NormalizeGlobal(doc.Global ??= new GlobalLightingState());
        if (doc.Devices == null) doc.Devices = new Dictionary<string, DeviceLightingState>(StringComparer.Ordinal);
        foreach (var state in doc.Devices.Values)
            if (state != null) NormalizeDevice(state);
    }

    private static GlobalLightingState CloneGlobal(GlobalLightingState g) => HotkeyConfigJson.CloneGlobal(g);

    private static DeviceLightingState CloneDevice(DeviceLightingState s) => HotkeyConfigJson.CloneDevice(s);

    private static LightingState CloneState(LightingState s) => new()
    {
        HwCap = s.HwCap,
        RunMode = s.RunMode,
        IdleBehavior = s.IdleBehavior,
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
        state.IdleBehavior = state.IdleBehavior is IdleBehavior.Blackout or IdleBehavior.HandBack ? state.IdleBehavior : IdleBehavior.Blackout;
        state.Brightness = Math.Clamp(state.Brightness, 0, 1);
        state.TargetFps = Math.Clamp(state.TargetFps <= 0 ? 15 : state.TargetFps, 1, 60);
        state.GlobalSpeedScale = Math.Clamp(state.GlobalSpeedScale, 0.1, 2.0);
        state.IdleTimeoutSeconds = Math.Max(0, state.IdleTimeoutSeconds);
        state.IdleFadeSeconds = Math.Clamp(state.IdleFadeSeconds, 0, 60);
        state.WakeFadeSeconds = Math.Clamp(state.WakeFadeSeconds, 0, 60);
        state.IdleAction = LightingOptions.NormalizeIdleAction(state.IdleAction);
        state.IdleEcoMaxFps = Math.Clamp(state.IdleEcoMaxFps <= 0 ? 12 : state.IdleEcoMaxFps, 1, 30);
        state.IdleEcoBrightnessCap = Math.Clamp(state.IdleEcoBrightnessCap, 0.05, 1.0);
        state.IdleEcoSpeedScale = Math.Clamp(state.IdleEcoSpeedScale, 0.2, 1.5);
        state.DcMaxFps = Math.Clamp(state.DcMaxFps <= 0 ? 12 : state.DcMaxFps, 1, 30);
        state.DcBrightnessCap = Math.Clamp(state.DcBrightnessCap, 0, 1);
        state.DcSpeedScale = Math.Clamp(state.DcSpeedScale, 0.1, 2.0);
        state.PreferredPort = IsValidPort(state.PreferredPort) ? state.PreferredPort : 0;
        state.LastUsedPort = IsValidPort(state.LastUsedPort) ? state.LastUsedPort : 0;
        state.Layers ??= new List<LayerState>();
        state.Layers.RemoveAll(l => l == null);
    }
}
