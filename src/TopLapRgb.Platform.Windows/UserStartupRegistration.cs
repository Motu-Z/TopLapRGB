using Microsoft.Win32;

namespace TopLapRgb.Platform.Windows;

/// <summary>当前用户登录自启动（HKCU Run 项），无需管理员权限；仅当注册命令与当前程序一致时视为已启用。</summary>
public sealed class UserStartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DefaultValueName = "TopLapRgb";

    private readonly string _valueName;
    private readonly string _command;

    public UserStartupRegistration(string executablePath, string arguments = "", string valueName = DefaultValueName)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("缺少可执行文件路径", nameof(executablePath));
        _valueName = valueName;
        _command = BuildCommand(executablePath, arguments);
    }

    public string Command => _command;

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return string.Equals(key?.GetValue(_valueName) as string, _command, StringComparison.Ordinal);
    }

    public bool Enable()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (key == null) return false;
        key.SetValue(_valueName, _command, RegistryValueKind.String);
        return IsEnabled();
    }

    public bool Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(_valueName, throwOnMissingValue: false);
        return !IsEnabled();
    }

    internal static string BuildCommand(string executablePath, string arguments)
    {
        string path = Path.GetFullPath(executablePath.Trim().Trim('"'));
        string command = "\"" + path + "\"";
        string args = (arguments ?? "").Trim();
        return args.Length == 0 ? command : command + " " + args;
    }
}
