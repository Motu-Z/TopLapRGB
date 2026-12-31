using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>ITE 7001/7000 共享通道：同一物理接口上的灯带与 Logo 串行写入，失败后下次使用时重建通道。</summary>
internal sealed class IteAuxChannel : IDisposable
{
    private readonly Func<IHidChannel> _factory;
    private readonly object _io = new();
    private IHidChannel? _hid;
    private int _refs = 1;
    private bool _disposed;

    public IteAuxChannel(Func<IHidChannel> factory) => _factory = factory;

    public void AddRef()
    {
        lock (_io)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(IteAuxChannel));
            _refs++;
        }
    }

    public bool EnsureOpen()
    {
        lock (_io)
        {
            if (_disposed) return false;
            if (_hid != null && _hid.IsOpen && _hid is not IHidChannelHealth { IsAbandoned: true }) return true;
            InvalidateLocked();
            IHidChannel next = _factory();
            if (!next.Open())
            {
                next.Dispose();
                return false;
            }
            _hid = next;
            return true;
        }
    }

    public bool Write(byte[] report)
    {
        lock (_io)
        {
            if (_disposed || _hid == null || !_hid.IsOpen) return false;
            if (!_hid.SetFeature(report)) { InvalidateLocked(); return false; }
            Thread.Sleep(IteAuxProtocol.ReportPacingMs);
            return true;
        }
    }

    public bool TryReadCapability(out byte value)
    {
        value = 0;
        lock (_io)
        {
            if (_disposed || _hid == null || !_hid.IsOpen) return false;
            if (!_hid.SetFeature(IteAuxProtocol.CapabilityReport()))
            {
                InvalidateLocked();
                return false;
            }
            Thread.Sleep(IteAuxProtocol.ReportPacingMs);
            var buffer = new byte[IteAuxProtocol.ReportSize];
            if (!_hid.GetFeature(buffer))
            {
                InvalidateLocked();
                return false;
            }
            value = buffer[2];
            return true;
        }
    }

    /// <summary>在通道锁内执行一组报文，避免共享同一物理接口的灯带 / Logo 报文交错。</summary>
    public bool RunExclusive(Func<bool> action)
    {
        lock (_io)
        {
            if (_disposed || _hid == null || !_hid.IsOpen) return false;
            return action();
        }
    }

    private void InvalidateLocked()
    {
        if (_hid == null) return;
        try { _hid.Dispose(); } catch { }
        _hid = null;
    }

    public void Dispose()
    {
        lock (_io)
        {
            if (_disposed || --_refs > 0) return;
            _disposed = true;
            InvalidateLocked();
        }
    }
}

/// <summary>同方 ITE USB 其他灯光（灯带 / Logo）原厂效果直控：不逐帧渲染，只在参数变化时写 Feature 报告（save=0）。</summary>
internal abstract class IteAuxDevice : ILightingDevice, INativeEffectDevice
{
    private readonly object _gate = new();
    private readonly IteAuxChannel _channel;
    private readonly bool _lettering;
    private readonly bool _wakeBeforeApply;
    private readonly Action<string>? _log;
    private readonly HashSet<string> _warnedEffects = new(StringComparer.Ordinal);
    private string? _lastLoggedEffect;
    private bool _streaming;
    private bool _faulted;
    private bool _disposed;

    protected IteAuxDevice(IteAuxChannel channel, DeviceKey key, string driverId, bool lettering, DeviceCapabilities capabilities, Action<string>? log = null, bool wakeBeforeApply = false)
    {
        _channel = channel;
        channel.AddRef();
        _lettering = lettering;
        _wakeBeforeApply = wakeBeforeApply;
        Key = key;
        DriverId = driverId;
        Capabilities = capabilities;
        _log = log;
    }

    internal abstract IteAuxKind Kind { get; }

    public DeviceKey Key { get; }
    public string DriverId { get; }
    public DeviceCapabilities Capabilities { get; }
    public IFirmwareController? Firmware => null;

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
            if (!_channel.EnsureOpen()) return false;
            _streaming = true;
            return true;
        }
    }

    public bool ReenterSoftwareStreaming() => BeginSoftwareStreaming();

    public void StopSoftwareStreaming()
    {
        lock (_gate) _streaming = false;
    }

    /// <summary>其他灯光设备走原厂效果，不参与逐帧提交。</summary>
    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame) => true;

    public bool ApplyNativeEffect(NativeEffectRequest request)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || !_streaming) return false;
            if (!request.Enabled || request.Brightness <= 0f)
            {
                if (!_channel.Write(IteAuxProtocol.BuildOff(Kind)))
                {
                    _faulted = true;
                    return false;
                }
                return true;
            }
            string effectId = string.IsNullOrWhiteSpace(request.Effect) ? "static" : request.Effect;
            bool resolvedOk = IteAuxProtocol.TryResolve(Kind, _lettering, effectId, out IteAuxEffect resolved);
            if (!resolvedOk && _warnedEffects.Add(effectId))
                _log?.Invoke($"ITE {Kind} 不支持原厂效果 \"{effectId}\"，回落为单色");
            if (resolvedOk && !string.Equals(_lastLoggedEffect, effectId, StringComparison.Ordinal))
            {
                _lastLoggedEffect = effectId;
                _log?.Invoke($"ITE {Kind} 原厂效果 {effectId} → code {resolved.Code}（lettering={_lettering}）");
            }
            List<byte[]> reports = IteAuxProtocol.BuildApply(Kind, _lettering, effectId, request.Color, request.Brightness, request.Speed);
            if (reports.Count == 0) return true;
            byte[] effectReport = reports[^1];
            bool ok = _channel.RunExclusive(() =>
            {
                if (_wakeBeforeApply && !WriteLocked(IteAuxProtocol.WakeReport())) return false;
                for (int i = 0; i < reports.Count; i++)
                {
                    if (!WriteLocked(reports[i])) return false;
                }
                if (effectReport[3] == 1)
                {
                    Thread.Sleep(100);
                    if (!WriteLocked(effectReport)) return false;
                }
                return true;
            });
            if (!ok)
            {
                _faulted = true;
                _log?.Invoke($"ITE {Kind} 原厂效果 {effectId} 写入失败");
                return false;
            }
            return true;
        }
    }

    private bool WriteLocked(byte[] report)
    {
        if (!_channel.Write(report)) return false;
        return true;
    }

    /// <summary>不可回读且写入使用 save=0：交还时不写回任何默认值，设备保持最后下发的原厂效果。</summary>
    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            _streaming = false;
            return true;
        }
    }

    public bool HandBackBestEffort() => HandBackToFirmware();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _streaming = false;
        }
        _channel.Dispose();
    }
}

internal sealed class IteLightbarDevice : IteAuxDevice
{
    public const string Id = "tongfang-ite-lightbar";
    public const string KeySuffix = "lightbar";

    public IteLightbarDevice(IteAuxChannel channel, DeviceKey key, string? deviceName = null, Action<string>? log = null)
        : base(channel, key, Id, lettering: false, LightbarCapabilities(deviceName), log)
    {
    }

    internal override IteAuxKind Kind => IteAuxKind.Lightbar;

    private static DeviceCapabilities LightbarCapabilities(string? deviceName) => new(
        HwCapability.None,
        1,
        DeviceFormFactor.LightBar,
        IsBuiltIn: true,
        SupportsLayers: true,
        SupportsMask: false,
        DefaultName: string.IsNullOrWhiteSpace(deviceName) ? "ITE Lightbar" : deviceName.Trim(),
        SupportedEffects: IteAuxProtocol.LightbarEffects,
        EffectParams: IteAuxProtocol.FullEffectParams(),
        BrightnessSteps: 4,
        NativeEffects: IteAuxProtocol.LightbarNativeEffectNames);
}

internal sealed class IteHingeDevice : IteAuxDevice
{
    public const string Id = "tongfang-ite-hinge";
    public const string KeySuffix = "hinge";

    public IteHingeDevice(IteAuxChannel channel, DeviceKey key, string? deviceName = null, Action<string>? log = null)
        : base(channel, key, Id, lettering: false, HingeCapabilities(deviceName), log, wakeBeforeApply: true)
    {
    }

    internal override IteAuxKind Kind => IteAuxKind.Hinge;

    private static DeviceCapabilities HingeCapabilities(string? deviceName) => new(
        HwCapability.None,
        1,
        DeviceFormFactor.LightBar,
        IsBuiltIn: true,
        SupportsLayers: true,
        SupportsMask: false,
        DefaultName: string.IsNullOrWhiteSpace(deviceName) ? "ITE Hinge Light" : deviceName.Trim(),
        SupportedEffects: IteAuxProtocol.HingeEffects,
        EffectParams: IteAuxProtocol.FullEffectParams(),
        BrightnessSteps: 4,
        NativeEffects: IteAuxProtocol.HingeNativeEffectNames);
}

internal sealed class IteUsbLogoDevice : IteAuxDevice
{
    public const string Id = "tongfang-ite-logo";
    public const string KeySuffix = "logo";

    public IteUsbLogoDevice(IteAuxChannel channel, DeviceKey key, bool lettering, string? deviceName = null, Action<string>? log = null, bool wakeBeforeApply = false)
        : base(channel, key, Id, lettering, LogoCapabilities(lettering, deviceName), log, wakeBeforeApply)
    {
    }

    internal override IteAuxKind Kind => IteAuxKind.Logo;

    private static DeviceCapabilities LogoCapabilities(bool lettering, string? deviceName)
    {
        string defaultName = string.IsNullOrWhiteSpace(deviceName) ? "ITE Logo" : deviceName.Trim();
        if (lettering)
        {
            return new DeviceCapabilities(
                HwCapability.None,
                1,
                DeviceFormFactor.Logo,
                IsBuiltIn: true,
                SupportsLayers: true,
                SupportsMask: false,
                DefaultName: defaultName,
                SupportedEffects: IteAuxProtocol.LetteringLogoEffects,
                EffectParams: IteAuxProtocol.FullEffectParams(),
                BrightnessSteps: 4,
                NativeEffects: IteAuxProtocol.LetteringNativeEffectNames);
        }
        return new DeviceCapabilities(
            HwCapability.None,
            1,
            DeviceFormFactor.Logo,
            IsBuiltIn: true,
            SupportsLayers: true,
            SupportsMask: false,
            DefaultName: defaultName,
            SupportedEffects: IteAuxProtocol.IconLogoEffects,
            EffectParams: IteAuxProtocol.IconEffectParams(),
            BrightnessSteps: 4,
            NativeEffects: new Dictionary<string, string> { ["static"] = "单色", ["breathing"] = "呼吸" });
    }
}
