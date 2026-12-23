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

public readonly record struct TelemetrySnapshot(PowerMode PowerMode, float CpuTemperatureC, int BatteryPercent, PowerEnv PowerEnv, bool CapsLock);

public interface ITelemetryProvider
{
    TelemetrySnapshot? Current { get; }
}
