using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Diag;

/// <summary>
/// 采集 HID LampArray（usage page 0x0059 / usage 0x0001）描述信息。
/// 副作用：优先以读写权限打开设备（失败时回退只读），并对每个 lamp_id 发送一次
/// LampAttributesRequest Feature 报告后再读取响应；不写颜色、不发送更新报告、不切换 AutonomousMode。
/// 上限：报告描述符 4096 字节、multi_update 512 槽、lamp_count 512 盏；超限时截断并写入 Report.Error。
/// </summary>
internal static class LampArrayInspector
{
    internal const ushort LightingUsagePage = 0x0059;
    private const ushort LampArrayUsage = 0x0001;
    private const int HidpStatusSuccess = 0x00110000;
    private const uint IoctlHidGetReportDescriptor = 0x000B0000;
    private const int MaxReportDescriptorLength = 4096;
    private const int MaxLampCount = 512;
    private const int MaxMultiUpdateSlots = 512;

    private static readonly (ushort LinkUsage, string Kind)[] ReportKinds =
    [
        (0x02, "array_attributes"),
        (0x20, "attributes_request"),
        (0x22, "attributes_response"),
        (0x50, "multi_update"),
        (0x60, "range_update"),
        (0x70, "control"),
    ];

    private static readonly (uint Bit, string Name)[] PurposeFlags =
    [
        (0x01, "control"),
        (0x02, "accent"),
        (0x04, "branding"),
        (0x08, "status"),
        (0x10, "illumination"),
        (0x20, "presentation"),
    ];

    public static bool Matches(HidDeviceDescriptor descriptor) =>
        descriptor.UsagePage == LightingUsagePage && descriptor.Usage == LampArrayUsage;

    public static LampArrayReport Inspect(HidDeviceDescriptor descriptor)
    {
        var layout = EmptyLayout();
        try
        {
            return InspectCore(descriptor);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail(layout, ex.Message);
        }
    }

    private static LampArrayReport InspectCore(HidDeviceDescriptor descriptor)
    {
        using var handle = OpenDevice(descriptor.Path);
        if (handle.IsInvalid)
            return Fail(EmptyLayout(), $"打开设备失败 Win32={Marshal.GetLastWin32Error()}");

        if (!LampArrayNative.HidD_GetPreparsedData(handle, out IntPtr preparsed))
            return Fail(EmptyLayout(), $"读取 preparsed data 失败 Win32={Marshal.GetLastWin32Error()}");
        try
        {
            if (LampArrayNative.HidP_GetCaps(preparsed, out var hidCaps) != HidpStatusSuccess || hidCaps.FeatureReportByteLength == 0)
                return Fail(EmptyLayout(), "HidP_GetCaps 未返回 Feature 报告");
            int reportLength = hidCaps.FeatureReportByteLength;

            var caps = ReadValueCaps(preparsed, out int capsStatus);
            var byteLengths = ResolveReportByteLengths(handle, caps, out string? descriptorWarning);
            string? error = descriptorWarning;
            var reportIds = new Dictionary<string, byte>(StringComparer.Ordinal);
            var reports = new List<LampArrayReportEntry>();
            var unrecognized = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var group in caps.GroupBy(c => c.ReportId).OrderBy(g => g.Key))
            {
                byte reportId = group.Key;
                var first = group.First();
                string? kind = first.LinkUsagePage == LightingUsagePage ? KindOf(first.LinkUsage) : null;
                if (kind == null)
                {
                    unrecognized.Add($"0x{reportId:X2}");
                    continue;
                }
                if (!seen.Add(kind)) continue;
                reportIds[kind] = reportId;
                int length = byteLengths.TryGetValue(reportId, out int parsed) ? parsed : FallbackByteLength(reportId, group);
                reports.Add(new LampArrayReportEntry(kind, $"0x{reportId:X2}", length));
            }

            var missing = ReportKinds.Where(k => !seen.Contains(k.Kind)).Select(k => k.Kind).ToArray();
            int? maxSlots = null;
            if (reportIds.TryGetValue("multi_update", out byte multiId))
            {
                int slots = CountUsageInstances(caps, multiId, 0x21);
                if (slots == 0) slots = CountUsageInstances(caps, multiId, 0x51);
                if (slots > MaxMultiUpdateSlots)
                {
                    error = AppendError(error, $"multi_update_slots={slots} 超出采集上限 {MaxMultiUpdateSlots}");
                    slots = MaxMultiUpdateSlots;
                }
                if (slots > 0) maxSlots = slots;
            }
            var layout = new LampArrayReportLayout(reports, maxSlots, missing, unrecognized);

            LampArrayAttributes? attributes = null;
            if (reportIds.TryGetValue("array_attributes", out byte attributesId)
                && TryReadFeature(handle, attributesId, reportLength, out byte[] attributesReport))
            {
                int len = ByteLengthOf(byteLengths, attributesId, attributesReport.Length);
                attributes = new LampArrayAttributes(
                    (int)ReadUsage(caps, attributesId, 0x03, attributesReport, len, preparsed),
                    (long)ReadUsage(caps, attributesId, 0x04, attributesReport, len, preparsed),
                    (long)ReadUsage(caps, attributesId, 0x05, attributesReport, len, preparsed),
                    (long)ReadUsage(caps, attributesId, 0x06, attributesReport, len, preparsed),
                    (int)ReadUsage(caps, attributesId, 0x07, attributesReport, len, preparsed),
                    (long)ReadUsage(caps, attributesId, 0x08, attributesReport, len, preparsed));
            }

            LampArrayControlState? controlState = null;
            if (reportIds.TryGetValue("control", out byte controlId)
                && TryReadFeature(handle, controlId, reportLength, out byte[] controlReport))
            {
                int len = ByteLengthOf(byteLengths, controlId, controlReport.Length);
                controlState = new LampArrayControlState(ReadUsage(caps, controlId, 0x71, controlReport, len, preparsed) != 0);
            }

            var lamps = new List<LampDescriptor>();
            if (attributes != null
                && reportIds.TryGetValue("attributes_request", out byte requestId)
                && reportIds.TryGetValue("attributes_response", out byte responseId))
            {
                int requestLen = ByteLengthOf(byteLengths, requestId, reportLength);
                int responseLen = ByteLengthOf(byteLengths, responseId, reportLength);
                int lampCount = Math.Min(Math.Max(attributes.LampCount, 0), MaxLampCount);
                ushort? requestLink = FindLinkCollection(caps, requestId, 0x21);
                if (lampCount != attributes.LampCount)
                    error = AppendError(error, $"lamp_count={attributes.LampCount} 超出采集上限 {MaxLampCount}");
                for (int lampId = 0; lampId < lampCount; lampId++)
                {
                    if (requestLink == null)
                    {
                        error = "未找到 LampAttributesRequest 的 LampId 字段";
                        break;
                    }
                    var request = new byte[reportLength];
                    request[0] = requestId;
                    int setStatus = LampArrayNative.HidP_SetUsageValue(LampArrayNative.HidpFeature, LightingUsagePage,
                        requestLink.Value, 0x21, (uint)lampId, preparsed, request, (uint)requestLen);
                    if (setStatus != HidpStatusSuccess || !LampArrayNative.HidD_SetFeature(handle, request, reportLength))
                    {
                        error = $"SET LampAttributesRequest lamp_id={lampId} 失败 Win32={Marshal.GetLastWin32Error()} status=0x{setStatus:X8}";
                        break;
                    }
                    if (!TryReadFeature(handle, responseId, reportLength, out byte[] response))
                    {
                        error = $"GET LampAttributesResponse lamp_id={lampId} 失败 Win32={Marshal.GetLastWin32Error()}";
                        break;
                    }
                    uint purposes = ReadUsage(caps, responseId, 0x26, response, responseLen, preparsed);
                    lamps.Add(new LampDescriptor(
                        (int)ReadUsage(caps, responseId, 0x21, response, responseLen, preparsed),
                        (long)ReadUsage(caps, responseId, 0x23, response, responseLen, preparsed),
                        (long)ReadUsage(caps, responseId, 0x24, response, responseLen, preparsed),
                        (long)ReadUsage(caps, responseId, 0x25, response, responseLen, preparsed),
                        $"0x{purposes:X8}",
                        (long)ReadUsage(caps, responseId, 0x27, response, responseLen, preparsed),
                        (int)ReadUsage(caps, responseId, 0x28, response, responseLen, preparsed),
                        (int)ReadUsage(caps, responseId, 0x29, response, responseLen, preparsed),
                        (int)ReadUsage(caps, responseId, 0x2A, response, responseLen, preparsed),
                        (int)ReadUsage(caps, responseId, 0x2B, response, responseLen, preparsed),
                        ReadUsage(caps, responseId, 0x2C, response, responseLen, preparsed) != 0,
                        $"0x{ReadUsage(caps, responseId, 0x2D, response, responseLen, preparsed):X4}"));
                }
            }

            return new LampArrayReport(layout, attributes, controlState, lamps, Summarize(lamps), error);
        }
        finally
        {
            LampArrayNative.HidD_FreePreparsedData(preparsed);
        }
    }

    private static SafeFileHandle OpenDevice(string path)
    {
        var handle = LampArrayNative.CreateFileW(path, LampArrayNative.GenericRead | LampArrayNative.GenericWrite,
            LampArrayNative.FileShareReadWrite, IntPtr.Zero, LampArrayNative.OpenExisting, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        return LampArrayNative.CreateFileW(path, LampArrayNative.GenericRead,
            LampArrayNative.FileShareReadWrite, IntPtr.Zero, LampArrayNative.OpenExisting, 0, IntPtr.Zero);
    }

    private static LampArrayNative.HidpValueCaps[] ReadValueCaps(IntPtr preparsed, out int status)
    {
        ushort count = 0;
        status = LampArrayNative.HidP_GetValueCaps(LampArrayNative.HidpFeature, IntPtr.Zero, ref count, preparsed);
        if (count == 0) return [];
        var caps = new LampArrayNative.HidpValueCaps[count];
        int requested = count;
        status = LampArrayNative.HidP_GetValueCaps(LampArrayNative.HidpFeature, caps, ref count, preparsed);
        return status == HidpStatusSuccess && count > 0 ? caps[..Math.Min(requested, count)] : [];
    }

    private static Dictionary<byte, int> ResolveReportByteLengths(SafeFileHandle handle, LampArrayNative.HidpValueCaps[] caps, out string? warning)
    {
        byte[]? descriptor = ReadReportDescriptor(handle, out warning);
        if (descriptor is { Length: > 0 })
        {
            var parsed = ParseFeatureReportByteLengths(descriptor);
            if (parsed.Count > 0) return parsed;
        }
        var fallback = new Dictionary<byte, int>();
        foreach (var group in caps.GroupBy(c => c.ReportId))
        {
            int bits = 0;
            foreach (var cap in group) bits += cap.BitSize * cap.ReportCount;
            fallback[group.Key] = (group.Key == 0 ? 0 : 1) + (bits + 7) / 8;
        }
        return fallback;
    }

    private static byte[]? ReadReportDescriptor(SafeFileHandle handle, out string? warning)
    {
        warning = null;
        var buffer = new byte[MaxReportDescriptorLength];
        if (!LampArrayNative.DeviceIoControl(handle, IoctlHidGetReportDescriptor, IntPtr.Zero, 0,
            buffer, (uint)buffer.Length, out uint returned, IntPtr.Zero) || returned == 0)
        {
            if (returned > MaxReportDescriptorLength)
                warning = $"report_descriptor_bytes={returned} 超出采集上限 {MaxReportDescriptorLength}";
            return null;
        }
        if (returned > MaxReportDescriptorLength)
            warning = $"report_descriptor_bytes={returned} 超出采集上限 {MaxReportDescriptorLength}";
        return buffer[..(int)Math.Min(returned, (uint)buffer.Length)];
    }

    private static string AppendError(string? error, string message) =>
        error == null ? message : error + "; " + message;

    internal static Dictionary<byte, int> ParseFeatureReportByteLengths(byte[] descriptor)
    {
        var bitsByReport = new Dictionary<byte, int>();
        var stack = new Stack<(uint ReportSize, uint ReportCount, byte ReportId)>();
        byte reportId = 0;
        uint reportSize = 0;
        uint reportCount = 0;
        int index = 0;
        while (index < descriptor.Length)
        {
            byte prefix = descriptor[index++];
            if (prefix == 0xFE) // Long item: bDataSize + bLongItemTag + data
            {
                if (index + 2 > descriptor.Length) break;
                int longSize = descriptor[index];
                if (index + 2 + longSize > descriptor.Length) break;
                index += 2 + longSize;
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
            if (type == 1)
            {
                if (tag == 7) reportSize = value;
                else if (tag == 8) reportId = (byte)(value & 0xFF);
                else if (tag == 9) reportCount = value;
                else if (tag == 10) stack.Push((reportSize, reportCount, reportId));
                else if (tag == 11 && stack.Count > 0) (reportSize, reportCount, reportId) = stack.Pop();
            }
            else if (type == 0 && tag == 11)
            {
                int totalBits = (int)Math.Min(int.MaxValue / 2, (long)reportSize * reportCount);
                bitsByReport[reportId] = bitsByReport.GetValueOrDefault(reportId) + totalBits;
            }
        }
        var result = new Dictionary<byte, int>();
        foreach (var (id, bits) in bitsByReport)
            result[id] = (id == 0 ? 0 : 1) + (bits + 7) / 8;
        return result;
    }

    private static int FallbackByteLength(byte reportId, IEnumerable<LampArrayNative.HidpValueCaps> caps)
    {
        int bits = 0;
        foreach (var cap in caps) bits += cap.BitSize * cap.ReportCount;
        return (reportId == 0 ? 0 : 1) + (bits + 7) / 8;
    }

    private static int ByteLengthOf(Dictionary<byte, int> lengths, byte reportId, int bufferLength) =>
        lengths.TryGetValue(reportId, out int length) && length > 0 && length <= bufferLength ? length : bufferLength;

    private static bool TryReadFeature(SafeFileHandle handle, byte reportId, int reportLength, out byte[] report)
    {
        var buffer = new byte[reportLength];
        buffer[0] = reportId;
        if (!LampArrayNative.HidD_GetFeature(handle, buffer, reportLength))
        {
            report = [];
            return false;
        }
        report = buffer;
        return true;
    }

    private static string? KindOf(ushort linkUsage)
    {
        foreach (var (usage, kind) in ReportKinds)
            if (usage == linkUsage) return kind;
        return null;
    }

    private static ushort? FindLinkCollection(LampArrayNative.HidpValueCaps[] caps, byte reportId, ushort usage)
    {
        foreach (ref readonly var cap in caps.AsSpan())
        {
            if (cap.ReportId != reportId || cap.UsagePage != LightingUsagePage) continue;
            if (cap.IsRange)
            {
                if (usage >= cap.UsageMin && usage <= cap.UsageMax) return cap.LinkCollection;
            }
            else if (cap.UsageMin == usage)
            {
                return cap.LinkCollection;
            }
        }
        return null;
    }

    private static uint ReadUsage(LampArrayNative.HidpValueCaps[] caps, byte reportId, ushort usage,
        byte[] report, int reportLength, IntPtr preparsed)
    {
        foreach (ref readonly var cap in caps.AsSpan())
        {
            if (cap.ReportId != reportId || cap.UsagePage != LightingUsagePage) continue;
            bool matches = cap.IsRange
                ? usage >= cap.UsageMin && usage <= cap.UsageMax
                : cap.UsageMin == usage;
            if (!matches) continue;
            int status = LampArrayNative.HidP_GetUsageValue(LampArrayNative.HidpFeature, LightingUsagePage,
                cap.LinkCollection, usage, out uint value, preparsed, report, (uint)reportLength);
            return status == HidpStatusSuccess ? value : 0;
        }
        return 0;
    }

    private static int CountUsageInstances(LampArrayNative.HidpValueCaps[] caps, byte reportId, ushort usage)
    {
        int best = 0;
        foreach (ref readonly var cap in caps.AsSpan())
        {
            if (cap.ReportId != reportId || cap.UsagePage != LightingUsagePage) continue;
            int count = 0;
            if (cap.IsRange)
            {
                if (usage >= cap.UsageMin && usage <= cap.UsageMax)
                    count = cap.ReportCount / Math.Max(1, cap.UsageMax - cap.UsageMin + 1);
            }
            else if (cap.UsageMin == usage)
            {
                count = cap.ReportCount;
            }
            if (count > best) best = count;
        }
        return best;
    }

    private static LampArraySummaryCounts Summarize(IReadOnlyList<LampDescriptor> lamps)
    {
        int withBinding = 0, nonProgrammable = 0;
        var byPurpose = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var lamp in lamps)
        {
            if (lamp.InputBinding != "0x0000") withBinding++;
            if (!lamp.IsProgrammable) nonProgrammable++;
            uint raw = lamp.Purposes.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && uint.TryParse(lamp.Purposes.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out uint parsed)
                ? parsed : 0;
            if (raw == 0)
            {
                Increment(byPurpose, "undefined");
                continue;
            }
            foreach (var (bit, name) in PurposeFlags)
                if ((raw & bit) != 0) Increment(byPurpose, name);
            if ((raw & ~0x3Fu) != 0) Increment(byPurpose, "other");
        }
        return new LampArraySummaryCounts(withBinding, byPurpose, nonProgrammable);
    }

    private static void Increment(Dictionary<string, int> counts, string key) =>
        counts[key] = counts.GetValueOrDefault(key) + 1;

    private static LampArrayReportLayout EmptyLayout() =>
        new([], null, ReportKinds.Select(k => k.Kind).ToArray(), []);

    private static LampArrayReport Fail(LampArrayReportLayout layout, string error) =>
        new(layout, null, null, [], new LampArraySummaryCounts(0, new Dictionary<string, int>(), 0), error);
}

internal static class LampArrayNative
{
    internal const int HidpFeature = 2;
    internal const uint GenericRead = 0x80000000;
    internal const uint GenericWrite = 0x40000000;
    internal const uint FileShareReadWrite = 3;
    internal const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct HidpValueCaps
    {
        public ushort UsagePage;
        public byte ReportId;
        [MarshalAs(UnmanagedType.U1)] public bool IsAlias;
        public ushort BitField;
        public ushort LinkCollection;
        public ushort LinkUsage;
        public ushort LinkUsagePage;
        [MarshalAs(UnmanagedType.U1)] public bool IsRange;
        [MarshalAs(UnmanagedType.U1)] public bool IsStringRange;
        [MarshalAs(UnmanagedType.U1)] public bool IsDesignatorRange;
        [MarshalAs(UnmanagedType.U1)] public bool IsAbsolute;
        [MarshalAs(UnmanagedType.U1)] public bool HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        public ushort Reserved2a;
        public ushort Reserved2b;
        public ushort Reserved2c;
        public ushort Reserved2d;
        public ushort Reserved2e;
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin;
        public int LogicalMax;
        public int PhysicalMin;
        public int PhysicalMax;
        public ushort UsageMin;
        public ushort UsageMax;
        public ushort StringMin;
        public ushort StringMax;
        public ushort DesignatorMin;
        public ushort DesignatorMax;
        public ushort DataIndexMin;
        public ushort DataIndexMax;

        public ushort Usage => UsageMin;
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

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_GetFeature(SafeFileHandle device, byte[] report, int reportLength);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern bool HidD_SetFeature(SafeFileHandle device, byte[] report, int reportLength);

    [DllImport("hid.dll")]
    internal static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [DllImport("hid.dll")]
    internal static extern int HidP_GetValueCaps(int reportType, IntPtr valueCaps, ref ushort valueCapsLength, IntPtr preparsedData);

    [DllImport("hid.dll")]
    internal static extern int HidP_GetValueCaps(int reportType, [Out] HidpValueCaps[] valueCaps, ref ushort valueCapsLength, IntPtr preparsedData);

    [DllImport("hid.dll")]
    internal static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage,
        out uint usageValue, IntPtr preparsedData, byte[] report, uint reportLength);

    [DllImport("hid.dll")]
    internal static extern int HidP_SetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage,
        uint usageValue, IntPtr preparsedData, byte[] report, uint reportLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, uint inBufferSize,
        byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
}
