using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Platform.Windows.LampArray;

/// <summary>标准 HID LampArray 设备：颜色写入走 LampMultiUpdate Feature 报告。</summary>
public sealed class HidLampArrayDevice : ILightingDevice
{
    public const string Id = "hid-lamparray";
    private const byte ChannelMax = 0xFF;

    private readonly IHidChannel _channel;
    private readonly LampArrayReportMap _map;
    private readonly int _lampCount;
    private readonly object _gate = new();
    private readonly byte[] _controlBuffer;
    private readonly byte[] _multiUpdateBuffer;
    private bool _streaming;
    private bool _faulted;
    private bool _disposed;

    internal HidLampArrayDevice(DeviceKey key, IHidChannel channel, LampArrayReportMap map, LampArrayAttributes attributes, string? deviceName = null)
    {
        Key = key;
        _channel = channel;
        _map = map;
        _lampCount = attributes.LampCount;
        _controlBuffer = new byte[map.ControlLength];
        _controlBuffer[0] = map.ControlId;
        _multiUpdateBuffer = new byte[map.MultiUpdateLength];
        Capabilities = new DeviceCapabilities(HwCapability.None, _lampCount, DeviceFormFactor.LampArray, SupportsLayers: true, SupportsMask: false,
            DefaultName: string.IsNullOrWhiteSpace(deviceName) ? $"LampArray ({_lampCount})" : deviceName.Trim());
    }

    public DeviceKey Key { get; }
    public string DriverId => Id;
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
            if (!SendControlLocked(autonomousMode: false))
            {
                _faulted = true;
                return false;
            }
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
            bool sent = SendControlLocked(autonomousMode: true);
            _streaming = false;
            if (!sent)
            {
                _faulted = true;
                return false;
            }
            return true;
        }
    }

    public bool HandBackBestEffort()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            return SendControlLocked(autonomousMode: true);
        }
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            int count = Math.Min(frame.Length, _lampCount);
            if (count <= 0) return true;
            int slots = _map.MultiUpdateSlots;
            var buffer = _multiUpdateBuffer;
            int colorBase = 3 + 2 * slots;
            for (int offset = 0; offset < count; offset += slots)
            {
                int chunk = Math.Min(slots, count - offset);
                Array.Clear(buffer, 0, buffer.Length);
                buffer[0] = _map.MultiUpdateId;
                buffer[1] = (byte)chunk;
                buffer[2] = (byte)(offset + chunk >= count ? LampArrayProtocol.UpdateCompleteFlag : 0);
                for (int j = 0; j < chunk; j++)
                {
                    int lamp = offset + j;
                    int idPos = 3 + 2 * j;
                    buffer[idPos] = (byte)(lamp & 0xFF);
                    buffer[idPos + 1] = (byte)(lamp >> 8);
                    RgbColor pwm = frame[lamp].ToPwm();
                    int colorPos = colorBase + 4 * j;
                    buffer[colorPos] = pwm.R;
                    buffer[colorPos + 1] = pwm.G;
                    buffer[colorPos + 2] = pwm.B;
                    buffer[colorPos + 3] = ChannelMax;
                }
                if (!_channel.SetFeature(buffer))
                {
                    _faulted = true;
                    return false;
                }
            }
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
            try { _channel.Dispose(); } catch { }
        }
    }

    private bool SendControlLocked(bool autonomousMode)
    {
        _controlBuffer[1] = (byte)(autonomousMode ? 1 : 0);
        return _channel.SetFeature(_controlBuffer);
    }

    public static bool TryOpen(HidDeviceDescriptor descriptor, out HidLampArrayDevice? device, out string detail)
    {
        device = null;
        detail = "";
        if (!LampArrayProtocol.Matches(descriptor))
        {
            detail = "非 HID LampArray 设备";
            return false;
        }
        if (!LampArrayDescriptorReader.TryRead(descriptor.Path, out byte[] rawDescriptor, out string readError))
        {
            detail = "LampArray 读取报告描述符失败：" + readError;
            return false;
        }
        if (!LampArrayProtocol.TryParseDescriptor(rawDescriptor, out LampArrayReportMap? map, out string parseError) || map == null)
        {
            detail = "LampArray 报告描述符无效：" + parseError;
            return false;
        }
        var channel = new HidChannel(descriptor);
        if (!channel.Open())
        {
            detail = $"LampArray 打开失败 Win32={channel.LastError}";
            channel.Dispose();
            return false;
        }
        var attributesReport = new byte[map.AttributesLength];
        attributesReport[0] = map.AttributesId;
        if (!channel.GetFeature(attributesReport)
            || !LampArrayProtocol.TryParseAttributes(attributesReport, out LampArrayAttributes? attributes)
            || attributes == null || attributes.LampCount <= 0)
        {
            detail = $"LampArray 读取属性失败 Win32={channel.LastError}";
            channel.Dispose();
            return false;
        }
        device = new HidLampArrayDevice(FormatKey(descriptor), channel, map, attributes, descriptor.DeviceName);
        detail = $"LampArray {attributes.LampCount} 灯 {descriptor}";
        return true;
    }

    public static DeviceKey FormatKey(HidDeviceDescriptor descriptor) =>
        new($"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}");
}
