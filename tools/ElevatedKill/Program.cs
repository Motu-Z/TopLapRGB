// 仅用于终止本项目的提权测试实例（MROToolkit / TopLapRGB.Playground）。
using System.Diagnostics;
using System.Globalization;

class Program
{
    private static readonly string[] AllowedProcessNames = ["MROToolkit", "TopLapRGB.Playground"];

    static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("未提供 PID。用法: ElevatedKill <pid> [pid ...]（仅允许 MROToolkit / TopLapRGB.Playground）");
            return 0;
        }
        foreach (string raw in args)
        {
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
            {
                Console.WriteLine($"fail {raw}: 非法的 PID");
                continue;
            }
            if (pid == Environment.ProcessId)
            {
                Console.WriteLine($"fail {raw}: 拒绝终止自身进程");
                continue;
            }
            try
            {
                using var process = Process.GetProcessById(pid);
                if (!IsAllowedTarget(process.ProcessName))
                {
                    Console.WriteLine($"fail {raw}: 拒绝终止非白名单进程 {process.ProcessName}");
                    continue;
                }
                process.Kill(true);
                Console.WriteLine($"killed {pid} ({process.ProcessName})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"fail {raw}: {ex.Message}");
            }
        }
        return 0;
    }

    private static bool IsAllowedTarget(string name)
    {
        foreach (string allowed in AllowedProcessNames)
        {
            if (string.Equals(name, allowed, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
