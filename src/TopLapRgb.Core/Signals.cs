namespace TopLapRgb.Core;

public enum PowerMode
{
    Silent,
    Balanced,
    Performance,
    Turbo,
}

public interface IAudioSpectrumSource
{
    int BandCount { get; }
    void ReadSpectrum(Span<float> bands);
}

public interface IAudioCaptureControl
{
    bool IsRecording { get; }
    void StartRecording();
    void StopRecording();
}

public interface IScreenCaptureControl
{
    bool IsSampling { get; }
    void StartSampling();
    void StopSampling();
}

public interface IScreenSampleSource
{
    int Columns { get; }
    int Rows { get; }
    void Sample(Span<RgbColor> grid);
}

/// <summary>屏幕采样实际/首选后端名，供状态能力上报（"DXGI" / "GDI" / "WGC"）。</summary>
public interface IScreenBackendInfo
{
    string Backend { get; }
    bool IsBackendAvailable(string backend) => true;
    string? BackendUnavailableReason(string backend) => null;
}

/// <summary>屏幕采样通道偏好控制（"Auto" / "WGC" / "DXGI" / "GDI"）。</summary>
public interface IScreenBackendPreference
{
    void SetBackendPreference(string preference);
}

/// <summary>屏幕采样目标（全屏 / 当前窗口 / 归一化 ROI）。</summary>
public interface IScreenTargetControl
{
    void SetTarget(ScreenSettings settings);
}

/// <summary>信号源版本号：仅在内容变化时递增，供灯效在无新数据时跳过逐帧重算。</summary>
public interface IFrameVersionSource
{
    long Version { get; }
    bool HasVersion => true;
}

/// <summary>按需驱动无后台线程的采样源刷新一帧（稳定保持期间由灯效低频轮询调用）。</summary>
public interface IFramePollSource
{
    void Poll();
}

public readonly record struct TelemetrySnapshot(PowerMode PowerMode, float CpuTemperatureC, int BatteryPercent, PowerEnv PowerEnv, bool CapsLock);

public interface ITelemetryProvider
{
    TelemetrySnapshot? Current { get; }
}
