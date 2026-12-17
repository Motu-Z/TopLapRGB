using TopLapRgb.Drivers.Tongfang;

namespace TopLapRgb.Tests;

/// <summary>单测期间把标记目录重定向到临时目录，避免污染 ProgramData\TopLapRgb 生产标记。</summary>
internal sealed class TempMarkerScope : IDisposable
{
    private readonly string? _previous;

    public TempMarkerScope()
    {
        StoreDirectory = Path.Combine(Path.GetTempPath(), "toplaprgb-marker-" + Guid.NewGuid().ToString("N"));
        _previous = TongfangModeMarker.DirectoryOverride;
        TongfangModeMarker.DirectoryOverride = StoreDirectory;
    }

    public string StoreDirectory { get; }

    public static string ProductionMarkerPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TopLapRgb", TongfangModeMarker.FileName);

    public void Dispose()
    {
        TongfangModeMarker.DirectoryOverride = _previous;
        try { if (Directory.Exists(StoreDirectory)) Directory.Delete(StoreDirectory, recursive: true); } catch { }
    }
}
