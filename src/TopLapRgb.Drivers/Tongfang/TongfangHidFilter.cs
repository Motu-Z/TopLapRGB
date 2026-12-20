using System.Globalization;

namespace TopLapRgb.Drivers.Tongfang;

public static class TongfangHidFilter
{
    /// <summary>HID 接口路径形如 \\?\hid#vid_048d&pid_600b&amp;mi_01#...；无法识别 VID 的路径放行，避免漏掉恢复机会。</summary>
    public static bool Matches(string path)
    {
        const string marker = "vid_";
        int index = 0;
        while ((index = path.IndexOf(marker, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int valueStart = index + marker.Length;
            bool boundaryBefore = index == 0 || path[index - 1] is '#' or '&' or '\\' or '/';
            bool boundaryAfter = valueStart + 4 == path.Length || (valueStart + 4 < path.Length && path[valueStart + 4] is '&' or '#' or '\\');
            if (boundaryBefore && boundaryAfter
                && ushort.TryParse(path.AsSpan(valueStart, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort vendorId))
                return vendorId == TongfangIds.VendorId;
            index = valueStart;
        }
        return true;
    }
}
