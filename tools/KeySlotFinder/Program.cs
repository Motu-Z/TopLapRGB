using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Win32;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;

namespace KeySlotFinder;

internal static class Program
{
        /// <summary>
        /// 与布局 JSON 中常见镜像槽位对齐（ShiftL→29/53，ShiftR→317）。
        /// 本工具不修改 src/，因此在此显式标注已知镜像位。
        /// </summary>
        internal static readonly int[] KnownMirrorOffsets = [29, 53, 317];

    internal const int SlotStride = 4;
    internal const int FirstSlotOffset = 1;
    internal const string ExitBlackoutOk = "ok";
    internal const string ExitBlackoutFailed = "exit_blackout_failed";
    internal const string ExitBlackoutSkipped = "skipped";

    internal const string SafetyNotice = "本工具只临时写帧、退出自动交还固件，不修改固件持久化配置或源码。";

    private const int MaxFileNameSegmentLength = 48;
    private const string BiosRegistryPath = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const byte TestRed = 255;
    private const byte TestGreen = 0;
    private const byte TestBlue = 0;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal sealed record DeviceContext(
        string? DmiBoard,
        string? SystemModel,
        string? BiosVersion);

    internal sealed record RepoEnvironmentInfo(
        string ToolVersion,
        bool DevicesJsonExists,
        int? DevicesJsonCount,
        IReadOnlyList<string> LayoutSummaries);

    internal sealed record VerifyTarget(string RawToken, int? Offset, string? SourceKeyId, string? Error);

    internal sealed record VerifyResult(string Target, int? Offset, string Verdict, string? Note = null);

    internal sealed record ConsistencyIssue(string Kind, string Detail);

    internal sealed record CliOptions(bool ScanAll, bool Help, List<string> VerifyTokens, string? Error, string? LayoutPath = null);

    private static int Main(string[] args)
    {
        TrySetUtf8Console();

        CliOptions cli = ParseArgs(args);
        if (cli.Error is not null)
        {
            Console.Error.WriteLine($"参数错误：{cli.Error}");
            PrintUsage();
            return 2;
        }
        if (cli.Help)
        {
            PrintUsage();
            return 0;
        }

        string scanMode = cli.VerifyTokens.Count > 0
            ? "verify"
            : cli.LayoutPath is not null && !cli.ScanAll
                ? "layout"
                : "all";

        Console.WriteLine("==========================================");
        Console.WriteLine($" TopLapRGB 键位槽位探测工具 KeySlotFinder v{GetToolVersion()}");
        Console.WriteLine("==========================================");
        Console.WriteLine($"[安全边界] {SafetyNotice}");
        Console.WriteLine(scanMode switch
        {
            "verify" => $"当前模式：verify（按指令验证：{string.Join(", ", cli.VerifyTokens)}）",
            "layout" => "当前模式：layout（按布局 (y, x) 顺序逐键探测原始槽位，纯红点亮）",
            _ => "当前模式：all（扫描全部 128 个 HID 槽位，纯红点亮）",
        });
        if (cli.LayoutPath is not null)
            Console.WriteLine($"布局文件：{cli.LayoutPath}");
        Console.WriteLine();
        Console.Write("请先退出 TopLapRGB 及官方控灯软件，按回车开始…");
        Console.ReadLine();
        Console.WriteLine();

        try
        {
            return Run(cli, scanMode);
        }
        catch (Exception ex)
        {
            string code = ClassifyFailureCode("runtime", ex.Message);
            Console.WriteLine($"[错误][{code}] 运行期间发生未处理异常：{ex.GetType().Name}: {ex.Message}");
            WaitForExit();
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法: KeySlotFinder --all | --verify <键名|offset>[,<键名|offset>...] | --layout <布局.json> [--verify ...]");
        Console.WriteLine("  --all                 扫描全部 128 个槽位（offset = 1, 5, 9, ..., 509）");
        Console.WriteLine("  --verify <清单>       反向点亮验证指定键名或 offset（支持逗号分隔批量清单）");
        Console.WriteLine("  --layout <path>       可选：加载布局 JSON；单独使用时按布局 (y, x) 顺序逐键探测，配合 --verify 时按布局解析键名");
    }

    internal static CliOptions ParseArgs(string[] args)
    {
        bool scanAll = false;
        bool help = false;
        string? layoutPath = null;
        var verifyTokens = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--all", StringComparison.OrdinalIgnoreCase))
            {
                scanAll = true;
            }
            else if (arg is "--help" or "-h")
            {
                help = true;
            }
            else if (string.Equals(arg, "--verify", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    return new CliOptions(false, false, verifyTokens, "--verify 需要指定键名或 offset", layoutPath);
                AddVerifyTokens(verifyTokens, args[++i]);
            }
            else if (arg.StartsWith("--verify=", StringComparison.OrdinalIgnoreCase))
            {
                string val = arg["--verify=".Length..];
                if (string.IsNullOrWhiteSpace(val))
                    return new CliOptions(false, false, verifyTokens, "--verify 需要指定键名或 offset", layoutPath);
                AddVerifyTokens(verifyTokens, val);
            }
            else if (string.Equals(arg, "--layout", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    return new CliOptions(false, false, verifyTokens, "--layout 需要指定布局 JSON 路径", layoutPath);
                layoutPath = args[++i].Trim();
            }
            else if (arg.StartsWith("--layout=", StringComparison.OrdinalIgnoreCase))
            {
                string val = arg["--layout=".Length..].Trim();
                if (val.Length == 0)
                    return new CliOptions(false, false, verifyTokens, "--layout 需要指定布局 JSON 路径", layoutPath);
                layoutPath = val;
            }
            else
            {
                return new CliOptions(false, false, verifyTokens, $"未知参数：{arg}", layoutPath);
            }
        }

        if (help) return new CliOptions(scanAll, true, verifyTokens, null, layoutPath);
        if (scanAll && verifyTokens.Count > 0)
            return new CliOptions(scanAll, false, verifyTokens, "--all 与 --verify 不能同时使用", layoutPath);
        if (!scanAll && verifyTokens.Count == 0 && layoutPath is null)
            return new CliOptions(false, false, verifyTokens, "请指定 --all、--verify 或 --layout", layoutPath);
        return new CliOptions(scanAll, false, verifyTokens, null, layoutPath);
    }

    private static void AddVerifyTokens(List<string> dest, string raw)
    {
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 0) dest.Add(part);
        }
    }

    private static int Run(CliOptions cli, string scanMode)
    {
        DeviceContext context = ReadDeviceContext();
        RepoEnvironmentInfo env = ReadRepoEnvironment();
        var failureCodes = new List<string>();

        KeyboardLayout? layout = null;
        if (cli.LayoutPath is not null)
        {
            try
            {
                layout = KeyboardLayout.LoadFile(cli.LayoutPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                Console.WriteLine($"[错误][layout_invalid] 无法加载布局文件 {cli.LayoutPath}：{ex.Message}");
                WaitForExit();
                return 2;
            }
        }
        string? layoutSummary = layout is null ? null : $"{layout.Id}（{layout.Name}，{layout.Leds.Length} 键，{cli.LayoutPath}）";

        Console.WriteLine($"[环境] DMI 主板：{context.DmiBoard ?? "unknown"}");
        Console.WriteLine($"[环境] 系统型号：{context.SystemModel ?? "unknown"}");
        Console.WriteLine($"[环境] BIOS 版本：{context.BiosVersion ?? "unknown"}");
        Console.WriteLine($"[环境] 工具版本：{env.ToolVersion} | devices.json：{(env.DevicesJsonExists ? $"存在（{env.DevicesJsonCount} 条）" : "未找到")}");
        if (layoutSummary is not null) Console.WriteLine($"[布局] {layoutSummary}");
        Console.WriteLine();

        IReadOnlyList<HidDeviceDescriptor> allTongfang = HidEnumerator.Enumerate(TongfangIds.VendorId);
        if (allTongfang.Count == 0)
        {
            string code = ClassifyFailureCode("enumerate", "未检测到任何同方 ITE (VID=048D) HID 设备");
            Console.WriteLine($"[错误][{code}] 未检测到任何同方 ITE (VID=048D) HID 设备。");
            Console.WriteLine("请确认：1) 以管理员身份运行；2) 笔记本支持同方 ITE 逐键 RGB。");
            WaitForExit();
            return 1;
        }

        TongfangChannels inspected = TongfangChannelInspector.Inspect(allTongfang);
        var perKeyFf03 = new List<HidDeviceDescriptor>();
        foreach (HidDeviceDescriptor dev in inspected.PerKeyCandidates)
        {
            if (dev.UsagePage == TongfangIds.PerKeyUsagePage)
                perKeyFf03.Add(dev);
            else
                Console.WriteLine($"[跳过] 非 FF03 候选口：{dev}");
        }
        foreach (HidDeviceDescriptor dev in allTongfang)
        {
            if (dev.UsagePage != TongfangIds.PerKeyUsagePage)
                Console.WriteLine($"[跳过] 非逐键 FF03 设备：{dev}");
        }

        if (perKeyFf03.Count == 0)
        {
            string code = ClassifyFailureCode("enumerate", "未找到 usage_page=FF03");
            Console.WriteLine();
            Console.WriteLine($"[错误][{code}] 未找到 usage_page=FF03 的同方逐键键盘 HID 接口。");
            Console.WriteLine("（已按要求跳过 PID=CE00 / usage_page=FF12 等辅助灯带或四分区设备）");
            WaitForExit();
            return 1;
        }

        var targetChannels = new TongfangChannels(
            perKeyFf03,
            FourZone: false,
            LightbarAux: false,
            HingeAux: false,
            LogoAux: false,
            AuxiliaryDevices: Array.Empty<HidDeviceDescriptor>());

        HidDeviceDescriptor selectedDevice = perKeyFf03[0];
        Console.WriteLine();
        Console.WriteLine($"[连接] 选用逐键 HID 口：{selectedDevice}");

        using TongfangProbeResult probe = TongfangProbe.Probe(targetChannels);
        if (!probe.Found || probe.Keyboard is null)
        {
            string detail = string.IsNullOrWhiteSpace(probe.Failure) ? probe.Detail : $"{probe.Detail} ({probe.Failure})";
            string code = ClassifyFailureCode("probe", detail);
            Console.WriteLine($"[错误][{code}] 打开或握手同方逐键键盘失败：{detail}");
            WaitForExit();
            return 1;
        }

        TongfangKeyboard keyboard = probe.Keyboard;
        byte fw = keyboard.FirmwareVersion;
        Console.WriteLine($"[成功] {probe.Detail}");
        if (!FirmwareCodec.SupportedFirmwareVersions.Contains(fw))
        {
            Console.WriteLine($"[提示] 固件版本 0x{fw:X2} 暂不在 SupportedFirmwareVersions 列表中，但握手已通过，可继续探测；退出时将走兜底恢复。");
        }

        if (!keyboard.BeginSoftwareStreaming())
        {
            string code = ClassifyFailureCode("streaming", "无法进入软件自定义帧模式或 0x88 回读失败");
            Console.WriteLine($"[错误][{code}] 无法进入软件自定义帧模式（可能被官方控灯软件或其它进程占用，或 0x88 回读失败）。");
            Console.WriteLine("请确认已完全退出 TopLapRGB、控制台/控制中心等控灯程序后重试。");
            WaitForExit();
            return 1;
        }

        var frame512 = new byte[TongfangIds.FrameSize];
        var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rawHistory = new List<(string Key, int Offset)>();
        var verifyResults = new List<VerifyResult>();
        bool streamHealthy = true;
        bool restored = false;
        string exitBlackoutStatus = ExitBlackoutSkipped;
        int totalSlots = 0;

        try
        {
            IReadOnlyDictionary<string, int> referenceMap = layout is null
                ? BuildReferenceKeyMap()
                : TongfangKeyMap.BuildKeyMap(layout);

            if (scanMode == "verify")
            {
                List<VerifyTarget> targets = ParseVerifyTargets(cli.VerifyTokens, referenceMap);
                totalSlots = targets.Count;
                RunVerifyLoop(keyboard, frame512, targets, verifyResults, failureCodes, ref streamHealthy);
            }
            else if (scanMode == "layout")
            {
                List<VerifyTarget> targets = BuildLayoutTargets(layout!, referenceMap);
                totalSlots = targets.Count;
                RunVerifyLoop(keyboard, frame512, targets, verifyResults, failureCodes, ref streamHealthy);
            }
            else
            {
                Dictionary<int, string> offsetLabels = layout is null
                    ? BuildKnownOffsetLabels()
                    : BuildLayoutOffsetLabels(layout);
                List<int> slotsToScan = EnumerateAllSlots();
                totalSlots = slotsToScan.Count;
                RunSweepLoop(keyboard, frame512, scanMode, offsetLabels, slotsToScan, results, rawHistory, failureCodes, ref streamHealthy);
            }
        }
        finally
        {
            if (streamHealthy && keyboard.SoftwareStreaming)
            {
                exitBlackoutStatus = TryBlackoutBeforeHandBack(() =>
                {
                    Array.Clear(frame512);
                    return keyboard.WriteSoftwareFrame(frame512);
                });
                if (exitBlackoutStatus == ExitBlackoutFailed)
                {
                    failureCodes.Add(ExitBlackoutFailed);
                    Console.WriteLine($"[警告][{ExitBlackoutFailed}] 退出前全黑帧写入失败（已重试一次），若键盘卡在亮红请重启控灯或插拔电源。");
                }
            }

            restored = keyboard.HandBackToFirmware();
            if (!restored)
            {
                restored = keyboard.HandBackBestEffort();
            }
            if (!restored)
            {
                failureCodes.Add("handback_fail");
            }
        }

        Console.WriteLine();
        Console.WriteLine(restored
            ? "[恢复] 已将键盘灯效交还给固件。"
            : "[警告][handback_fail] 交还固件失败，请重启键盘灯控或重新打开官方控灯软件恢复。");

        Console.WriteLine();
        Console.Write("可选备注（机型俗称 / 哪些键仍不亮，直接回车跳过）：");
        string? note = Console.ReadLine()?.Trim();

        IReadOnlyList<ConsistencyIssue> consistency = BuildConsistencySummary(
            rawHistory,
            layout is null ? BuildReferenceKeyMap() : TongfangKeyMap.BuildKeyMap(layout));
        string reportText = BuildReport(
            selectedDevice,
            context,
            env,
            scanMode,
            fw,
            totalSlots,
            results,
            verifyResults,
            consistency,
            restored,
            exitBlackoutStatus,
            failureCodes,
            note,
            layoutSummary);

        Console.WriteLine();
        Console.WriteLine(reportText);

        string fileName = BuildReportFileName(context, selectedDevice);
        SaveReport(fileName, reportText);
        TryCopyToClipboard(reportText);

        WaitForExit();
        return failureCodes.Contains("write_frame_fail") || !restored ? 1 : 0;
    }

    private static void RunVerifyLoop(
        TongfangKeyboard keyboard,
        byte[] frame512,
        List<VerifyTarget> targets,
        List<VerifyResult> verifyResults,
        List<string> failureCodes,
        ref bool streamHealthy)
    {
        Console.WriteLine("操作说明：观察键盘点亮的按键是否符合预期；输入 y 符合，n 不符，f 闪烁，s 跳过，q 提前结束。");
        Console.WriteLine();

        for (int i = 0; i < targets.Count; i++)
        {
            VerifyTarget target = targets[i];
            if (target.Offset is null)
            {
                Console.WriteLine($"[{i + 1}/{targets.Count}] {target.RawToken} — 无法解析：{target.Error}");
                verifyResults.Add(new VerifyResult(target.RawToken, null, "unresolved", target.Error));
                continue;
            }

            int offset = target.Offset.Value;
            Array.Clear(frame512);
            frame512[offset] = TestRed;
            frame512[offset + 1] = TestGreen;
            frame512[offset + 2] = TestBlue;

            if (!keyboard.WriteSoftwareFrame(frame512))
            {
                failureCodes.Add("write_frame_fail");
                Console.WriteLine($"[错误][write_frame_fail] 写入验证帧失败（target={target.RawToken}, offset={offset}）。");
                streamHealthy = false;
                break;
            }

            while (true)
            {
                Console.Write($"[{i + 1}/{targets.Count}] 验证 {target.RawToken}（offset={offset}）— y 符合 / n 不符 / f 闪烁 / s 跳过 / q 结束：");
                string? rawInput = Console.ReadLine();
                if (rawInput is null) return;
                string input = rawInput.Trim().ToLowerInvariant();

                if (input == "q")
                {
                    Console.WriteLine("已提前结束验证。");
                    return;
                }
                if (input == "f")
                {
                    if (!FlashSlotRaw(keyboard, frame512, offset))
                    {
                        failureCodes.Add("write_frame_fail");
                        Console.WriteLine($"[错误][write_frame_fail] 闪烁验证帧失败（offset={offset}）。");
                        streamHealthy = false;
                        return;
                    }
                    continue;
                }
                if (input is "y" or "yes")
                {
                    verifyResults.Add(new VerifyResult(target.RawToken, offset, "match"));
                    Console.WriteLine($"[验证] {target.RawToken} (offset={offset}) -> match");
                    break;
                }
                if (input is "n" or "no")
                {
                    Console.Write("可选备注（实际亮了哪个键？直接回车跳过）：");
                    string? actual = Console.ReadLine()?.Trim();
                    verifyResults.Add(new VerifyResult(target.RawToken, offset, "mismatch", string.IsNullOrEmpty(actual) ? null : actual));
                    Console.WriteLine($"[验证] {target.RawToken} (offset={offset}) -> mismatch");
                    break;
                }
                if (input is "s" or "")
                {
                    verifyResults.Add(new VerifyResult(target.RawToken, offset, "skipped"));
                    break;
                }
                Console.WriteLine("请输入 y / n / f / s / q。");
            }
        }
    }

    private static void RunSweepLoop(
        TongfangKeyboard keyboard,
        byte[] frame512,
        string scanMode,
        Dictionary<int, string> offsetLabels,
        List<int> slotsToScan,
        Dictionary<string, int> results,
        List<(string Key, int Offset)> rawHistory,
        List<string> failureCodes,
        ref bool streamHealthy)
    {
        Console.WriteLine();
        Console.WriteLine($"帧长度：{TongfangIds.FrameSize} 字节（步长 {SlotStride}，共 {TongfangIds.FrameSize / SlotStride} 个槽位）");
        Console.WriteLine($"扫描模式：{scanMode}");
        Console.WriteLine($"待测槽位：{slotsToScan.Count} 个");
        Console.WriteLine();
        Console.WriteLine("操作说明：观察键盘上是否有按键亮起纯红；有就输入键名回车，没亮直接回车。");
        Console.WriteLine("快捷命令：f 闪烁确认，c 清除当前槽位记录，b 回退，q 提前结束。");
        Console.WriteLine("常用待补键名参考：Insert / ScrLk / Menu / CtrlR");
        Console.WriteLine();

        int index = 0;
        while (index < slotsToScan.Count)
        {
            int offset = slotsToScan[index];
            Array.Clear(frame512);
            frame512[offset] = TestRed;
            frame512[offset + 1] = TestGreen;
            frame512[offset + 2] = TestBlue;

            if (!keyboard.WriteSoftwareFrame(frame512))
            {
                failureCodes.Add("write_frame_fail");
                Console.WriteLine($"[错误][write_frame_fail] 写入测试帧失败（offset={offset}），设备通道可能已断开或进入故障状态。");
                streamHealthy = false;
                break;
            }

            string knownHint = offsetLabels.TryGetValue(offset, out string? knownLabel) ? $" [当前已知: {knownLabel}]" : " [未映射]";
            Console.Write($"[{index + 1}/{slotsToScan.Count}] 当前槽位 offset = {offset}{knownHint} — 输入键名回车，没亮直接回车，f 闪烁，c 清除，b 回退，q 结束：");
            string? rawInput = Console.ReadLine();
            if (rawInput is null) break;

            string input = rawInput.Trim();
            if (string.Equals(input, "q", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("已提前结束扫描。");
                break;
            }
            if (string.Equals(input, "f", StringComparison.OrdinalIgnoreCase))
            {
                if (!FlashSlotRaw(keyboard, frame512, offset))
                {
                    failureCodes.Add("write_frame_fail");
                    Console.WriteLine($"[错误][write_frame_fail] 闪烁测试帧失败（offset={offset}），设备通道可能已断开。");
                    streamHealthy = false;
                    break;
                }
                continue;
            }
            if (string.Equals(input, "c", StringComparison.OrdinalIgnoreCase))
            {
                string? removedKey = RemoveKeyAtOffset(results, offset);
                Console.WriteLine(removedKey is not null
                    ? $"[已清除] offset={offset} 原记录 “{removedKey}” 已移除。"
                    : $"[提示] 槽位 offset={offset} 当前无记录。");
                continue;
            }
            if (string.Equals(input, "b", StringComparison.OrdinalIgnoreCase))
            {
                if (index > 0) index--;
                else Console.WriteLine("已经是第一个槽位，无法继续回退。");
                continue;
            }

            if (input.Length > 0)
            {
                rawHistory.Add((input, offset));
                string? previousKeyAtOffset = null;
                foreach (var pair in results)
                {
                    if (pair.Value == offset && !string.Equals(pair.Key, input, StringComparison.OrdinalIgnoreCase))
                    {
                        previousKeyAtOffset = pair.Key;
                        break;
                    }
                }
                if (previousKeyAtOffset is not null)
                {
                    results.Remove(previousKeyAtOffset);
                    Console.WriteLine($"[提示] 槽位 offset={offset} 原记录 “{previousKeyAtOffset}” 已替换为 “{input}”。");
                }
                if (results.TryGetValue(input, out int previousOffset) && previousOffset != offset)
                {
                    Console.WriteLine($"[提示] 键名 “{input}” 已由 offset={previousOffset} 覆盖为 offset={offset}。");
                }
                results[input] = offset;
                Console.WriteLine($"[记录] {input} -> {offset}");
            }

            index++;
        }
    }

    /// <summary>退出前发送全黑帧并检查返回值；失败时重试一次，仍失败返回 exit_blackout_failed。</summary>
    internal static string TryBlackoutBeforeHandBack(Func<bool> writeBlackFrame)
    {
        if (writeBlackFrame()) return ExitBlackoutOk;
        return writeBlackFrame() ? ExitBlackoutOk : ExitBlackoutFailed;
    }

    internal static string ClassifyFailureCode(string stage, string? detail)
    {
        string text = detail ?? string.Empty;
        if (stage == "write_frame") return "write_frame_fail";
        if (stage == "handback") return "handback_fail";
        if (ContainsAny(text, "0x88", "回读", "readback")) return "readback_fail";
        if (ContainsAny(text, "管理员", "admin", "access denied", "拒绝访问", "权限")) return "no_admin";
        if (ContainsAny(text, "占用", "busy", "in use")) return "device_busy";
        if (stage == "streaming") return "device_busy";
        return "handshake_fail";
    }

    private static bool ContainsAny(string text, params string[] terms)
    {
        foreach (string term in terms)
        {
            if (text.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static List<VerifyTarget> ParseVerifyTargets(
        IEnumerable<string> tokens,
        IReadOnlyDictionary<string, int> referenceKeyMap,
        int frameSize = TongfangIds.FrameSize)
    {
        var list = new List<VerifyTarget>();
        foreach (string raw in tokens)
        {
            string token = raw.Trim();
            if (token.Length == 0) continue;
            if (int.TryParse(token, out int numericOffset))
            {
                if (numericOffset < 0 || numericOffset + 2 >= frameSize)
                    list.Add(new VerifyTarget(token, null, null, $"offset 超出帧范围 (0..{frameSize - 3})"));
                else
                    list.Add(new VerifyTarget(token, numericOffset, null, null));
            }
            else if (referenceKeyMap.TryGetValue(token, out int mappedOffset))
            {
                list.Add(new VerifyTarget(token, mappedOffset, token, null));
            }
            else
            {
                list.Add(new VerifyTarget(token, null, null, "TongfangKeyMap 中未找到该键名"));
            }
        }
        return list;
    }

    internal static IReadOnlyList<ConsistencyIssue> BuildConsistencySummary(
        IEnumerable<(string Key, int Offset)> rawEntries,
        IReadOnlyDictionary<string, int> referenceKeyMap)
    {
        var issues = new List<ConsistencyIssue>();
        var entries = rawEntries
            .Where(e => !string.IsNullOrWhiteSpace(e.Key))
            .Select(e => (Key: e.Key.Trim(), e.Offset))
            .ToList();

        // 1. 一键名对应多 offset
        foreach (var g in entries.GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            var distinctOffsets = g.Select(x => x.Offset).Distinct().OrderBy(x => x).ToList();
            if (distinctOffsets.Count > 1)
                issues.Add(new ConsistencyIssue("multi_offset_key", $"键名 {g.Key} 对应多个 offset：[{string.Join(", ", distinctOffsets)}]"));
        }

        // 2. 一 offset 对应多键名
        foreach (var g in entries.GroupBy(e => e.Offset))
        {
            var distinctKeys = g.Select(x => x.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinctKeys.Count > 1)
                issues.Add(new ConsistencyIssue("multi_key_offset", $"offset={g.Key} 对应多个键名：[{string.Join(", ", distinctKeys)}]"));
        }

        // 3. 与参考表冲突
        var refOffsetToKey = new Dictionary<int, string>();
        foreach (var (k, off) in referenceKeyMap)
            refOffsetToKey.TryAdd(off, k);

        var seenConflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, offset) in entries)
        {
            if (referenceKeyMap.TryGetValue(key, out int refOffset) && refOffset != offset)
            {
                string msg = $"键名 {key}：实测 offset={offset}，参考 offset={refOffset}";
                if (seenConflicts.Add("k:" + msg))
                    issues.Add(new ConsistencyIssue("ref_conflict", msg));
            }
            if (refOffsetToKey.TryGetValue(offset, out string? refKey)
                && !string.Equals(refKey, key, StringComparison.OrdinalIgnoreCase))
            {
                string msg = $"offset={offset}：实测 {key}，参考 {refKey}";
                if (seenConflicts.Add("o:" + msg))
                    issues.Add(new ConsistencyIssue("ref_conflict", msg));
            }
        }

        return issues;
    }

    private static RepoEnvironmentInfo ReadRepoEnvironment()
    {
        string version = GetToolVersion();
        string? root = FindRepoRoot();
        if (root is null)
            return new RepoEnvironmentInfo(version, false, null, Array.Empty<string>());

        bool devicesExists = false;
        int? devicesCount = null;
        string devicesPath = Path.Combine(root, "devices.json");
        if (File.Exists(devicesPath))
        {
            devicesExists = true;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(devicesPath, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("devices", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
                    devicesCount = arr.GetArrayLength();
            }
            catch
            {
                devicesCount = null;
            }
        }

        var layouts = new List<string>();
        string layoutsDir = Path.Combine(root, "layouts");
        if (Directory.Exists(layoutsDir))
        {
            foreach (string file in Directory.GetFiles(layoutsDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    byte[] hash = SHA256.HashData(File.ReadAllBytes(file));
                    string shortHash = Convert.ToHexString(hash)[..8].ToLowerInvariant();
                    layouts.Add($"{Path.GetFileName(file)} ({shortHash})");
                }
                catch
                {
                    layouts.Add(Path.GetFileName(file));
                }
            }
        }

        return new RepoEnvironmentInfo(version, devicesExists, devicesCount, layouts);
    }

    private static string? FindRepoRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "TopLapRGB.sln"))
                    || File.Exists(Path.Combine(dir.FullName, "devices.json")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        return null;
    }

    private static string GetToolVersion()
    {
        var asm = typeof(Program).Assembly;
        return asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? asm.GetName().Version?.ToString()
            ?? "0.1.0";
    }

    private static DeviceContext ReadDeviceContext()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(BiosRegistryPath, writable: false);
            if (key is null) return new DeviceContext(null, null, null);
            string? boardManufacturer = ReadRegistryString(key, "BaseBoardManufacturer");
            string? boardProduct = ReadRegistryString(key, "BaseBoardProduct");
            string? systemModel = ReadRegistryString(key, "SystemProductName");
            string? biosVersion = ReadRegistryString(key, "BIOSVersion");
            return new DeviceContext(Combine(boardManufacturer, boardProduct), systemModel, biosVersion);
        }
        catch
        {
            return new DeviceContext(null, null, null);
        }
    }

    private static string? ReadRegistryString(RegistryKey key, string valueName)
    {
        object? raw = key.GetValue(valueName);
        if (raw is string text)
        {
            string trimmed = text.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }
        if (raw is string[] lines)
        {
            string joined = string.Join(" ", lines.Select(s => s?.Trim()).Where(s => !string.IsNullOrEmpty(s)));
            return joined.Length == 0 ? null : joined;
        }
        return null;
    }

    private static string? Combine(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first)) return string.IsNullOrWhiteSpace(second) ? null : second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        return first + " " + second;
    }

    internal static string BuildReportFileName(DeviceContext context, HidDeviceDescriptor device) =>
        BuildReportFileName(context.DmiBoard, context.SystemModel, $"{device.VendorId:X4}_{device.ProductId:X4}");

    internal static string BuildReportFileName(string? dmiBoard, string? systemModel, string vidPid)
    {
        string rawBoard = !string.IsNullOrWhiteSpace(dmiBoard)
            ? dmiBoard
            : !string.IsNullOrWhiteSpace(systemModel)
                ? systemModel
                : "Unknown";
        string boardSegment = SanitizeFileNameSegment(rawBoard);
        return $"TopLapRgb-KeySlots-{boardSegment}-{vidPid}.md";
    }

    internal static string SanitizeFileNameSegment(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "Unknown";
        var sb = new StringBuilder(input.Length);
        bool lastUnderscore = false;
        foreach (char ch in input.Trim())
        {
            bool invalid = char.IsWhiteSpace(ch) || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|';
            if (invalid)
            {
                if (!lastUnderscore)
                {
                    sb.Append('_');
                    lastUnderscore = true;
                }
            }
            else
            {
                sb.Append(ch);
                lastUnderscore = ch == '_';
            }
        }
        string cleaned = sb.ToString().Trim('_');
        if (cleaned.Length > MaxFileNameSegmentLength)
            cleaned = cleaned[..MaxFileNameSegmentLength].TrimEnd('_');
        return cleaned.Length == 0 ? "Unknown" : cleaned;
    }

    private static Dictionary<string, int> BuildReferenceKeyMap()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string keyId in TongfangKeyMap.KeyIds)
        {
            if (TongfangKeyMap.TryGetOffset(keyId, out int offset))
                map.TryAdd(keyId, offset);
        }
        return map;
    }

    /// <summary>按布局 (y, x) 顺序生成逐键探测目标；未映射槽位的键保留为 unresolved。</summary>
    internal static List<VerifyTarget> BuildLayoutTargets(
        KeyboardLayout layout,
        IReadOnlyDictionary<string, int> referenceKeyMap)
    {
        var targets = new List<VerifyTarget>();
        foreach (LedPoint led in KeyCalibrationSession.OrderLayoutKeys(layout))
        {
            if (referenceKeyMap.TryGetValue(led.Id, out int offset))
                targets.Add(new VerifyTarget(led.Id, offset, led.Id, null));
            else
                targets.Add(new VerifyTarget(led.Id, null, led.Id, "布局键未映射槽位"));
        }
        return targets;
    }

    /// <summary>扫描提示标签：布局键名优先，叠加内置参考表与已知镜像。</summary>
    internal static Dictionary<int, string> BuildLayoutOffsetLabels(KeyboardLayout layout)
    {
        var labels = new Dictionary<int, List<string>>();
        void Add(int offset, string label)
        {
            if (!labels.TryGetValue(offset, out List<string>? list))
            {
                list = new List<string>();
                labels[offset] = list;
            }
            if (!list.Contains(label, StringComparer.OrdinalIgnoreCase)) list.Add(label);
        }

        var map = TongfangKeyMap.BuildKeyMap(layout);
        foreach (LedPoint led in KeyCalibrationSession.OrderLayoutKeys(layout))
        {
            if (map.TryGetValue(led.Id, out int offset))
                Add(offset, led.Id);
        }
        foreach (var (offset, label) in BuildKnownOffsetLabels())
        {
            if (labels.ContainsKey(offset)) continue;
            labels[offset] = new List<string> { label };
        }
        return labels.ToDictionary(kv => kv.Key, kv => string.Join("/", kv.Value));
    }

    private static Dictionary<int, string> BuildKnownOffsetLabels()
    {
        var map = new Dictionary<int, List<string>>();
        foreach (string keyId in TongfangKeyMap.KeyIds)
        {
            if (TongfangKeyMap.TryGetOffset(keyId, out int offset))
            {
                if (!map.TryGetValue(offset, out List<string>? keys))
                {
                    keys = new List<string>();
                    map[offset] = keys;
                }
                if (!keys.Contains(keyId, StringComparer.OrdinalIgnoreCase))
                    keys.Add(keyId);
            }
        }

        var labels = map.ToDictionary(kv => kv.Key, kv => string.Join("/", kv.Value));
        foreach (int mirror in KnownMirrorOffsets)
        {
            if (!labels.ContainsKey(mirror))
            {
                labels[mirror] = mirror switch
                {
                    29 => "已知镜像(ShiftL)",
                    53 => "已知镜像(ShiftL 第 3 灯珠)",
                    317 => "已知镜像(ShiftR)",
                    _ => "已知镜像",
                };
            }
        }
        return labels;
    }

    private static bool FlashSlotRaw(TongfangKeyboard keyboard, byte[] frame512, int offset)
    {
        for (int i = 0; i < 2; i++)
        {
            Array.Clear(frame512);
            if (!keyboard.WriteSoftwareFrame(frame512)) return false;
            Thread.Sleep(160);
            frame512[offset] = TestRed;
            frame512[offset + 1] = TestGreen;
            frame512[offset + 2] = TestBlue;
            if (!keyboard.WriteSoftwareFrame(frame512)) return false;
            Thread.Sleep(160);
        }
        return true;
    }

    private static string? RemoveKeyAtOffset(Dictionary<string, int> results, int offset)
    {
        var toRemove = results.Where(kv => kv.Value == offset).Select(kv => kv.Key).ToList();
        if (toRemove.Count == 0) return null;
        foreach (string key in toRemove) results.Remove(key);
        return string.Join(", ", toRemove);
    }

    internal static List<int> EnumerateAllSlots(int frameSize = TongfangIds.FrameSize, int firstOffset = FirstSlotOffset, int stride = SlotStride)
    {
        var slots = new List<int>();
        for (int offset = firstOffset; offset + 2 < frameSize; offset += stride)
            slots.Add(offset);
        return slots;
    }

    internal static string BuildReport(
        HidDeviceDescriptor device,
        DeviceContext context,
        RepoEnvironmentInfo env,
        string scanMode,
        byte firmwareVersion,
        int totalSlots,
        Dictionary<string, int> results,
        IReadOnlyList<VerifyResult> verifyResults,
        IReadOnlyList<ConsistencyIssue> consistencyIssues,
        bool handBackSucceeded,
        string exitBlackoutStatus,
        IReadOnlyList<string> failureCodes,
        string? note,
        string? layoutSummary = null)
    {
        var ordered = results
            .OrderBy(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        var sb = new StringBuilder();
        sb.AppendLine("# TopLapRGB KeySlotFinder 扫描结果");
        sb.AppendLine();
        sb.AppendLine($"> 安全说明：{SafetyNotice}");
        sb.AppendLine();
        sb.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- 工具版本：`{env.ToolVersion}`");
        sb.AppendLine($"- 模式：`{scanMode}`");
        sb.AppendLine($"- DMI 主板：`{context.DmiBoard ?? "unknown"}`");
        sb.AppendLine($"- 系统型号：`{context.SystemModel ?? "unknown"}`");
        sb.AppendLine($"- BIOS 版本：`{context.BiosVersion ?? "unknown"}`");
        sb.AppendLine($"- HID 参数：`VID:PID={device.VendorId:X4}:{device.ProductId:X4}`, `usage_page=0x{device.UsagePage:X4}`, `interface_number={device.InterfaceNumber}`");
        sb.AppendLine($"- FW 版本：`0x{firmwareVersion:X2}`");
        sb.AppendLine($"- devices.json：{(env.DevicesJsonExists ? $"存在（{env.DevicesJsonCount?.ToString() ?? "?"} 条）" : "未找到")}");
        sb.AppendLine($"- 布局文件：{(env.LayoutSummaries.Count == 0 ? "（未检测到）" : string.Join("、", env.LayoutSummaries))}");
        if (!string.IsNullOrWhiteSpace(layoutSummary))
            sb.AppendLine($"- 探测布局：`{layoutSummary}`");
        sb.AppendLine($"- 退场全黑帧状态：`{exitBlackoutStatus}`");
        sb.AppendLine($"- 交还固件状态：`{(handBackSucceeded ? "ok" : "handback_fail")}`");
        sb.AppendLine($"- 失败码：`{(failureCodes.Count == 0 ? "none" : string.Join(", ", failureCodes.Distinct(StringComparer.OrdinalIgnoreCase)))}`");
        sb.AppendLine($"- 待测槽位数：{totalSlots}");
        sb.AppendLine($"- 已记录键数：{ordered.Count}");
        sb.AppendLine($"- 可选备注：{(string.IsNullOrWhiteSpace(note) ? "（无）" : note)}");
        sb.AppendLine();

        if (verifyResults.Count > 0)
        {
            sb.AppendLine("## 验证结果");
            sb.AppendLine();
            sb.AppendLine("| 目标 | offset | 判定 | 备注 |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var v in verifyResults)
                sb.AppendLine($"| `{v.Target}` | {(v.Offset?.ToString() ?? "-")} | `{v.Verdict}` | {v.Note ?? ""} |");
            sb.AppendLine();
        }

        sb.AppendLine("## 一致性汇总");
        sb.AppendLine();
        if (consistencyIssues.Count == 0)
        {
            sb.AppendLine("未发现键名/槽位重复或与参考表冲突。");
        }
        else
        {
            foreach (var issue in consistencyIssues)
                sb.AppendLine($"- `[{issue.Kind}]` {issue.Detail}");
        }
        sb.AppendLine();

        sb.AppendLine("## 键值对");
        sb.AppendLine();
        sb.AppendLine("```text");
        if (ordered.Count == 0)
            sb.AppendLine("(未记录任何键位)");
        else
        {
            foreach (var (key, offset) in ordered)
                sb.AppendLine($"{key} = {offset}");
        }
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("## JSON");
        sb.AppendLine();
        sb.AppendLine("```json");
        sb.AppendLine(JsonSerializer.Serialize(ordered, JsonOptions).Replace("\r\n", "\n"));
        sb.AppendLine("```");
        return sb.ToString().Replace("\r\n", "\n");
    }

    private static void SaveReport(string fileName, string content)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string[] candidateDirs = string.IsNullOrWhiteSpace(desktop)
            ? [AppContext.BaseDirectory]
            : [desktop, AppContext.BaseDirectory];

        foreach (string dir in candidateDirs)
        {
            try
            {
                string fullPath = Path.Combine(dir, fileName);
                File.WriteAllText(fullPath, content, Utf8NoBom);
                Console.WriteLine($"[已保存] 结果文件（同机重跑将覆盖）：{fullPath}");
                return;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[警告] 写入目录 {dir} 失败：{ex.Message}");
            }
        }

        Console.WriteLine("[错误] 无法写入桌面或程序目录，请手动复制上方输出。");
    }

    private static void TryCopyToClipboard(string text)
    {
        if (Win32Clipboard.TrySetText(text, out string status))
            Console.WriteLine($"[剪贴板] {status}");
        else
            Console.WriteLine($"[剪贴板] 复制未成功（不影响结果文件）：{status}");
    }

    private static void TrySetUtf8Console()
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
        }
        catch { }
    }

    private static void WaitForExit()
    {
        Console.WriteLine();
        Console.Write("按任意键退出…");
        try
        {
            Console.ReadKey(intercept: true);
            Console.WriteLine();
        }
        catch (InvalidOperationException) { }
    }

    private static class Win32Clipboard
    {
        private const uint CfUnicodeText = 13;
        private const uint GmemMoveable = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        public static bool TrySetText(string text, out string message)
        {
            string normalized = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            bool opened = false;
            IntPtr hGlobal = IntPtr.Zero;
            bool transferred = false;

            try
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    message = $"OpenClipboard 失败（Win32 {Marshal.GetLastWin32Error()}）";
                    return false;
                }
                opened = true;

                if (!EmptyClipboard())
                {
                    message = $"EmptyClipboard 失败（Win32 {Marshal.GetLastWin32Error()}）";
                    return false;
                }

                byte[] bytes = Encoding.Unicode.GetBytes(normalized + "\0");
                hGlobal = GlobalAlloc(GmemMoveable, (UIntPtr)bytes.Length);
                if (hGlobal == IntPtr.Zero)
                {
                    message = $"GlobalAlloc 失败（Win32 {Marshal.GetLastWin32Error()}）";
                    return false;
                }

                IntPtr locked = GlobalLock(hGlobal);
                if (locked == IntPtr.Zero)
                {
                    message = $"GlobalLock 失败（Win32 {Marshal.GetLastWin32Error()}）";
                    return false;
                }

                try { Marshal.Copy(bytes, 0, locked, bytes.Length); }
                finally { GlobalUnlock(hGlobal); }

                if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
                {
                    message = $"SetClipboardData 失败（Win32 {Marshal.GetLastWin32Error()}）";
                    return false;
                }

                transferred = true;
                message = "结果已复制到剪贴板（Unicode）";
                return true;
            }
            catch (Exception ex)
            {
                message = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
            finally
            {
                if (!transferred && hGlobal != IntPtr.Zero) GlobalFree(hGlobal);
                if (opened) CloseClipboard();
            }
        }
    }
}
