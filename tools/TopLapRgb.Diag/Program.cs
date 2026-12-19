using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Drivers.Tongfang.Hid;

namespace TopLapRgb.Diag;

internal static class Program
{
    private const int EcCapabilityAddress = 1894;
    private const string TongfangCandidateGroup = "tongfang_candidate";
    private const string AuxiliaryGroup = "auxiliary";
    private const string OtherGroup = "other";

    private const string Usage = """
        用法: TopLapRgb.Diag [--json] [--layout <名称>]
          --json           输出结构化 JSON（字段与 devices.json 对齐）
          --layout <名称>  指定布局名称，加载 layouts/<名称>.json（默认 tongfang-ansi-101）
        """;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (!TryParseArgs(args, out bool json, out string layoutName, out bool help, out string? error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (help)
        {
            Console.WriteLine(Usage);
            return 0;
        }
        string root = FindRepositoryRoot();
        var report = Collect(root, layoutName);
        if (json) WriteJson(report);
        else WriteText(report);
        return 0;
    }

    private static bool TryParseArgs(string[] args, out bool json, out string layoutName, out bool help, out string? error)
    {
        json = false;
        layoutName = LayoutInspector.DefaultLayoutName;
        help = false;
        error = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--json")
            {
                json = true;
            }
            else if (arg is "--help" or "-h")
            {
                help = true;
            }
            else if (arg == "--layout")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    error = "--layout 需要指定布局名称";
                    return false;
                }
                layoutName = args[++i].Trim();
            }
            else if (arg.StartsWith("--layout=", StringComparison.Ordinal))
            {
                string value = arg["--layout=".Length..].Trim();
                if (value.Length == 0)
                {
                    error = "--layout 需要指定布局名称";
                    return false;
                }
                layoutName = value;
            }
            else
            {
                error = "未知参数：" + arg;
                return false;
            }
        }
        return true;
    }

    private static string FindRepositoryRoot()
    {
        string[] starts = [Directory.GetCurrentDirectory(), AppContext.BaseDirectory];
        foreach (string start in starts)
        {
            var directory = new DirectoryInfo(start);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "TopLapRGB.sln"))
                    || Directory.Exists(Path.Combine(directory.FullName, "layouts")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        return Directory.GetCurrentDirectory();
    }

    private static DiagReport Collect(string repositoryRoot, string layoutName)
    {
        var descriptors = HidEnumerator.Enumerate();
        var channels = TongfangChannelInspector.Inspect(descriptors);
        var registry = DeviceRegistry.Load(Path.Combine(repositoryRoot, "devices.json"));
        var dmiInfo = DmiInfoReader.Read();
        var ecReader = new AcpiDriverEcReader();
        bool ecReadable = ecReader.TryReadByte(EcCapabilityAddress, out byte ecByte);
        var ec = new EcReport("0x766", ecReadable, ecReadable ? $"0x{ecByte:X2}" : null, ecReadable ? (ecByte & 0x04) != 0 : null);
        var dmi = new DmiReport(dmiInfo.BoardManufacturer, dmiInfo.BoardProduct, dmiInfo.SystemManufacturer, dmiInfo.SystemModel, dmiInfo.Board, dmiInfo.Error);

        var perKeyPaths = channels.PerKeyCandidates.Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
        var auxiliaryPaths = channels.AuxiliaryDevices.Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
        var devices = new List<DiagDevice>(descriptors.Count);
        var matches = new List<WhitelistMatch>();
        int candidateCount = 0, auxiliaryCount = 0, otherCount = 0;
        foreach (var descriptor in descriptors)
        {
            string group = Classify(descriptor, perKeyPaths, auxiliaryPaths);
            if (group == TongfangCandidateGroup) candidateCount++;
            else if (group == AuxiliaryGroup) auxiliaryCount++;
            else otherCount++;

            string? note = null;
            if (group == OtherGroup && descriptor.VendorId == TongfangIds.VendorId)
            {
                string? reason = HidKeyboardScoring.ExclusionReason(descriptor.VendorId, descriptor.ProductId, descriptor.UsagePage,
                    descriptor.Usage, descriptor.FeatureReportLength);
                note = "同方设备但不满足候选条件：" + (reason ?? "非逐键/4 区候选");
            }

            var match = registry.Match(descriptor, dmiInfo.Board);
            string status = match != null
                ? match.Status
                : registry.Configured ? DeviceRegistry.StatusUnlisted : DeviceRegistry.StatusUnconfigured;
            string? protocol = descriptor.VendorId == TongfangIds.VendorId
                && descriptor.FeatureReportLength == TongfangIds.FeatureReportLength
                && descriptor.OutputReportLength == TongfangIds.OutputReportLength
                ? "hid_8x65" : null;
            string vid = $"{descriptor.VendorId:X4}";
            string pid = $"{descriptor.ProductId:X4}";
            string usagePage = $"{descriptor.UsagePage:X4}";
            string usage = $"{descriptor.Usage:X4}";
            string? dmiBoard = dmiInfo.Board ?? match?.DmiBoard;
            devices.Add(new DiagDevice(vid, pid, usagePage, usage, descriptor.InterfaceNumber, protocol, dmiBoard, match?.Profile,
                status, descriptor.OutputReportLength, descriptor.FeatureReportLength, descriptor.Path, group, note));
            if (match != null)
            {
                matches.Add(new WhitelistMatch(descriptor.Path, vid, pid, usagePage, descriptor.InterfaceNumber, match.DmiBoard,
                    match.Profile, match.Status));
            }
        }

        var probe = RunProbe(channels, ecReader);
        var layoutInspection = LayoutInspector.Inspect(repositoryRoot, layoutName);
        var layout = layoutInspection.Report;

        string whitelistMessage = !registry.Configured && registry.Error == null
            ? "未配置 devices.json（仓库根目录不存在该文件）"
            : !registry.Configured
                ? registry.Error!
                : $"已加载 devices.json（{registry.Devices.Count} 条）";
        var whitelist = new WhitelistReport(registry.Configured, whitelistMessage, registry.Error, "devices.json", registry.Devices.Count, matches);

        var notes = new List<string>();
        if (registry.Configured)
        {
            var missingProfiles = registry.PathsOfProfilesNotFound(repositoryRoot);
            if (missingProfiles.Count > 0)
                notes.Add("devices.json 引用的布局文件不存在：" + string.Join("、", missingProfiles));
            bool hasNullDmi = registry.Devices.Any(entry => string.IsNullOrWhiteSpace(entry.DmiBoard));
            if (hasNullDmi && !string.IsNullOrWhiteSpace(dmiInfo.Board))
                notes.Add("devices.json 中 dmi_board 为空，可补填本机 DMI 主板：" + dmiInfo.Board);
        }
        if (!string.IsNullOrEmpty(layout.RawError)) notes.Add("布局原始字段校验异常：" + layout.RawError);
        if (layout.Ok && layout.UnmappedKeys.Count > 0)
            notes.Add($"布局中有 {layout.UnmappedKeys.Count} 个键位 id 未匹配现有 TongfangKeyMap，对应 hid_offset 需真机补齐。");

        string missingText = string.Join("、", layoutInspection.MissingParameters);
        string physicalMessage = layoutInspection.MissingParameters.Count == 0
            ? "布局已声明 phys、hid_offset、aux_offsets。"
            : $"需补齐的物理参数：{missingText}（当前布局未声明；profile 仍指向 layouts/<name>.json，阶段 4 迁移至 profiles/<model>.json）。";
        var physical = new PhysicalParamsReport(layoutInspection.PresentParameters, layoutInspection.MissingParameters,
            physicalMessage, layout.HidOffsetCandidates, notes);

        return new DiagReport(
            DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
            devices,
            new HidCounts(candidateCount, auxiliaryCount, otherCount),
            devices.Count == 0 ? "未发现设备" : null,
            probe,
            ec,
            dmi,
            layout,
            whitelist,
            physical);
    }

    private static string Classify(HidDeviceDescriptor descriptor, HashSet<string> perKeyPaths, HashSet<string> auxiliaryPaths)
    {
        if (auxiliaryPaths.Contains(descriptor.Path)) return AuxiliaryGroup;
        if (descriptor.VendorId == TongfangIds.VendorId && HidKeyboardScoring.IsLightingAuxiliary(descriptor.ProductId)) return AuxiliaryGroup;
        if (perKeyPaths.Contains(descriptor.Path) || HidKeyboardScoring.IsFourZoneDevice(descriptor)) return TongfangCandidateGroup;
        return OtherGroup;
    }

    private static ProbeReport RunProbe(TongfangChannels channels, IEcByteReader ecReader)
    {
        TongfangProbeResult? result = null;
        try
        {
            result = TongfangProbe.Probe(channels: channels, ec: ecReader);
            var capabilities = result.Capabilities;
            var firmware = result.Firmware;
            return new ProbeReport(
                result.Found,
                result.LedCapability.ToString(),
                new ProbeCapabilities(capabilities.Led.ToString(), capabilities.FirmwareSupported, capabilities.CanReadCurrent,
                    capabilities.CanSwitchMode, capabilities.CanWritePersist),
                new ProbeFirmware(firmware.Supported, firmware.CanRead, firmware.CanWritePersist, firmware.ActivePreset,
                    firmware.Presets.Select(p => new ProbePreset(p.Id, p.Name)).ToArray()),
                result.IteCapabilityByte.HasValue ? $"0x{result.IteCapabilityByte.Value:X2}" : null,
                result.Detail,
                result.Failure,
                null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ProbeReport(false, null, null, null, null, "探针执行异常", null, ex.Message);
        }
        finally
        {
            try { result?.Dispose(); } catch { }
        }
    }

    private static void WriteJson(DiagReport report)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        Console.WriteLine(JsonSerializer.Serialize(report, options));
    }

    private static void WriteText(DiagReport report)
    {
        Console.WriteLine("=== TopLapRgb 诊断报告 ===");
        Console.WriteLine("采集时间: " + report.CollectedAt);
        Console.WriteLine();

        Console.WriteLine($"[1] HID 设备（共 {report.Devices.Count} 个）");
        if (report.Devices.Count == 0)
        {
            Console.WriteLine("  未发现设备（HID 枚举为空）");
        }
        else
        {
            (string Key, string Label)[] groups =
            [
                (TongfangCandidateGroup, "同方候选"),
                (AuxiliaryGroup, "辅助设备"),
                (OtherGroup, "其他设备"),
            ];
            foreach (var (key, label) in groups)
            {
                var items = report.Devices.Where(d => d.Group == key).ToList();
                Console.WriteLine($"  {label} ({items.Count}):");
                if (items.Count == 0)
                {
                    Console.WriteLine("    无");
                    continue;
                }
                foreach (var device in items)
                {
                    string protocol = device.Protocol != null ? " protocol=" + device.Protocol : "";
                    Console.WriteLine($"    - {device.Vid}:{device.Pid} page=0x{device.UsagePage} usage=0x{device.Usage} iface={device.InterfaceNumber} out={device.OutputReportLength} feature={device.FeatureReportLength} status={device.Status} profile={device.Profile ?? "-"}{protocol}");
                    Console.WriteLine("      path=" + device.Path);
                    if (!string.IsNullOrEmpty(device.Note)) Console.WriteLine("      note=" + device.Note);
                }
            }
        }
        Console.WriteLine();

        var probe = report.Probe;
        Console.WriteLine("[2] 同方探针");
        Console.WriteLine($"  Found: {probe.Found}");
        Console.WriteLine($"  LedCapability: {probe.LedCapability ?? "-"}");
        if (probe.Capabilities != null)
        {
            var cap = probe.Capabilities;
            Console.WriteLine($"  Capabilities: led={cap.Led} firmwareSupported={cap.FirmwareSupported} canReadCurrent={cap.CanReadCurrent} canSwitchMode={cap.CanSwitchMode} canWritePersist={cap.CanWritePersist}");
        }
        else
        {
            Console.WriteLine("  Capabilities: 不可用");
        }
        if (probe.Firmware != null)
        {
            var firmware = probe.Firmware;
            string presets = string.Join(", ", firmware.Presets.Select(p => $"{p.Id}:{p.Name}"));
            Console.WriteLine($"  Firmware: supported={firmware.Supported} canRead={firmware.CanRead} canWritePersist={firmware.CanWritePersist} activePreset={firmware.ActivePreset ?? "-"} presets({firmware.Presets.Count})=[{presets}]");
        }
        else
        {
            Console.WriteLine("  Firmware: 不可用");
        }
        Console.WriteLine($"  IteCapabilityByte: {probe.IteCapabilityByte ?? "-"}");
        Console.WriteLine($"  Detail: {probe.Detail}");
        Console.WriteLine($"  Failure: {probe.Failure ?? "-"}");
        if (!string.IsNullOrEmpty(probe.Error)) Console.WriteLine("  Error: " + probe.Error);
        Console.WriteLine();

        var ec = report.Ec;
        var dmi = report.Dmi;
        Console.WriteLine("[3] EC 与 DMI");
        if (ec.Readable)
        {
            Console.WriteLine($"  EC {ec.Address} 能力字节: {ec.CapabilityByte}（bit2={(ec.SupportBit2 == true ? 1 : 0)}）");
        }
        else
        {
            Console.WriteLine($"  EC {ec.Address} 能力字节: 读取失败（需要管理员权限或 ACPI 驱动不可用）");
        }
        if (dmi.DmiBoard != null || dmi.BoardManufacturer != null || dmi.BoardProduct != null)
        {
            Console.WriteLine($"  DMI 主板: {dmi.DmiBoard ?? "-"}（Manufacturer={dmi.BoardManufacturer ?? "-"}, Product={dmi.BoardProduct ?? "-"}）");
        }
        else
        {
            Console.WriteLine("  DMI 主板: 不可用");
        }
        if (dmi.SystemManufacturer != null || dmi.SystemModel != null)
        {
            Console.WriteLine($"  DMI 系统: Manufacturer={dmi.SystemManufacturer ?? "-"}, Model={dmi.SystemModel ?? "-"}");
        }
        else
        {
            Console.WriteLine("  DMI 系统: 不可用");
        }
        if (!string.IsNullOrEmpty(dmi.Error)) Console.WriteLine("  DMI 错误: " + dmi.Error);
        Console.WriteLine();

        var layout = report.Layout;
        Console.WriteLine("[4] 布局校验");
        Console.WriteLine($"  布局: {layout.RequestedName} -> {layout.Path}");
        if (!layout.Ok && !layout.Loaded)
        {
            Console.WriteLine("  结果: 加载失败: " + (layout.Error ?? "未知错误"));
        }
        else
        {
            Console.WriteLine(layout.Ok ? "  结果: 通过" : "  结果: 存在问题（见下列校验项）");
            Console.WriteLine($"  键数: {layout.KeyCount}");
            string zones = string.Join("; ", layout.Zones.Select(z => $"#{z.Id} {z.Name}"));
            Console.WriteLine($"  分区 ({layout.Zones.Count}): {zones}");
            if (layout.Coordinates != null)
            {
                var range = layout.Coordinates;
                Console.WriteLine($"  坐标范围: x {range.XMin:0.####}..{range.XMax:0.####}, y {range.YMin:0.####}..{range.YMax:0.####}");
            }
            Console.WriteLine("  重复 index: " + (layout.DuplicateIndices.Count == 0 ? "无" : string.Join(", ", layout.DuplicateIndices)));
            if (layout.OutOfRange.Count == 0)
            {
                Console.WriteLine("  越界坐标: 无");
            }
            else
            {
                Console.WriteLine($"  越界坐标 ({layout.OutOfRange.Count}):");
                foreach (string item in layout.OutOfRange) Console.WriteLine("    - " + item);
            }
            string unmapped = layout.UnmappedKeys.Count == 0 ? "无" : string.Join(", ", layout.UnmappedKeys);
            Console.WriteLine($"  HID 映射: {layout.MappedKeyCount}/{layout.KeyCount} 已映射；未映射: {unmapped}");
            if (!string.IsNullOrEmpty(layout.RawError)) Console.WriteLine("  原始字段异常: " + layout.RawError);
        }
        Console.WriteLine();

        var whitelist = report.Whitelist;
        Console.WriteLine("[5] 白名单匹配");
        Console.WriteLine("  " + whitelist.Message);
        if (!whitelist.Configured)
        {
            if (report.Devices.Count == 0) Console.WriteLine("  未发现设备");
            else Console.WriteLine("  未配置 devices.json，枚举设备的 status 记为 unconfigured");
        }
        else if (whitelist.Matches.Count == 0)
        {
            Console.WriteLine(report.Devices.Count == 0 ? "  未发现设备，无法匹配" : "  无设备命中 devices.json（枚举设备均未声明）");
        }
        else
        {
            Console.WriteLine($"  命中 ({whitelist.Matches.Count}):");
            foreach (var match in whitelist.Matches)
            {
                Console.WriteLine($"    - {match.Vid}:{match.Pid} page=0x{match.UsagePage} iface={match.InterfaceNumber} profile={match.Profile} status={match.Status}");
                Console.WriteLine("      path=" + match.Path);
            }
        }
        Console.WriteLine();

        var physical = report.PhysicalParams;
        Console.WriteLine("[需补齐的物理参数]");
        Console.WriteLine("  " + physical.Message);
        if (physical.HidOffsetCandidates.Count == 0)
        {
            Console.WriteLine("  hid_offset 候选: 无");
        }
        else
        {
            string candidates = string.Join(", ", physical.HidOffsetCandidates.Select(pair => $"{pair.Key}={pair.Value}"));
            Console.WriteLine($"  hid_offset 候选（{physical.HidOffsetCandidates.Count} 项，需真机逐键核对）: {candidates}");
        }
        foreach (string note in physical.Notes) Console.WriteLine("  - " + note);
    }
}
