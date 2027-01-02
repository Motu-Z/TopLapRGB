using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Aula;

/// <summary>
/// 外接 AULA WIN 60 SE（光子互联 PhotonLink）逐键灯光设备。
/// 打开时只回读设备信息/物理布局/原始灯效；进入软件推流后切换静态基础层并整组写入逐灯 RGB；
/// 交还固件时恢复握手记录的原始 GLOBAL 与 BASE_LAYER。任一写入失败即故障闭锁。
/// </summary>
public sealed class AulaLightingDevice : ILightingDevice
{
    public const string Id = "aula-win60se";
    private const int SingleLedChunkBytes = AulaProtocol.MaxSingleLedEntries * AulaProtocol.SingleLedEntrySize;
    private const int GlobalArgsSize = 6;
    private const int BaseLayerArgsSize = 5;

    private readonly AulaLink _link;
    private readonly AulaHandshake _handshake;
    private readonly Target[] _targets;
    private readonly object _gate = new();
    private bool _streaming;
    private bool _modeEntered;
    private bool _dirty;
    private bool _faulted;
    private bool _disposed;

    internal AulaLightingDevice(DeviceKey key, AulaLink link, KeyboardLayout layout, AulaHandshake handshake, string? deviceName = null)
    {
        Key = key;
        _link = link;
        _handshake = handshake;
        _targets = BuildTargets(layout, handshake);
        _faulted = _targets.Length == 0;
        Capabilities = new DeviceCapabilities(
            HwCapability.PerKey,
            0,
            DeviceFormFactor.Keyboard,
            IsBuiltIn: false,
            SupportsCalibration: false,
            SupportsFirmwareRead: false,
            SupportsFirmwarePersist: false,
            SupportsIdleControl: false,
            SupportsLayers: true,
            SupportsMask: true,
            DefaultName: string.IsNullOrWhiteSpace(deviceName) ? "AULA WIN 60 SE" : deviceName.Trim());
    }

    public DeviceKey Key { get; }
    public string DriverId => Id;
    public DeviceCapabilities Capabilities { get; }
    public IFirmwareController? Firmware => null;

    /// <summary>映射到设备物理 LED 的条目数（含一格多灯）；0 表示布局与设备矩阵不匹配。</summary>
    internal int MappedLedCount => _targets.Length;

    public bool SoftwareStreaming
    {
        get
        {
            lock (_gate) return _streaming;
        }
    }

    public bool Faulted
    {
        get
        {
            lock (_gate) return _faulted;
        }
    }

    public bool BeginSoftwareStreaming()
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!EnsureStreamModeLocked()) return false;
            _streaming = true;
            return true;
        }
    }

    public bool ReenterSoftwareStreaming() => BeginSoftwareStreaming();

    public void StopSoftwareStreaming()
    {
        lock (_gate) _streaming = false;
    }

    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            return RestoreOriginalLocked(faultOnFailure: true);
        }
    }

    public bool HandBackBestEffort()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            return RestoreOriginalLocked(faultOnFailure: false);
        }
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!_streaming || !_modeEntered) return false;
            Span<byte> chunk = stackalloc byte[SingleLedChunkBytes];
            int count = 0;
            int currentLed = -1;
            byte r = 0, g = 0, b = 0;
            for (int i = 0; i < _targets.Length; i++)
            {
                Target target = _targets[i];
                if (target.LedIndex != currentLed)
                {
                    currentLed = target.LedIndex;
                    if ((uint)currentLed < (uint)frame.Length)
                    {
                        RgbColor pwm = frame[currentLed].ToPwm();
                        byte rr = AulaProtocol.ApplyOutputGain(pwm.R);
                        byte gg = AulaProtocol.ApplyOutputGain(pwm.G);
                        byte bb = AulaProtocol.ApplyOutputGain(pwm.B);
                        if (rr == 0 && gg == 0 && bb == 0)
                        {
                            r = AulaProtocol.OffPwm;
                            g = AulaProtocol.OffPwm;
                            b = AulaProtocol.OffPwm;
                        }
                        else
                        {
                            r = rr;
                            g = gg;
                            b = bb;
                        }
                    }
                    else
                    {
                        r = AulaProtocol.OffPwm;
                        g = AulaProtocol.OffPwm;
                        b = AulaProtocol.OffPwm;
                    }
                }
                int offset = count * AulaProtocol.SingleLedEntrySize;
                chunk[offset] = target.Row;
                chunk[offset + 1] = target.Column;
                chunk[offset + 2] = target.Position;
                chunk[offset + 3] = r;
                chunk[offset + 4] = g;
                chunk[offset + 5] = b;
                count++;
                if (count == AulaProtocol.MaxSingleLedEntries)
                {
                    if (!SendSingleLedsLocked(chunk)) return false;
                    count = 0;
                }
            }
            if (count > 0 && !SendSingleLedsLocked(chunk[..(count * AulaProtocol.SingleLedEntrySize)])) return false;
            return true;
        }
    }

    public bool SaveStaticFrame(ReadOnlySpan<LinearRgba> frame, bool persist) => false;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _streaming = false;
            _link.Dispose();
        }
    }

    private static Target[] BuildTargets(KeyboardLayout layout, AulaHandshake handshake)
    {
        var targets = new List<Target>(layout.Leds.Length);
        for (int i = 0; i < layout.Leds.Length; i++)
        {
            if (!AulaKeyMap.TryGetCells(layout.Leds[i].Id, out var cells)) continue;
            foreach (var (row, column) in cells)
            {
                if (row < 0 || row >= handshake.Rows || column < 0 || column >= handshake.Columns) continue;
                byte mask = handshake.MaskAt(row, column);
                for (int bit = 0; bit < 8; bit++)
                {
                    byte position = (byte)(1 << bit);
                    if ((mask & position) != 0) targets.Add(new Target(i, (byte)row, (byte)column, position));
                }
            }
        }
        return targets.ToArray();
    }

    private bool EnsureStreamModeLocked()
    {
        if (_modeEntered) return true;
        _dirty = true;
        Span<byte> global = stackalloc byte[GlobalArgsSize];
        _handshake.Global.WriteArgs(global, powerSwitch1: true);
        if (!SendLocked(AulaProtocol.SubGlobal, global)) return false;
        Span<byte> baseLayer = stackalloc byte[BaseLayerArgsSize];
        new AulaBaseLayerState(1, AulaProtocol.StaticMode, 0, AulaProtocol.FullBrightness, 0).WriteArgs(baseLayer);
        if (!SendLocked(AulaProtocol.SubBaseLayer, baseLayer)) return false;
        if (!ClearAllLedsLocked()) return false;
        _modeEntered = true;
        return true;
    }

    private bool ClearAllLedsLocked() => WriteAllLedsLocked(AulaProtocol.OffPwm, raw: false);

    // 交还前用原始 (0,0,0) 清空逐键覆盖，让基础层固件灯效重新接管（不置故障，交由调用方处理）。
    private bool ClearCustomLedsLocked() => WriteAllLedsLocked(0, raw: true);

    private bool WriteAllLedsLocked(byte channelValue, bool raw)
    {
        Span<byte> chunk = stackalloc byte[SingleLedChunkBytes];
        int count = 0;
        for (int row = 0; row < _handshake.Rows; row++)
        {
            for (int column = 0; column < _handshake.Columns; column++)
            {
                byte mask = _handshake.MaskAt(row, column);
                for (int bit = 0; bit < 8; bit++)
                {
                    byte position = (byte)(1 << bit);
                    if ((mask & position) == 0) continue;
                    int offset = count * AulaProtocol.SingleLedEntrySize;
                    chunk[offset] = (byte)row;
                    chunk[offset + 1] = (byte)column;
                    chunk[offset + 2] = position;
                    chunk[offset + 3] = channelValue;
                    chunk[offset + 4] = channelValue;
                    chunk[offset + 5] = channelValue;
                    count++;
                    if (count == AulaProtocol.MaxSingleLedEntries)
                    {
                        if (!SendSingleLedsLocked(chunk, raw)) return false;
                        count = 0;
                    }
                }
            }
        }
        if (count > 0 && !SendSingleLedsLocked(chunk[..(count * AulaProtocol.SingleLedEntrySize)], raw)) return false;
        return true;
    }

    private bool RestoreOriginalLocked(bool faultOnFailure)
    {
        if (!_dirty)
        {
            _modeEntered = false;
            return true;
        }
        // 真机实测：仅写回 BASE_LAYER / GLOBAL 不会替换已写入的逐键画面，需先清空逐键覆盖。
        bool ok = ClearCustomLedsLocked();
        Span<byte> global = stackalloc byte[GlobalArgsSize];
        _handshake.Global.WriteOriginalArgs(global);
        ok = WriteRawLocked(AulaProtocol.SubGlobal, global) && ok;
        Span<byte> baseLayer = stackalloc byte[BaseLayerArgsSize];
        _handshake.BaseLayer.WriteArgs(baseLayer);
        ok = WriteRawLocked(AulaProtocol.SubBaseLayer, baseLayer) && ok;
        if (!ok)
        {
            if (faultOnFailure)
            {
                _faulted = true;
                _streaming = false;
            }
            return false;
        }
        _dirty = false;
        _modeEntered = false;
        return true;
    }

    private bool SendSingleLedsLocked(ReadOnlySpan<byte> entries, bool raw = false)
    {
        if (_disposed) return false;
        if (raw) return _link.Command(AulaProtocol.CmdLightControl, AulaProtocol.SubSingleLed, AulaProtocol.AreaMain, AulaProtocol.OpWrite, entries);
        return SendLocked(AulaProtocol.SubSingleLed, entries);
    }

    private bool SendLocked(byte sub, ReadOnlySpan<byte> args)
    {
        if (_disposed) return false;
        if (_link.Command(AulaProtocol.CmdLightControl, sub, AulaProtocol.AreaMain, AulaProtocol.OpWrite, args)) return true;
        _faulted = true;
        _streaming = false;
        return false;
    }

    private bool WriteRawLocked(byte sub, ReadOnlySpan<byte> args)
    {
        if (_disposed) return false;
        return _link.Command(AulaProtocol.CmdLightControl, sub, AulaProtocol.AreaMain, AulaProtocol.OpWrite, args);
    }

    private readonly record struct Target(int LedIndex, byte Row, byte Column, byte Position);
}
