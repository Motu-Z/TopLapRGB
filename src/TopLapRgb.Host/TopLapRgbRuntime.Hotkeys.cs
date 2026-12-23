using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbRuntime
{
    private void EnqueueStatePersist(LightingState state)
    {
        var channel = _statePersist;
        if (channel != null) channel.Writer.TryWrite(CloneState(state));
    }

    private async Task PersistStateLoopAsync(ChannelReader<LightingState> reader,
        Func<LightingState, CancellationToken, Task> persist, CancellationToken token)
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
        var normalized = (config ?? HotkeyConfig.CreateDefault()).Normalize();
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
            catch { }
        }
        _hotkeySubscriptions.Clear();
        var owned = _ownedKeySource;
        if (owned != null)
        {
            try { await owned.DisposeAsync().ConfigureAwait(false); }
            catch { }
            _ownedKeySource = null;
        }
        foreach (var subscription in _globalHotkeySubscriptions)
        {
            try { subscription.Dispose(); }
            catch { }
        }
        _globalHotkeySubscriptions.Clear();
        var ownedGlobal = _ownedGlobalHotkeySource;
        if (ownedGlobal != null)
        {
            try { await ownedGlobal.DisposeAsync().ConfigureAwait(false); }
            catch { }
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
        int currentPercent;
        int nextPercent;
        LightingState next;
        lock (_gate)
        {
            if (_stopping) return;
            currentPercent = (int)Math.Round(Math.Clamp(_state.Brightness, 0, 1) * 100);
            nextPercent = NextBrightnessPercent(currentPercent, action, config.BrightnessStepPercent);
            next = CloneState(_state);
            next.Brightness = nextPercent / 100.0;
        }
        CompleteAcpiHotkey(next, $"ACPI 热键 {code}：亮度 {currentPercent}% → {nextPercent}%");
    }

    private void HandleAcpiRestoreKey(int code, HotkeyAction action)
    {
        LightingState next;
        string message;
        lock (_gate)
        {
            if (_stopping) return;
            var candidate = CloneState(_state);
            var previous = candidate.RunMode;
            candidate.RunMode = RunMode.ActiveSoftware;
            if (action == HotkeyAction.RestoreAndNextEffect)
            {
                message = TryAdvanceVisibleEffect(candidate, out string from, out string to)
                    ? $"ACPI 热键 {code}：restoreAndNextEffect {previous}→{candidate.RunMode}，灯效 {from}→{to}"
                    : $"ACPI 热键 {code}：restoreAndNextEffect {previous}→{candidate.RunMode}，无可见图层跳过灯效切换";
            }
            else
            {
                message = $"ACPI 热键 {code}：restoreSoftware {previous}→{candidate.RunMode}";
            }
            next = candidate;
        }
        CompleteAcpiHotkey(next, message);
    }

    private void CompleteAcpiHotkey(LightingState next, string message)
    {
        ApplyState(next);
        List<string>? reports = null;
        bool startRecovery = false;
        bool immediateRecovery = false;
        lock (_hwGate)
        {
            if (_runModeSnapshot == RunMode.ActiveSoftware && _device != null
                && _device.SoftwareStreaming && !_hardwareSuspended && !_hardwareFaulted)
            {
                if (!_device.ReenterSoftwareStreaming())
                {
                    if (_device.Faulted) StopHardwareWithoutHandBackLocked();
                    else AddReport(ref reports, "ACPI 热键后重进软件流失败");
                }
                else
                {
                    InvalidateSubmittedFrameLocked();
                }
            }
            if (_recoveryNeeded)
            {
                _recoveryNeeded = false;
                startRecovery = true;
                immediateRecovery = _recoveryImmediate;
                _recoveryImmediate = false;
            }
        }
        RequestFrameNow();
        FlushReports(reports);
        if (startRecovery) StartRecovery(immediateRecovery);
        Report(message);
        StateDirty?.Invoke("hotkey");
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
        LightingState? next = null;
        string message;
        lock (_gate)
        {
            if (_stopping) return;
            var candidate = CloneState(_state);
            if (action == HotkeyAction.ToggleLighting)
            {
                var previous = candidate.RunMode;
                candidate.RunMode = previous == RunMode.ActiveSoftware ? RunMode.Idle : RunMode.ActiveSoftware;
                next = candidate;
                message = $"全局热键：灯效开关 {previous}→{candidate.RunMode}";
            }
            else if (action is HotkeyAction.RestoreSoftware or HotkeyAction.RestoreAndNextEffect)
            {
                var previous = candidate.RunMode;
                candidate.RunMode = RunMode.ActiveSoftware;
                if (action == HotkeyAction.RestoreAndNextEffect)
                {
                    message = TryAdvanceVisibleEffect(candidate, out string from, out string to)
                        ? $"全局热键：restoreAndNextEffect {previous}→{candidate.RunMode}，灯效 {from}→{to}"
                        : $"全局热键：restoreAndNextEffect {previous}→{candidate.RunMode}，无可见图层跳过灯效切换";
                }
                else
                {
                    message = $"全局热键：restoreSoftware {previous}→{candidate.RunMode}";
                }
                next = candidate;
            }
            else if (TryAdvanceVisibleEffect(candidate, out string from, out string to))
            {
                next = candidate;
                message = $"全局热键：切换灯效 {from}→{to}";
            }
            else
            {
                message = "全局热键：切换灯效跳过（无可见图层）";
            }
        }
        if (next == null)
        {
            Report(message);
            return;
        }
        ApplyState(next);
        RequestFrameNow();
        Report(message);
        StateDirty?.Invoke("hotkey");
    }

    /// <summary>切换主可见图层到目录下一个灯效：循环、未知 id 回退首项、无可见图层返回 false。</summary>
    private bool TryAdvanceVisibleEffect(LightingState state, out string from, out string to)
    {
        var layer = state.Layers.Find(l => l.Visible);
        if (layer == null)
        {
            from = to = "";
            return false;
        }
        from = layer.Effect;
        layer.Effect = NextEffectId(from);
        to = layer.Effect;
        return true;
    }

    private string NextEffectId(string currentEffect)
    {
        var effects = Effects;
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

}
