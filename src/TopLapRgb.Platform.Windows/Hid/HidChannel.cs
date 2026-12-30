using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TopLapRgb.Platform.Windows.Hid;

public sealed record HidDeviceDescriptor(
    ushort VendorId,
    ushort ProductId,
    ushort UsagePage,
    ushort Usage,
    int InterfaceNumber,
    ushort OutputReportLength,
    ushort FeatureReportLength,
    string Path,
    ushort VersionNumber = 0,
    string? DeviceName = null)
{
    public override string ToString() =>
        $"VID={VendorId:X4} PID={ProductId:X4} page=0x{UsagePage:X4} usage=0x{Usage:X4} iface={InterfaceNumber} out={OutputReportLength} feature={FeatureReportLength}";
}

/// <summary>通道健康状态：IsAbandoned 为永久墓碑，之后不得复用，只能销毁重建。</summary>
public interface IHidChannelHealth
{
    bool IsAbandoned { get; }
}

public interface IHidChannel : IDisposable
{
    HidDeviceDescriptor Descriptor { get; }
    bool IsOpen { get; }
    int LastError { get; }
    bool Open();
    bool SetFeature(byte[] report);
    bool GetFeature(byte[] report);
    bool Write(byte[] report);
    bool Read(byte[] report);
}

public sealed class HidChannel : IHidChannel, IHidChannelHealth
{
    internal const uint GenericRead = 0x80000000;
    internal const uint GenericWrite = 0x40000000;
    internal const uint FileShareReadWrite = 3;
    internal const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const int ErrorIoPending = 997;
    private const int ErrorIoIncomplete = 996;
    private const int ErrorNotFound = 1168;
    private const int ErrorTimeout = 1460;
    private const uint WaitObject0 = 0;
    private const uint IoctlHidSetFeature = 0x000B0191;
    private const uint IoctlHidGetFeature = 0x000B0192;
    private const int IoTimeoutMs = 150;
    private const int CancelDrainSliceMs = 25;
    private const int CancelDrainSlices = 10;

    private readonly object _io = new();
    private readonly IHidNative _native;
    private SafeFileHandle? _handle;
    private bool _abandoned;
    private IntPtr _outBuffer;
    private int _outBufferCapacity;
    private IntPtr _inBuffer;
    private int _inBufferCapacity;
    private IntPtr _featInBuffer;
    private int _featInBufferCapacity;
    private IntPtr _featOutBuffer;
    private int _featOutBufferCapacity;
    private IntPtr _evt;
    private IntPtr _ov;
    private byte[]? _zeroBuffer;

    public HidChannel(HidDeviceDescriptor descriptor) : this(descriptor, NativeHid.Instance) { }

    internal HidChannel(HidDeviceDescriptor descriptor, IHidNative native)
    {
        Descriptor = descriptor;
        _native = native;
    }

    internal HidChannel(HidDeviceDescriptor descriptor, IHidNative native, SafeFileHandle handle)
    {
        Descriptor = descriptor;
        _native = native;
        _handle = handle;
    }

    public HidDeviceDescriptor Descriptor { get; }
    public bool IsOpen => _handle is { IsInvalid: false };
    public int LastError { get; private set; }

    /// <summary>IRP 未回收后通道永久失效，不可复用；只能销毁重建。</summary>
    public bool IsAbandoned
    {
        get
        {
            lock (_io) return _abandoned;
        }
    }

    public bool Open()
    {
        lock (_io)
        {
            if (_abandoned) return false;
            LastError = 0;
            _handle?.Dispose();
            _handle = OpenHandle(GenericRead | GenericWrite);
            if (_handle.IsInvalid)
            {
                _handle.Dispose();
                _handle = OpenHandle(GenericWrite);
            }
            if (_handle.IsInvalid)
            {
                LastError = Marshal.GetLastWin32Error();
                _handle.Dispose();
                _handle = null;
                return false;
            }
            return true;
        }
    }

    private SafeFileHandle OpenHandle(uint access) =>
        Native.CreateFileW(Descriptor.Path, access, FileShareReadWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);

    public bool SetFeature(byte[] report) => FeatureIo(IoctlHidSetFeature, report, null);

    public bool GetFeature(byte[] report) => FeatureIo(IoctlHidGetFeature, null, report);

    public bool Write(byte[] report)
    {
        lock (_io)
        {
            var handle = _handle;
            if (handle == null || _abandoned) return false;
            int length = report.Length;
            if (!EnsureBuffer(ref _outBuffer, ref _outBufferCapacity, length) || !EnsureEventAndOverlapped())
            {
                LastError = _native.GetLastWin32Error();
                return false;
            }
            IntPtr buffer = _outBuffer;
            IntPtr evt = _evt;
            IntPtr ov = _ov;
            IoResult outcome = IoResult.Unreclaimed;
            try
            {
                _native.CopyToBuffer(report, buffer, length);
                _native.ResetEvent(evt);
                _native.ResetOverlapped(ov);
                _native.SetOverlappedEvent(ov, evt);
                bool ok = _native.WriteFile(handle, buffer, (uint)length, out uint written, ov);
                if (!ok)
                {
                    int err = _native.GetLastWin32Error();
                    if (err != ErrorIoPending)
                    {
                        LastError = err;
                        outcome = IoResult.CompletedFailed;
                        return false;
                    }
                    outcome = WaitForCompletion(handle, evt, ov, out written);
                    if (outcome != IoResult.CompletedOk) return false;
                }
                else if (!_native.GetOverlappedResult(handle, ov, out written, false))
                {
                    LastError = _native.GetLastWin32Error();
                    outcome = IoResult.CompletedFailed;
                    return false;
                }
                else
                {
                    outcome = IoResult.CompletedOk;
                }
                if (written != length)
                {
                    LastError = 0;
                    outcome = IoResult.CompletedFailed;
                    return false;
                }
                outcome = IoResult.CompletedOk;
                return true;
            }
            finally
            {
                // 只有确认 IRP 已终结才保留复用；放弃时故意泄漏并清空字段，避免内核继续引用。
                if (outcome == IoResult.Unreclaimed) AbandonReusedLocked();
            }
        }
    }

    public bool Read(byte[] report)
    {
        lock (_io)
        {
            var handle = _handle;
            if (handle == null || _abandoned) return false;
            int length = report.Length;
            if (!EnsureBuffer(ref _inBuffer, ref _inBufferCapacity, length) || !EnsureEventAndOverlapped())
            {
                LastError = _native.GetLastWin32Error();
                return false;
            }
            IntPtr buffer = _inBuffer;
            IntPtr evt = _evt;
            IntPtr ov = _ov;
            IoResult outcome = IoResult.Unreclaimed;
            try
            {
                _native.ResetEvent(evt);
                _native.ResetOverlapped(ov);
                _native.SetOverlappedEvent(ov, evt);
                bool ok = _native.ReadFile(handle, buffer, (uint)length, out uint read, ov);
                if (!ok)
                {
                    int err = _native.GetLastWin32Error();
                    if (err != ErrorIoPending)
                    {
                        LastError = err;
                        outcome = IoResult.CompletedFailed;
                        return false;
                    }
                    outcome = WaitForCompletion(handle, evt, ov, out read);
                    if (outcome != IoResult.CompletedOk) return false;
                }
                else if (!_native.GetOverlappedResult(handle, ov, out read, false))
                {
                    LastError = _native.GetLastWin32Error();
                    outcome = IoResult.CompletedFailed;
                    return false;
                }
                else
                {
                    outcome = IoResult.CompletedOk;
                }
                if (read != length)
                {
                    LastError = 0;
                    outcome = IoResult.CompletedFailed;
                    return false;
                }
                _native.CopyFromBuffer(buffer, report, (int)read);
                outcome = IoResult.CompletedOk;
                return true;
            }
            finally
            {
                if (outcome == IoResult.Unreclaimed) AbandonReusedLocked();
            }
        }
    }

    private bool FeatureIo(uint code, byte[]? input, byte[]? output)
    {
        lock (_io)
        {
            var handle = _handle;
            if (handle == null || _abandoned) return false;
            int inLength = input?.Length ?? 0;
            int outLength = output?.Length ?? 0;
            if ((inLength > 0 && !EnsureBuffer(ref _featInBuffer, ref _featInBufferCapacity, inLength))
                || (outLength > 0 && !EnsureBuffer(ref _featOutBuffer, ref _featOutBufferCapacity, outLength))
                || !EnsureEventAndOverlapped())
            {
                LastError = _native.GetLastWin32Error();
                return false;
            }
            IntPtr inBuffer = inLength > 0 ? _featInBuffer : IntPtr.Zero;
            IntPtr outBuffer = outLength > 0 ? _featOutBuffer : IntPtr.Zero;
            IntPtr evt = _evt;
            IntPtr ov = _ov;
            IoResult outcome = IoResult.Unreclaimed;
            try
            {
                if (inBuffer != IntPtr.Zero) _native.CopyToBuffer(input!, inBuffer, inLength);
                // 部分 HID 驱动不回写 report ID 首字节，payload 从偏移 1 起，先清零避免残留。
                if (outBuffer != IntPtr.Zero)
                {
                    if (_zeroBuffer == null || _zeroBuffer.Length < outLength) _zeroBuffer = new byte[outLength];
                    // GET_FEATURE 走 METHOD_OUT_DIRECT，需由输出缓冲首字节携带 Report ID（多集合设备如 RK R98 必须），其余字节清零。
                    _zeroBuffer[0] = output![0];
                    _native.CopyToBuffer(_zeroBuffer, outBuffer, outLength);
                }
                _native.ResetEvent(evt);
                _native.ResetOverlapped(ov);
                _native.SetOverlappedEvent(ov, evt);
                bool ok = _native.DeviceIoControl(handle, code, inBuffer, (uint)inLength, outBuffer, (uint)outLength, out uint returned, ov);
                if (!ok)
                {
                    int err = _native.GetLastWin32Error();
                    if (err != ErrorIoPending)
                    {
                        LastError = err;
                        outcome = IoResult.CompletedFailed;
                        return false;
                    }
                    outcome = WaitForCompletion(handle, evt, ov, out returned);
                    if (outcome != IoResult.CompletedOk) return false;
                }
                else if (!_native.GetOverlappedResult(handle, ov, out returned, false))
                {
                    LastError = _native.GetLastWin32Error();
                    outcome = IoResult.CompletedFailed;
                    return false;
                }
                else
                {
                    outcome = IoResult.CompletedOk;
                }
                if (output != null)
                {
                    // 部分 HID 驱动只回报 payload 长度且不回写 report ID，不能要求 returned 等于请求长度。
                    if (returned == 0 || returned > (uint)outLength)
                    {
                        LastError = returned == 0 ? ErrorIoIncomplete : _native.GetLastWin32Error();
                        outcome = IoResult.CompletedFailed;
                        return false;
                    }
                    _native.CopyFromBuffer(outBuffer, output, outLength);
                }
                outcome = IoResult.CompletedOk;
                return true;
            }
            finally
            {
                if (outcome == IoResult.Unreclaimed) AbandonReusedLocked();
            }
        }
    }

    private bool EnsureBuffer(ref IntPtr buffer, ref int capacity, int size)
    {
        if (size <= 0) return true;
        if (buffer != IntPtr.Zero && capacity >= size) return true;
        IntPtr next = _native.AllocBuffer(size);
        if (next == IntPtr.Zero) return false;
        if (buffer != IntPtr.Zero) _native.FreeBuffer(buffer);
        buffer = next;
        capacity = size;
        return true;
    }

    private bool EnsureEventAndOverlapped()
    {
        if (_evt == IntPtr.Zero) _evt = _native.CreateEvent();
        if (_evt == IntPtr.Zero) return false;
        if (_ov == IntPtr.Zero) _ov = _native.AllocOverlapped();
        return _ov != IntPtr.Zero;
    }

    private void AbandonReusedLocked()
    {
        _abandoned = true;
        _outBuffer = IntPtr.Zero;
        _outBufferCapacity = 0;
        _inBuffer = IntPtr.Zero;
        _inBufferCapacity = 0;
        _featInBuffer = IntPtr.Zero;
        _featInBufferCapacity = 0;
        _featOutBuffer = IntPtr.Zero;
        _featOutBufferCapacity = 0;
        _evt = IntPtr.Zero;
        _ov = IntPtr.Zero;
    }

    private enum IoResult { CompletedOk, CompletedFailed, Unreclaimed }

    private IoResult WaitForCompletion(SafeFileHandle handle, IntPtr evt, IntPtr ov, out uint transferred)
    {
        transferred = 0;
        if (_native.WaitForSingleObject(evt, IoTimeoutMs) == WaitObject0)
        {
            if (_native.GetOverlappedResult(handle, ov, out transferred, false)) return IoResult.CompletedOk;
            int err = _native.GetLastWin32Error();
            if (err is ErrorIoIncomplete or ErrorIoPending) return DrainAfterCancel(handle, evt, ov, out transferred);
            LastError = err;
            return IoResult.CompletedFailed;
        }
        LastError = ErrorTimeout;
        return DrainAfterCancel(handle, evt, ov, out transferred);
    }

    private IoResult DrainAfterCancel(SafeFileHandle handle, IntPtr evt, IntPtr ov, out uint transferred)
    {
        // 取消是否成功都不影响结论：必须有界等到 IRP 终结才能释放资源。
        transferred = 0;
        int cancelError = _native.CancelIoEx(handle, ov) ? 0 : _native.GetLastWin32Error();
        for (int i = 0; i < CancelDrainSlices; i++)
        {
            if (_native.WaitForSingleObject(evt, CancelDrainSliceMs) != WaitObject0) continue;
            if (_native.GetOverlappedResult(handle, ov, out transferred, false)) return IoResult.CompletedOk;
            int err = _native.GetLastWin32Error();
            if (err is ErrorIoIncomplete or ErrorIoPending) continue;
            return IoResult.CompletedFailed;
        }
        LastError = cancelError != 0 ? cancelError : ErrorTimeout;
        return IoResult.Unreclaimed;
    }

    public void Dispose()
    {
        lock (_io)
        {
            if (!_abandoned) ReleaseReusedLocked();
            _handle?.Dispose();
            _handle = null;
        }
    }

    private void ReleaseReusedLocked()
    {
        if (_outBuffer != IntPtr.Zero)
        {
            _native.FreeBuffer(_outBuffer);
            _outBuffer = IntPtr.Zero;
            _outBufferCapacity = 0;
        }
        if (_inBuffer != IntPtr.Zero)
        {
            _native.FreeBuffer(_inBuffer);
            _inBuffer = IntPtr.Zero;
            _inBufferCapacity = 0;
        }
        if (_featInBuffer != IntPtr.Zero)
        {
            _native.FreeBuffer(_featInBuffer);
            _featInBuffer = IntPtr.Zero;
            _featInBufferCapacity = 0;
        }
        if (_featOutBuffer != IntPtr.Zero)
        {
            _native.FreeBuffer(_featOutBuffer);
            _featOutBuffer = IntPtr.Zero;
            _featOutBufferCapacity = 0;
        }
        if (_evt != IntPtr.Zero)
        {
            _native.CloseHandle(_evt);
            _evt = IntPtr.Zero;
        }
        if (_ov != IntPtr.Zero)
        {
            _native.FreeOverlapped(_ov);
            _ov = IntPtr.Zero;
        }
    }
}

internal interface IHidNative
{
    IntPtr CreateEvent();
    void ResetEvent(IntPtr handle);
    bool CloseHandle(IntPtr handle);
    uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);
    bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped, out uint transferred, bool wait);
    bool WriteFile(SafeFileHandle file, IntPtr buffer, uint bytesToWrite, out uint written, IntPtr overlapped);
    bool ReadFile(SafeFileHandle file, IntPtr buffer, uint bytesToRead, out uint read, IntPtr overlapped);
    bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr inBuffer, uint inSize, IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped);
    IntPtr AllocBuffer(int size);
    void FreeBuffer(IntPtr buffer);
    IntPtr AllocOverlapped();
    void FreeOverlapped(IntPtr overlapped);
    void ResetOverlapped(IntPtr overlapped);
    void SetOverlappedEvent(IntPtr overlapped, IntPtr evt);
    void CopyToBuffer(byte[] source, IntPtr dest, int length);
    void CopyFromBuffer(IntPtr source, byte[] dest, int length);
    int GetLastWin32Error();
}

internal sealed class NativeHid : IHidNative
{
    internal static readonly NativeHid Instance = new();

    public IntPtr CreateEvent() => Native.CreateEventW(IntPtr.Zero, false, false, null);
    public void ResetEvent(IntPtr handle) => Native.ResetEvent(handle);
    public bool CloseHandle(IntPtr handle) => Native.CloseHandle(handle);
    public uint WaitForSingleObject(IntPtr handle, uint milliseconds) => Native.WaitForSingleObject(handle, milliseconds);
    public bool CancelIoEx(SafeFileHandle file, IntPtr overlapped) => Native.CancelIoEx(file, overlapped);
    public bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped, out uint transferred, bool wait) => Native.GetOverlappedResult(file, overlapped, out transferred, wait);
    public bool WriteFile(SafeFileHandle file, IntPtr buffer, uint bytesToWrite, out uint written, IntPtr overlapped) => Native.WriteFile(file, buffer, bytesToWrite, out written, overlapped);
    public bool ReadFile(SafeFileHandle file, IntPtr buffer, uint bytesToRead, out uint read, IntPtr overlapped) => Native.ReadFile(file, buffer, bytesToRead, out read, overlapped);
    public bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr inBuffer, uint inSize, IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped) => Native.DeviceIoControl(file, code, inBuffer, inSize, outBuffer, outSize, out returned, overlapped);
    public IntPtr AllocBuffer(int size) => Marshal.AllocHGlobal(size);
    public void FreeBuffer(IntPtr buffer) => Marshal.FreeHGlobal(buffer);
    public IntPtr AllocOverlapped()
    {
        IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<Native.NativeOverlapped>());
        Marshal.StructureToPtr(default(Native.NativeOverlapped), pointer, false);
        return pointer;
    }
    public void FreeOverlapped(IntPtr overlapped) => Marshal.FreeHGlobal(overlapped);
    public void ResetOverlapped(IntPtr overlapped) => Marshal.StructureToPtr(default(Native.NativeOverlapped), overlapped, false);
    public void SetOverlappedEvent(IntPtr overlapped, IntPtr evt)
    {
        var native = default(Native.NativeOverlapped);
        native.EventHandle = evt;
        Marshal.StructureToPtr(native, overlapped, false);
    }
    public void CopyToBuffer(byte[] source, IntPtr dest, int length) => Marshal.Copy(source, 0, dest, length);
    public void CopyFromBuffer(IntPtr source, byte[] dest, int length) => Marshal.Copy(source, dest, 0, length);
    public int GetLastWin32Error() => Marshal.GetLastWin32Error();
}

internal interface IHidInspectNative
{
    SafeFileHandle Open(string path, uint access);
    bool TryGetIdentity(SafeFileHandle handle, out ushort vendorId, out ushort productId, out ushort versionNumber);
    bool TryGetCaps(SafeFileHandle handle, out Native.HidpCaps caps);
    string? TryGetProductString(SafeFileHandle handle);
    string? TryGetRegistryProperty(IntPtr deviceInfoSet, ref Native.SpDeviceInfoData deviceInfo, uint property);
}

internal sealed class NativeHidInspect : IHidInspectNative
{
    internal static readonly NativeHidInspect Instance = new();

    public SafeFileHandle Open(string path, uint access) =>
        Native.CreateFileW(path, access, HidChannel.FileShareReadWrite, IntPtr.Zero, HidChannel.OpenExisting, 0, IntPtr.Zero);

    public bool TryGetIdentity(SafeFileHandle handle, out ushort vendorId, out ushort productId, out ushort versionNumber)
    {
        var attributes = new Native.HidAttributes { Size = (uint)Marshal.SizeOf<Native.HidAttributes>() };
        if (!Native.HidD_GetAttributes(handle, ref attributes))
        {
            vendorId = 0;
            productId = 0;
            versionNumber = 0;
            return false;
        }
        vendorId = attributes.VendorId;
        productId = attributes.ProductId;
        versionNumber = attributes.VersionNumber;
        return true;
    }

    public bool TryGetCaps(SafeFileHandle handle, out Native.HidpCaps caps)
    {
        caps = default;
        if (!Native.HidD_GetPreparsedData(handle, out IntPtr preparsed)) return false;
        try
        {
            return Native.HidP_GetCaps(preparsed, out caps) == 0x00110000;
        }
        finally
        {
            Native.HidD_FreePreparsedData(preparsed);
        }
    }

    public string? TryGetProductString(SafeFileHandle handle)
    {
        IntPtr buffer = Marshal.AllocHGlobal((int)Native.HidProductStringBufferBytes);
        try
        {
            if (!Native.HidD_GetProductString(handle, buffer, Native.HidProductStringBufferBytes)) return null;
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public string? TryGetRegistryProperty(IntPtr deviceInfoSet, ref Native.SpDeviceInfoData deviceInfo, uint property)
    {
        if (!Native.SetupDiGetDeviceRegistryPropertyW(deviceInfoSet, ref deviceInfo, property, out uint regType, IntPtr.Zero, 0, out uint required)
            || regType != Native.RegSz || required < 2) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            if (!Native.SetupDiGetDeviceRegistryPropertyW(deviceInfoSet, ref deviceInfo, property, out regType, buffer, required, out _)
                || regType != Native.RegSz) return null;
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}

public static class HidEnumerator
{
    private static readonly Guid HidInterfaceGuid = new(0x4D1E55B2, 0xF16F, 0x11CF, 0x88, 0xCB, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30);
    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;

    private static readonly HashSet<string> GenericHidNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "HID-compliant device",
        "USB Input Device",
        "HID Keyboard Device",
        "USB Composite Device",
    };

    public static IReadOnlyList<HidDeviceDescriptor> Enumerate() => EnumerateCore(0);

    public static IReadOnlyList<HidDeviceDescriptor> Enumerate(ushort vendorId) => EnumerateCore(vendorId);

    private static IReadOnlyList<HidDeviceDescriptor> EnumerateCore(ushort vendorFilter)
    {
        var result = new List<HidDeviceDescriptor>();
        Guid interfaceGuid = HidInterfaceGuid;
        IntPtr set = Native.SetupDiGetClassDevs(ref interfaceGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
        try
        {
            for (uint index = 0; ; index++)
            {
                var data = new Native.SpDeviceInterfaceData { cbSize = (uint)Marshal.SizeOf<Native.SpDeviceInterfaceData>() };
                Guid enumGuid = HidInterfaceGuid;
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref enumGuid, index, ref data)) break;
                if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out uint required, IntPtr.Zero)
                    && Marshal.GetLastWin32Error() != 122) continue;

                IntPtr detail = Marshal.AllocHGlobal((int)required);
                try
                {
                    Marshal.WriteInt32(detail, 0, Native.DeviceInterfaceDetailCbSize);
                    var devInfo = new Native.SpDeviceInfoData { cbSize = (uint)Marshal.SizeOf<Native.SpDeviceInfoData>() };
                    if (!Native.SetupDiGetDeviceInterfaceDetailWithInfo(set, ref data, detail, required, out _, ref devInfo)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4) ?? "";
                    if (TryInspect(path, vendorFilter, NativeHidInspect.Instance, out var descriptor, set, devInfo)) result.Add(descriptor);
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }
        return result;
    }

    private static bool TryInspect(string path, ushort vendorFilter, out HidDeviceDescriptor descriptor) =>
        TryInspect(path, vendorFilter, NativeHidInspect.Instance, out descriptor);

    internal static bool TryInspect(string path, ushort vendorFilter, IHidInspectNative native, out HidDeviceDescriptor descriptor,
        IntPtr deviceInfoSet = default, Native.SpDeviceInfoData deviceInfo = default)
    {
        descriptor = null!;
        int iface = ParseInterface(path);
        using var handle = OpenInspectHandle(path, native);
        if (handle.IsInvalid) return false;
        if (!native.TryGetIdentity(handle, out ushort vendorId, out ushort productId, out ushort versionNumber)) return false;
        if (vendorFilter != 0 && vendorId != vendorFilter) return false;
        if (!native.TryGetCaps(handle, out Native.HidpCaps caps)) return false;
        string? deviceName = ResolveDeviceName(handle, native, deviceInfoSet, ref deviceInfo);
        descriptor = new HidDeviceDescriptor(vendorId, productId, caps.UsagePage, caps.Usage,
            iface, caps.OutputReportByteLength, caps.FeatureReportByteLength, path, versionNumber, deviceName);
        return true;
    }

    internal static string? CleanDeviceName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string name = raw.Trim();
        if (GenericHidNames.Contains(name)) return null;
        return name.StartsWith("HID-compliant ", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    private static string? ResolveDeviceName(SafeFileHandle handle, IHidInspectNative native, IntPtr deviceInfoSet, ref Native.SpDeviceInfoData deviceInfo)
    {
        if (CleanDeviceName(native.TryGetProductString(handle)) is { } product) return product;
        if (deviceInfoSet == IntPtr.Zero) return null;
        if (CleanDeviceName(native.TryGetRegistryProperty(deviceInfoSet, ref deviceInfo, Native.SpdrpFriendlyName)) is { } friendly)
            return friendly;
        return CleanDeviceName(native.TryGetRegistryProperty(deviceInfoSet, ref deviceInfo, Native.SpdrpDeviceDesc));
    }

    private static SafeFileHandle OpenInspectHandle(string path, IHidInspectNative native)
    {
        var handle = native.Open(path, HidChannel.GenericRead | HidChannel.GenericWrite);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        // 受写保护设备拒绝读写打开；0 访问仅查询元数据即可拿到属性与能力。
        return native.Open(path, 0);
    }

    private static int ParseInterface(string path)
    {
        int hash = path.IndexOf('#');
        if (hash < 0) return 0;
        int end = path.IndexOf('#', hash + 1);
        string token = end < 0 ? path[(hash + 1)..] : path[(hash + 1)..end];
        foreach (string part in token.Split('&'))
        {
            if (part.StartsWith("MI_", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(part.AsSpan(3), System.Globalization.NumberStyles.HexNumber, null, out int mi))
                return mi;
        }
        return 0;
    }
}

internal static class Native
{
    // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize：x64 为 8，x86 Unicode 为 6（ANSI 才为 5）。
    internal static readonly int DeviceInterfaceDetailCbSize = IntPtr.Size == 8 ? 8 : 6;
    internal const uint SpdrpDeviceDesc = 0x00000000;
    internal const uint SpdrpFriendlyName = 0x0000000E;
    internal const uint RegSz = 1;
    internal const uint HidProductStringBufferBytes = 512;

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeOverlapped
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public int Offset;
        public int OffsetHigh;
        public IntPtr EventHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SpDeviceInfoData
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HidAttributes
    {
        public uint Size;
        public ushort VendorId;
        public ushort ProductId;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    internal static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint size, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    internal static extern bool SetupDiGetDeviceInterfaceDetailWithInfo(IntPtr deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint size, out uint requiredSize, ref SpDeviceInfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr deviceInfoSet, ref SpDeviceInfoData deviceInfoData, uint property, out uint propertyRegDataType, IntPtr propertyBuffer, uint propertyBufferSize, out uint requiredSize);

    [DllImport("setupapi.dll")]
    internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_GetAttributes(SafeFileHandle device, ref HidAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_GetProductString(SafeFileHandle device, IntPtr buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr CreateEventW(IntPtr security, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool ResetEvent(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped, out uint transferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool WriteFile(SafeFileHandle file, IntPtr buffer, uint bytesToWrite, out uint bytesWritten, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, uint bytesToRead, out uint bytesRead, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, uint inBufferSize,
        IntPtr outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
}
