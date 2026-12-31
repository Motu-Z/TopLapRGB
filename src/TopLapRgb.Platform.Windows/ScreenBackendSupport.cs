namespace TopLapRgb.Platform.Windows;

/// <summary>WGC 需要 WinRT 投影，当前 NativeAOT 构建未引入；保留通道偏好并安全回退。</summary>
public static class ScreenBackendSupport
{
    public const bool WgcAvailable = false;
    public const string WgcUnavailableReason = "NativeAOT 构建未引入 Windows Runtime 投影";
}
