using System.Security.AccessControl;
using System.Security.Principal;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>共享标记/租约目录：建目录时显式授予标准用户写权限；失败按目录/ACL 类错误上报。</summary>
internal static class TongfangSharedDirectory
{
    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TopLapRgb");

    internal static bool TryEnsureExists(string directory, out string? error)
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

    internal static bool GrantsUsersFileWrite(string directory)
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
