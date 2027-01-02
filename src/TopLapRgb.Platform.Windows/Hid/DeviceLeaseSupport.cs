using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows.Hid;

/// <summary>共享标记/租约目录：建目录时显式授予标准用户写权限；失败按目录/ACL 类错误上报。</summary>
public static class HidLeaseSharedDirectory
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TopLapRgb");

    public static bool TryEnsureExists(string directory, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (UnauthorizedAccessException ex)
        {
            error = "无法创建共享目录（权限/ACL 拒绝）：" + ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            error = "无法创建共享目录：" + ex.Message;
            return false;
        }
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            if (GrantsUsersFileWrite(directory)) return true;
            ApplyUsersModify(directory);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // 旧版提权宿主建的目录标准用户改不了 ACL；是否可写由后续打开文件失败时区分。
            return true;
        }
        catch (Exception ex) when (ex is IOException or SystemException)
        {
            error = "无法配置共享目录 ACL：" + ex.Message;
            return false;
        }
    }

    public static bool GrantsUsersFileWrite(string directory)
    {
        var security = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Access);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            if (!users.Equals(rule.IdentityReference)) continue;
            if ((rule.FileSystemRights & FileSystemRights.Modify) != FileSystemRights.Modify) continue;
            if ((rule.InheritanceFlags & InheritanceFlags.ContainerInherit) == 0) continue;
            if ((rule.InheritanceFlags & InheritanceFlags.ObjectInherit) == 0) continue;
            return true;
        }
        return false;
    }

    private static void ApplyUsersModify(string directory)
    {
        var info = new DirectoryInfo(directory);
        DirectorySecurity security = info.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        info.SetAccessControl(security);
    }
}

/// <summary>跨进程、跨完整性级别的设备独占租约：共享目录锁文件为主，命名互斥体兼容旧版宿主。</summary>
public sealed class HidDeviceLease : IDisposable
{
    private Mutex? _mutex;
    private FileStream? _file;

    private HidDeviceLease(Mutex? mutex, FileStream file)
    {
        _mutex = mutex;
        _file = file;
    }

    public static bool TryAcquire(string name, TimeSpan wait, string busyMessage, string deniedMessage, out HidDeviceLease? lease, out string message) =>
        TryAcquire(name, wait, null, busyMessage, deniedMessage, out lease, out message);

    public static bool TryAcquire(string name, TimeSpan wait, string? directoryOverride, string busyMessage, string deniedMessage, out HidDeviceLease? lease, out string message)
    {
        lease = null;
        message = "";
        DateTime deadline = DateTime.UtcNow + (wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
        while (true)
        {
            if (TryAcquireFile(name, directoryOverride, out FileStream? file, out string? fileError))
            {
                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
                if (TryAcquireMutex(name, remaining, deniedMessage, out Mutex? mutex, out string? mutexMessage))
                {
                    lease = new HidDeviceLease(mutex, file!);
                    return true;
                }
                file!.Dispose();
                if (mutexMessage != null)
                {
                    message = mutexMessage;
                    return false;
                }
            }
            else if (fileError != null)
            {
                message = fileError;
                return false;
            }
            if (DateTime.UtcNow >= deadline)
            {
                message = busyMessage;
                return false;
            }
            Thread.Sleep(20);
        }
    }

    private static bool TryAcquireFile(string name, string? directoryOverride, out FileStream? file, out string? error)
    {
        file = null;
        error = null;
        string dir = directoryOverride ?? HidLeaseSharedDirectory.DefaultDirectory;
        if (!HidLeaseSharedDirectory.TryEnsureExists(dir, out string? dirError))
        {
            error = "设备互斥共享目录不可用（权限/ACL 问题）：" + dirError;
            return false;
        }
        try
        {
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];
            // 不删除锁文件：句柄随进程退出由 OS 释放，残留的 0 字节文件属正常。
            file = new FileStream(Path.Combine(dir, "lease-" + key + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException or DirectoryNotFoundException)
        {
            error = "无法建立设备互斥锁（共享目录权限/ACL 拒绝）：" + ex.Message;
            return false;
        }
    }

    private static bool TryAcquireMutex(string name, TimeSpan wait, string deniedMessage, out Mutex? mutex, out string? error)
    {
        mutex = null;
        error = null;
        string full = "Global\\" + name;
        Mutex? candidate = null;
        try
        {
            candidate = new Mutex(false, full);
        }
        catch (UnauthorizedAccessException)
        {
            try
            {
                if (!Mutex.TryOpenExisting(full, out candidate)) return true;
            }
            catch (UnauthorizedAccessException)
            {
                error = deniedMessage;
                return false;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or IOException)
        {
            return true;
        }
        if (candidate == null) return true;
        try
        {
            if (candidate.WaitOne(wait < TimeSpan.Zero ? TimeSpan.Zero : wait))
            {
                mutex = candidate;
                return true;
            }
            return false;
        }
        catch (AbandonedMutexException)
        {
            // 上一持有者异常退出：互斥体已归我们所有，直接复用。
            mutex = candidate;
            return true;
        }
        finally
        {
            if (mutex != candidate) candidate.Dispose();
        }
    }

    public void Dispose()
    {
        try { _mutex?.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex?.Dispose();
        _mutex = null;
        _file?.Dispose();
        _file = null;
    }
}

/// <summary>厂商无关的规范设备键：hid:VID:PID:UsagePage:Interface，十六进制大写、接口号为十进制。</summary>
public static class HidDeviceKeyFormat
{
    public static string Format(ushort vendorId, ushort productId, ushort usagePage, int interfaceNumber) =>
        $"hid:{vendorId:X4}:{productId:X4}:{usagePage:X4}:{interfaceNumber}";

    public static bool TryParse(string? value, out ushort vendorId, out ushort productId, out ushort usagePage, out int interfaceNumber)
    {
        vendorId = 0;
        productId = 0;
        usagePage = 0;
        interfaceNumber = -1;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string[] parts = value.Split(':');
        if (parts.Length != 5 || !string.Equals(parts[0], "hid", StringComparison.OrdinalIgnoreCase)) return false;
        if (!ushort.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vendorId)) return false;
        if (!ushort.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out productId)) return false;
        if (!ushort.TryParse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out usagePage)) return false;
        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out interfaceNumber) || interfaceNumber < 0) return false;
        return string.Equals(Format(vendorId, productId, usagePage, interfaceNumber), value, StringComparison.Ordinal);
    }
}

/// <summary>按厂商 VID 白名单申请跨进程 HID 设备租约；租约名由规范 DeviceKey 哈希派生，不同设备互不阻塞。</summary>
public sealed class HidDeviceLeaseProvider : IDeviceLeaseProvider
{
    private const string DefaultLeasePrefix = "TopLapRgb.Device";
    private const string BusyMessage = "另一个 TopLapRGB 实例正在使用该设备，已跳过挂载";
    private const string DeniedMessage = "另一个高权限进程正在使用该设备，已跳过挂载";

    private readonly string _leasePrefix;
    private readonly IReadOnlySet<ushort> _vendorIds;
    private readonly string? _directoryOverride;

    public HidDeviceLeaseProvider(params ushort[] vendorIds) : this(DefaultLeasePrefix, vendorIds) { }

    internal HidDeviceLeaseProvider(string leasePrefix, ushort[] vendorIds, string? directoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(leasePrefix)) throw new ArgumentException("leasePrefix 不能为空", nameof(leasePrefix));
        if (vendorIds == null || vendorIds.Length == 0) throw new ArgumentException("vendorIds 不能为空", nameof(vendorIds));
        _leasePrefix = leasePrefix;
        _vendorIds = new HashSet<ushort>(vendorIds);
        _directoryOverride = directoryOverride;
    }

    public DeviceLeaseAcquireResult TryAcquire(DeviceKey key, TimeSpan wait)
    {
        if (!HidDeviceKeyFormat.TryParse(key.Value, out ushort vendorId, out _, out _, out _) || !_vendorIds.Contains(vendorId))
            return new DeviceLeaseAcquireResult(false, null,
                $"不支持的设备键：{key.Value}（仅支持白名单厂商的规范 HID 设备键）");
        if (!HidDeviceLease.TryAcquire(LeaseName(key), wait, _directoryOverride, BusyMessage, DeniedMessage, out var inner, out string message) || inner == null)
            return new DeviceLeaseAcquireResult(false, null, string.IsNullOrEmpty(message) ? "设备租约获取失败" : message);
        return new DeviceLeaseAcquireResult(true, new HidLease(key, inner), "");
    }

    private string LeaseName(DeviceKey key) => _leasePrefix + "." + LeaseHash(key.Value);

    private static string LeaseHash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    private sealed class HidLease : IDeviceLease
    {
        private HidDeviceLease? _inner;

        public HidLease(DeviceKey key, HidDeviceLease inner)
        {
            Key = key;
            _inner = inner;
        }

        public DeviceKey Key { get; }

        public bool IsHeld => Volatile.Read(ref _inner) != null;

        public void Dispose() => Interlocked.Exchange(ref _inner, null)?.Dispose();
    }
}
