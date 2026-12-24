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

/// <summary>屏幕采样实际/首选后端名，供状态能力上报（"DXGI" / "GDI"）。</summary>
public interface IScreenBackendInfo
{
    string Backend { get; }
}

/// <summary>屏幕采样通道偏好控制（"Auto" / "DXGI" / "GDI"）。</summary>
public interface IScreenBackendPreference
{
    void SetBackendPreference(string preference);
}

public readonly record struct TelemetrySnapshot(PowerMode PowerMode, float CpuTemperatureC, int BatteryPercent, PowerEnv PowerEnv, bool CapsLock);

public interface ITelemetryProvider
{
    TelemetrySnapshot? Current { get; }
}
