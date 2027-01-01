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

/// <summary>只读信号原语：指标描述（命名空间固定为 source.name）。</summary>
public readonly record struct MetricDescriptor(
    string Id, string Source, string Group, string Label, string Unit, double Min, double Max);

/// <summary>指标样本；State 描述离散状态（如电源 ac/dc/charging），无则为 null。</summary>
public readonly record struct MetricSample(string Id, double Value, string? State = null);

/// <summary>离散事件：由宿主通过 EmitEvent 注入，单向只读。</summary>
public readonly record struct SignalEvent(string Id, string? Value, double Timestamp);

public readonly record struct SignalEventDescriptor(string Id, string Source, string Group, string Label);

public static class SignalNamespaces
{
    /// <summary>强制 `&lt;source&gt;.&lt;name&gt;`：两段及以上，段内仅小写字母、数字、下划线与点。</summary>
    public static bool IsValidId(string? id, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string[] parts = id.Split('.');
        if (parts.Length < 2) return false;
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length == 0) return false;
            foreach (char ch in part)
                if (!(char.IsAsciiLetterOrDigit(ch) || ch == '_')) return false;
        }
        return source == null || string.Equals(parts[0], source, StringComparison.OrdinalIgnoreCase);
    }

    public static string? SourceOf(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : id.Split('.')[0];
}

/// <summary>只读信号读取口：灯效只能看到宿主按需刷新后的样本。</summary>
public interface ISignalReader
{
    MetricSample? Current(string metricId);
}

/// <summary>信号源：注册可用指标/事件并支持按指标 id 读取。</summary>
public interface ISignalSource
{
    IReadOnlyList<MetricDescriptor> Metrics { get; }
    IReadOnlyList<SignalEventDescriptor> Events { get; }
    bool TryRead(string metricId, out MetricSample sample);
}

public interface ITelemetryProvider
{
    TelemetrySnapshot? Current { get; }
}
