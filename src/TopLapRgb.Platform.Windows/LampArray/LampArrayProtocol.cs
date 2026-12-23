using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Platform.Windows.LampArray;

internal sealed record LampArrayAttributes(
    int LampCount,
    int BoundingBoxWidth,
    int BoundingBoxHeight,
    int BoundingBoxDepth,
    int Kind,
    int MinUpdateInterval);

internal sealed record LampArrayReportMap(
    byte AttributesId,
    byte MultiUpdateId,
    byte ControlId,
    int AttributesLength,
    int MultiUpdateLength,
    int ControlLength,
    int MultiUpdateSlots);

/// <summary>标准 HID LampArray（Usage Page 0x59 / Usage 0x01）报告布局解析与编码。</summary>
internal static class LampArrayProtocol
{
    public const ushort UsagePage = 0x0059;
    public const ushort Usage = 0x0001;
    public const int MinAttributesLength = 23;
    public const int MinControlLength = 2;
    public const int MinMultiUpdateLength = 9;
    public const byte UpdateCompleteFlag = 0x01;

    public const ushort UsageArrayAttributesReport = 0x0002;
    public const ushort UsageAttributesRequestReport = 0x0020;
    public const ushort UsageAttributesResponseReport = 0x0022;
    public const ushort UsageMultiUpdateReport = 0x0050;
    public const ushort UsageRangeUpdateReport = 0x0060;
    public const ushort UsageControlReport = 0x0070;

    public static bool Matches(HidDeviceDescriptor descriptor) =>
        descriptor.UsagePage == UsagePage && descriptor.Usage == Usage;

    public static bool TryParseDescriptor(ReadOnlySpan<byte> descriptor, out LampArrayReportMap? map, out string error)
    {
        map = null;
        error = "";
        var reportIds = new Dictionary<ushort, byte>();
        var featureBits = new Dictionary<byte, long>();
        var globals = new Stack<(ushort UsagePage, uint ReportSize, uint ReportCount, byte ReportId)>();
        ushort usagePage = 0;
        uint reportSize = 0;
        uint reportCount = 0;
        byte reportId = 0;
        List<(ushort Page, ushort Usage)>? localUsages = null;
        int index = 0;
        while (index < descriptor.Length)
        {
            byte prefix = descriptor[index++];
            if (prefix == 0xFE)
            {
                if (index + 2 > descriptor.Length) break;
                int dataSize = descriptor[index];
                index += 2;
                if (dataSize > descriptor.Length - index) break;
                index += dataSize;
                continue;
            }
            int sizeCode = prefix & 0x03;
            int size = sizeCode == 3 ? 4 : sizeCode;
            int type = (prefix >> 2) & 0x03;
            int tag = (prefix >> 4) & 0x0F;
            if (index + size > descriptor.Length) break;
            uint value = 0;
            for (int i = 0; i < size; i++) value |= (uint)descriptor[index + i] << (8 * i);
            index += size;

            if (type == 0)
            {
                if (tag == 10 && localUsages != null)
                {
                    foreach (var (page, usage) in localUsages)
                    {
                        if (page == UsagePage && reportId != 0 && IsReportCollectionUsage(usage))
                            reportIds.TryAdd(usage, reportId);
                    }
                }
                else if (tag == 11)
                {
                    featureBits[reportId] = featureBits.GetValueOrDefault(reportId) + (long)reportSize * reportCount;
                }
                localUsages = null;
                continue;
            }
            if (type == 1)
            {
                switch (tag)
                {
                    case 0:
                        usagePage = (ushort)(value & 0xFFFF);
                        break;
                    case 7:
                        reportSize = value;
                        break;
                    case 8:
                        reportId = (byte)(value & 0xFF);
                        break;
                    case 9:
                        reportCount = value;
                        break;
                    case 10:
                        globals.Push((usagePage, reportSize, reportCount, reportId));
                        break;
                    case 11:
                        if (globals.Count > 0) (usagePage, reportSize, reportCount, reportId) = globals.Pop();
                        break;
                }
                continue;
            }
            if (type == 2 && tag == 0)
            {
                ushort page;
                ushort usage;
                if (size == 4)
                {
                    page = (ushort)(value >> 16);
                    usage = (ushort)(value & 0xFFFF);
                }
                else
                {
                    page = usagePage;
                    usage = (ushort)(value & 0xFFFF);
                }
                (localUsages ??= new List<(ushort, ushort)>()).Add((page, usage));
            }
        }

        if (!reportIds.TryGetValue(UsageArrayAttributesReport, out byte attributesId))
            return Fail(out error, "缺少 LampArrayAttributesReport (0x02)");
        if (!reportIds.TryGetValue(UsageMultiUpdateReport, out byte multiUpdateId))
            return Fail(out error, "缺少 LampMultiUpdateReport (0x50)");
        if (!reportIds.TryGetValue(UsageControlReport, out byte controlId))
            return Fail(out error, "缺少 LampArrayControlReport (0x70)");
        if (!featureBits.TryGetValue(attributesId, out long attributesBits))
            return Fail(out error, "LampArrayAttributesReport 不是 Feature 报告");
        if (!featureBits.TryGetValue(multiUpdateId, out long multiUpdateBits))
            return Fail(out error, "LampMultiUpdateReport 不是 Feature 报告");
        if (!featureBits.TryGetValue(controlId, out long controlBits))
            return Fail(out error, "LampArrayControlReport 不是 Feature 报告");
        int attributesLength = ReportLength(attributesId, attributesBits);
        int multiUpdateLength = ReportLength(multiUpdateId, multiUpdateBits);
        int controlLength = ReportLength(controlId, controlBits);
        if (attributesLength < MinAttributesLength)
            return Fail(out error, $"LampArrayAttributesReport 长度不足：{attributesLength}");
        if (controlLength < MinControlLength)
            return Fail(out error, $"LampArrayControlReport 长度不足：{controlLength}");
        if (multiUpdateLength < MinMultiUpdateLength)
            return Fail(out error, $"LampMultiUpdateReport 长度不足：{multiUpdateLength}");
        int slots = (multiUpdateLength - 3) / 6;
        if (slots <= 0)
            return Fail(out error, "LampMultiUpdateReport 无法解析灯槽数量");
        map = new LampArrayReportMap(attributesId, multiUpdateId, controlId, attributesLength, multiUpdateLength, controlLength, slots);
        return true;
    }

    private static bool Fail(out string error, string message)
    {
        error = message;
        return false;
    }

    public static bool TryParseAttributes(ReadOnlySpan<byte> report, out LampArrayAttributes? attributes)
    {
        attributes = null;
        if (report.Length < MinAttributesLength) return false;
        int lampCount = BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(1, 2));
        int width = BinaryPrimitives.ReadInt32LittleEndian(report.Slice(3, 4));
        int height = BinaryPrimitives.ReadInt32LittleEndian(report.Slice(7, 4));
        int depth = BinaryPrimitives.ReadInt32LittleEndian(report.Slice(11, 4));
        int kind = BinaryPrimitives.ReadInt32LittleEndian(report.Slice(15, 4));
        int minInterval = BinaryPrimitives.ReadInt32LittleEndian(report.Slice(19, 4));
        attributes = new LampArrayAttributes(lampCount, width, height, depth, kind, minInterval);
        return true;
    }

    public static byte[] BuildControlReport(in LampArrayReportMap map, bool autonomousMode)
    {
        var report = new byte[map.ControlLength];
        report[0] = map.ControlId;
        report[1] = (byte)(autonomousMode ? 1 : 0);
        return report;
    }

    public static bool IsReportCollectionUsage(ushort usage) => usage is
        UsageArrayAttributesReport or UsageAttributesRequestReport or UsageAttributesResponseReport
        or UsageMultiUpdateReport or UsageRangeUpdateReport or UsageControlReport;

    private static int ReportLength(byte reportId, long bits) => (reportId == 0 ? 0 : 1) + (int)((bits + 7) / 8);
}

internal static class LampArrayDescriptorReader
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint IoctlHidGetReportDescriptor = 0x000B0000;
    private const int MaxDescriptorBytes = 4096;

    public static bool TryRead(string path, out byte[] descriptor, out string error)
    {
        descriptor = [];
        error = "";
        using SafeFileHandle handle = Open(path, GenericRead | GenericWrite);
        SafeFileHandle? fallback = null;
        SafeFileHandle active = handle;
        if (active.IsInvalid)
        {
            fallback = Open(path, GenericRead);
            active = fallback;
        }
        if (active.IsInvalid)
        {
            error = $"打开 HID 设备失败 Win32={Marshal.GetLastWin32Error()}";
            fallback?.Dispose();
            return false;
        }
        try
        {
            var buffer = new byte[MaxDescriptorBytes];
            if (!DeviceIoControl(active, IoctlHidGetReportDescriptor, IntPtr.Zero, 0, buffer, (uint)buffer.Length, out uint returned, IntPtr.Zero)
                || returned == 0)
            {
                error = $"读取报告描述符失败 Win32={Marshal.GetLastWin32Error()}";
                return false;
            }
            if (returned > MaxDescriptorBytes)
            {
                error = $"报告描述符超出上限 {MaxDescriptorBytes} 字节";
                return false;
            }
            descriptor = buffer[..(int)returned];
            return true;
        }
        finally
        {
            fallback?.Dispose();
        }
    }

    private static SafeFileHandle Open(string path, uint access) =>
        CreateFileW(path, access, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, uint inBufferSize,
        byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
}
