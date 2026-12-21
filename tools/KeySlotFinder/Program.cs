using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Drivers.Tongfang.Hid;

namespace KeySlotFinder;

internal static class Program
{
    /// <summary>
    /// 与 TongfangKeyMap.SetKey 中硬编码的镜像槽位保持一致（Enter→345，ShiftL→29）。
    /// 本工具不修改 src/，因此在此显式排除以避免重复测试已知镜像位。
    /// </summary>
    private static readonly int[] KnownMirrorOffsets = [29, 345];

    private const int SlotStride = 4;
    private const int FirstSlotOffset = 1;
    private const byte TestRed = 255;
    private const byte TestGreen = 0;
    private const byte TestBlue = 0;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static int Main()
    {
        TrySetUtf8Console();

        Console.WriteLine("==========================================");
        Console.WriteLine(" TopLapRGB 未知键位槽位探测工具 KeySlotFinder");
        Console.WriteLine("==========================================");
        Console.WriteLine("本工具会逐个点亮尚未映射的 HID 槽位（纯红），供记录缺失键位的 hid_offset。");
        Console.WriteLine();
        Console.Write("请先退出 TopLapRGB 及官方控灯软件，按回车开始…");
        Console.ReadLine();
        Console.WriteLine();

        try
        {
            return Run();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[错误] 运行期间发生未处理异常：{ex.GetType().Name}: {ex.Message}");
            WaitForExit();
            return 1;
        }
    }

    private static int Run()
    {
        IReadOnlyList<HidDeviceDescriptor> allTongfang = HidEnumerator.Enumerate(TongfangIds.VendorId);
        if (allTongfang.Count == 0)
        {
            Console.WriteLine("[错误] 未检测到任何同方 ITE (VID=048D) HID 设备。");
            Console.WriteLine("请确认：1) 以管理员身份运行；2) 笔记本支持同方 ITE 逐键 RGB。");
            WaitForExit();
            return 1;
        }

        // 严格只保留 usage_page == 0xFF03 的逐键键盘候选口，跳过 048D:CE00 (0xFF12) 等非 FF03 设备
        TongfangChannels inspected = TongfangChannelInspector.Inspect(allTongfang);
        var perKeyFf03 = new List<HidDeviceDescriptor>();
        foreach (HidDeviceDescriptor dev in inspected.PerKeyCandidates)
        {
            if (dev.UsagePage == TongfangIds.PerKeyUsagePage)
            {
                perKeyFf03.Add(dev);
            }
            else
            {
                Console.WriteLine($"[跳过] 非 FF03 候选口：{dev}");
            }
        }

        foreach (HidDeviceDescriptor dev in allTongfang)
        {
            if (dev.UsagePage != TongfangIds.PerKeyUsagePage)
            {
                Console.WriteLine($"[跳过] 非逐键 FF03 设备：{dev}");
            }
        }

        if (perKeyFf03.Count == 0)
        {
            Console.WriteLine();
            Console.WriteLine("[错误] 未找到 usage_page=FF03 的同方逐键键盘 HID 接口。");
            Console.WriteLine("（已按要求跳过 PID=CE00 / usage_page=FF12 等辅助灯带或四分区设备）");
            WaitForExit();
            return 1;
        }

        // 不传入 AuxiliaryDevices，避免探测时触碰灯带/铰链等无关设备
        var targetChannels = new TongfangChannels(
            perKeyFf03,
            FourZone: false,
            LightbarAux: false,
            HingeAux: false,
            LogoAux: false,
            AuxiliaryDevices: Array.Empty<HidDeviceDescriptor>());

        Console.WriteLine();
        Console.WriteLine($"[连接] 选用逐键 HID 口：{perKeyFf03[0]}");

        using TongfangProbeResult probe = TongfangProbe.Probe(targetChannels);
        if (!probe.Found || probe.Keyboard is null)
        {
            Console.WriteLine($"[错误] 打开或握手同方逐键键盘失败：{probe.Detail}");
            if (!string.IsNullOrWhiteSpace(probe.Failure))
            {
                Console.WriteLine($"       原因：{probe.Failure}");
            }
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
            Console.WriteLine("[错误] 无法进入软件自定义帧模式（可能被官方控灯软件或其它进程占用，或 0x88 回读失败）。");
            Console.WriteLine("请确认已完全退出 TopLapRGB、控制台/控制中心等控灯程序后重试。");
            WaitForExit();
            return 1;
        }

        HashSet<int> knownOffsets = CollectKnownOffsets();
        List<int> unknownSlots = EnumerateUnknownSlots(knownOffsets);

        Console.WriteLine();
        Console.WriteLine($"帧长度：{TongfangIds.FrameSize} 字节（步长 {SlotStride}，共 {TongfangIds.FrameSize / SlotStride} 个槽位）");
        Console.WriteLine($"已知占用槽位：{knownOffsets.Count} 个（TongfangKeyMap 映射 + 镜像位 [{string.Join(", ", KnownMirrorOffsets)}]）");
        Console.WriteLine($"待测未知空槽位：{unknownSlots.Count} 个");
        Console.WriteLine();
        Console.WriteLine("操作说明：观察键盘上是否有按键亮起纯红；有就输入键名回车，没亮直接回车。");
        Console.WriteLine("常用待补键名参考：Insert / ScrLk / Menu / CtrlR");
        Console.WriteLine();

        var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var frame512 = new byte[TongfangIds.FrameSize];
        bool streamHealthy = true;
        bool restored = false;

        try
        {
            int index = 0;
            while (index < unknownSlots.Count)
            {
                int offset = unknownSlots[index];
                Array.Clear(frame512);
                TongfangKeyMap.SetKey(frame512, offset, TestRed, TestGreen, TestBlue);

                if (!keyboard.WriteSoftwareFrame(frame512))
                {
                    Console.WriteLine($"[错误] 写入测试帧失败（offset={offset}），设备通道可能已断开或进入故障状态。");
                    streamHealthy = false;
                    break;
                }

                Console.Write($"[{index + 1}/{unknownSlots.Count}] 当前槽位 offset = {offset} — 有键亮起请输入键名（如 Insert / ScrLk / Menu / CtrlR），没亮直接回车，b 回退，q 提前结束：");
                string? rawInput = Console.ReadLine();
                if (rawInput is null)
                {
                    break;
                }

                string input = rawInput.Trim();
                if (string.Equals(input, "q", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("已提前结束扫描。");
                    break;
                }

                if (string.Equals(input, "b", StringComparison.OrdinalIgnoreCase))
                {
                    if (index > 0)
                    {
                        index--;
                    }
                    else
                    {
                        Console.WriteLine("已经是第一个槽位，无法继续回退。");
                    }
                    continue;
                }

                if (input.Length > 0)
                {
                    // 若当前槽位之前已记录过其它键名（例如回退后修改），先移除旧键名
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
                        Console.WriteLine($"[提示] 槽位 offset={offset} 原记录 \"{previousKeyAtOffset}\" 已替换为 \"{input}\"。");
                    }

                    if (results.TryGetValue(input, out int previousOffset) && previousOffset != offset)
                    {
                        Console.WriteLine($"[提示] 键名 \"{input}\" 已由 offset={previousOffset} 覆盖为 offset={offset}。");
                    }

                    results[input] = offset;
                    Console.WriteLine($"[记录] {input} -> {offset}");
                }

                index++;
            }
        }
        finally
        {
            // 先尽量发送全黑帧，避免退场后卡在单键亮红状态
            if (streamHealthy && keyboard.SoftwareStreaming)
            {
                Array.Clear(frame512);
                keyboard.WriteSoftwareFrame(frame512);
            }

            restored = keyboard.HandBackToFirmware();
            if (!restored)
            {
                restored = keyboard.HandBackBestEffort();
            }
        }

        Console.WriteLine();
        Console.WriteLine(restored
            ? "[恢复] 已将键盘灯效交还给固件。"
            : "[警告] 交还固件失败，请重启键盘灯控或重新打开官方控灯软件恢复。");

        string reportText = BuildReport(perKeyFf03[0], fw, unknownSlots.Count, results);
        Console.WriteLine();
        Console.WriteLine(reportText);

        SaveReport(reportText);
        TryCopyToClipboard(reportText);

        WaitForExit();
        return 0;
    }

    private static HashSet<int> CollectKnownOffsets()
    {
        var known = new HashSet<int>();
        foreach (string keyId in TongfangKeyMap.KeyIds)
        {
            if (TongfangKeyMap.TryGetOffset(keyId, out int offset))
            {
                known.Add(offset);
            }
        }
        foreach (int mirror in KnownMirrorOffsets)
        {
            known.Add(mirror);
        }
        return known;
    }

    private static List<int> EnumerateUnknownSlots(HashSet<int> knownOffsets)
    {
        var slots = new List<int>();
        for (int offset = FirstSlotOffset; offset + 2 < TongfangIds.FrameSize; offset += SlotStride)
        {
            if (!knownOffsets.Contains(offset))
            {
                slots.Add(offset);
            }
        }
        return slots;
    }

    private static string BuildReport(
        HidDeviceDescriptor device,
        byte firmwareVersion,
        int totalUnknownSlots,
        Dictionary<string, int> results)
    {
        var ordered = results
            .OrderBy(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        var sb = new StringBuilder();
        sb.AppendLine("TopLapRGB KeySlotFinder 扫描结果");
        sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"设备：{device}");
        sb.AppendLine($"固件版本：0x{firmwareVersion:X2}");
        sb.AppendLine($"待测未知槽位总数：{totalUnknownSlots}");
        sb.AppendLine($"本次记录键数：{ordered.Count}");
        sb.AppendLine();
        sb.AppendLine("[键值对]");
        if (ordered.Count == 0)
        {
            sb.AppendLine("(未记录任何键位)");
        }
        else
        {
            foreach (var (key, offset) in ordered)
            {
                sb.AppendLine($"{key} = {offset}");
            }
        }
        sb.AppendLine();
        sb.AppendLine("[JSON]");
        sb.AppendLine(JsonSerializer.Serialize(ordered, JsonOptions).Replace("\r\n", "\n"));
        return sb.ToString().Replace("\r\n", "\n");
    }

    private static void SaveReport(string content)
    {
        string fileName = $"TopLapRgb-KeySlots-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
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
                Console.WriteLine($"[已保存] 结果文件：{fullPath}");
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
        {
            Console.WriteLine($"[剪贴板] {status}");
        }
        else
        {
            Console.WriteLine($"[剪贴板] 复制未成功（不影响结果文件）：{status}");
        }
    }

    private static void TrySetUtf8Console()
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
        }
        catch
        {
            // 部分宿主环境可能不支持修改控制台编码，忽略即可
        }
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
        catch (InvalidOperationException)
        {
            // 输入被重定向时跳过按键等待
        }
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

                try
                {
                    Marshal.Copy(bytes, 0, locked, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
                {
                    message = $"SetClipboardData 失败（Win32 {Marshal.GetLastWin32Error()}）";
                    return false;
                }

                // 成功后内存所有权移交系统剪贴板，不可再调用 GlobalFree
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
                if (!transferred && hGlobal != IntPtr.Zero)
                {
                    GlobalFree(hGlobal);
                }
                if (opened)
                {
                    CloseClipboard();
                }
            }
        }
    }
}
