using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>帧级音频缓存：同一帧内多设备共享一次频谱读取。</summary>
internal sealed class FrameCachedAudioSource : IAudioSpectrumSource, IFrameVersionSource
{
    private readonly IAudioSpectrumSource _inner;
    private readonly float[] _cache;
    private bool _cached;

    public FrameCachedAudioSource(IAudioSpectrumSource inner)
    {
        _inner = inner;
        _cache = new float[Math.Max(0, inner.BandCount)];
    }

    public int BandCount => _inner.BandCount;
    public bool HasVersion => _inner is IFrameVersionSource { HasVersion: true };
    public long Version => _inner is IFrameVersionSource { HasVersion: true } versioned ? versioned.Version : -1;

    public void BeginFrame() => _cached = false;

    public void ReadSpectrum(Span<float> bands)
    {
        if (bands.Length == 0) return;
        if (!_cached)
        {
            if (_cache.Length > 0) _inner.ReadSpectrum(_cache);
            _cached = true;
        }
        int count = Math.Min(bands.Length, _cache.Length);
        _cache.AsSpan(0, count).CopyTo(bands);
        if (bands.Length > count) bands[count..].Clear();
    }
}

/// <summary>帧级屏幕缓存：同一帧内多设备共享一次采样结果。</summary>
internal sealed class FrameCachedScreenSource : IScreenSampleSource, IScreenBackendInfo, IFrameVersionSource, IFramePollSource
{
    private readonly IScreenSampleSource _inner;
    private readonly RgbColor[] _cache;
    private bool _cached;

    public FrameCachedScreenSource(IScreenSampleSource inner)
    {
        _inner = inner;
        _cache = new RgbColor[Math.Max(0, inner.Columns * inner.Rows)];
    }

    public int Columns => _inner.Columns;
    public int Rows => _inner.Rows;
    public string Backend => _inner is IScreenBackendInfo info ? info.Backend : "DXGI";
    public bool HasVersion => _inner is IFrameVersionSource { HasVersion: true };
    public long Version => _inner is IFrameVersionSource { HasVersion: true } versioned ? versioned.Version : -1;
    public bool IsBackendAvailable(string backend) => _inner is IScreenBackendInfo info && info.IsBackendAvailable(backend);
    public string? BackendUnavailableReason(string backend) => _inner is IScreenBackendInfo info ? info.BackendUnavailableReason(backend) : null;

    public void BeginFrame() => _cached = false;

    public void Poll()
    {
        if (_inner is IFramePollSource poll) poll.Poll();
    }

    public void Sample(Span<RgbColor> grid)
    {
        if (grid.Length == 0) return;
        if (!_cached)
        {
            if (_cache.Length > 0) _inner.Sample(_cache);
            _cached = true;
        }
        int count = Math.Min(grid.Length, _cache.Length);
        _cache.AsSpan(0, count).CopyTo(grid);
        if (grid.Length > count) grid[count..].Clear();
    }
}
