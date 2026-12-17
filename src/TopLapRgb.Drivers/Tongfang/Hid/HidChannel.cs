using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TopLapRgb.Drivers.Tongfang.Hid;

public sealed record HidDeviceDescriptor(
    ushort VendorId,
    ushort ProductId,
    ushort UsagePage,
    ushort Usage,
    int InterfaceNumber,
    ushort OutputReportLength,
    ushort FeatureReportLength,
    string Path)
{
    public override string ToString() =>
        $"VID={VendorId:X4} PID={ProductId:X4} page=0x{UsagePage:X4} usage=0x{Usage:X4} iface={InterfaceNumber} out={OutputReportLength} feature={FeatureReportLength}";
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
}

public sealed class HidChannel : IHidChannel
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 3;
    private const uint OpenExisting = 3;

    private SafeFileHandle? _handle;

    public HidChannel(HidDeviceDescriptor descriptor) => Descriptor = descriptor;

    public HidDeviceDescriptor Descriptor { get; }
    public bool IsOpen => _handle is { IsInvalid: false };
    public int LastError { get; private set; }

    public bool Open()
    {
        LastError = 0;
        _handle?.Dispose();
        _handle = Native.CreateFileW(Descriptor.Path, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (_handle.IsInvalid)
        {
            _handle.Dispose();
            _handle = Native.CreateFileW(Descriptor.Path, GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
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

    public bool SetFeature(byte[] report) => _handle != null && Native.HidD_SetFeature(_handle, report, report.Length);

    public bool GetFeature(byte[] report) => _handle != null && Native.HidD_GetFeature(_handle, report, report.Length);

    public bool Write(byte[] report)
    {
        if (_handle == null) return false;
        return Native.WriteFile(_handle, report, (uint)report.Length, out uint written, IntPtr.Zero) && written == report.Length;
    }

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;
    }
}

public static class HidEnumerator
{
    private static readonly Guid HidInterfaceGuid = new(0x4D1E55B2, 0xF16F, 0x11CF, 0x88, 0xCB, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30);
    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;

    public static IReadOnlyList<HidDeviceDescriptor> Enumerate(ushort vendorId)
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
                    Marshal.WriteInt32(detail, 0, IntPtr.Size == 8 ? 8 : 5);
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, required, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4) ?? "";
                    if (TryInspect(path, vendorId, out var descriptor)) result.Add(descriptor);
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

    private static bool TryInspect(string path, ushort vendorFilter, out HidDeviceDescriptor descriptor)
    {
        descriptor = null!;
        int iface = ParseInterface(path);
        using var handle = Native.CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        var attributes = new Native.HidAttributes { Size = (uint)Marshal.SizeOf<Native.HidAttributes>() };
        if (!Native.HidD_GetAttributes(handle, ref attributes)) return false;
        if (vendorFilter != 0 && attributes.VendorId != vendorFilter) return false;
        if (!Native.HidD_GetPreparsedData(handle, out IntPtr preparsed)) return false;
        try
        {
            if (Native.HidP_GetCaps(preparsed, out var caps) != 0x00110000) return false;
            descriptor = new HidDeviceDescriptor(attributes.VendorId, attributes.ProductId, caps.UsagePage, caps.Usage,
                iface, caps.OutputReportByteLength, caps.FeatureReportByteLength, path);
            return true;
        }
        finally
        {
            Native.HidD_FreePreparsedData(preparsed);
        }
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
    [StructLayout(LayoutKind.Sequential)]
    internal struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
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

    [DllImport("setupapi.dll")]
    internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_GetAttributes(SafeFileHandle device, ref HidAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_SetFeature(SafeFileHandle device, byte[] report, int length);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_GetFeature(SafeFileHandle device, byte[] report, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool WriteFile(SafeFileHandle file, byte[] buffer, uint bytesToWrite, out uint bytesWritten, IntPtr overlapped);
}
