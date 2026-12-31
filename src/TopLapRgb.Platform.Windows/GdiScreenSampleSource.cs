using System.Runtime.InteropServices;
using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

/// <summary>按需 GDI 屏幕取色：96×54 缩略抓屏，按网格区域均值填充，无后台线程。</summary>
public sealed class GdiScreenSampleSource : IScreenSampleSource, IScreenTargetControl, IFrameVersionSource, IFramePollSource, IDisposable
{
    private const int ThumbnailWidth = 96;
    private const int ThumbnailHeight = 54;
    private const int MinCaptureIntervalMs = 100;
    private const int SrcCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;
    private const int Halftone = 4;

    private readonly object _sync = new();
    private readonly RgbColor[] _grid;
    private readonly RgbColor[] _published;
    private readonly Action<string>? _log;
    private ScreenSettings _target;
    private volatile bool _hasFirstFrame;
    private IntPtr _screen;
    private IntPtr _memory;
    private IntPtr _bitmap;
    private IntPtr _oldBitmap;
    private IntPtr _pixels;
    private long _lastCaptureTicks;
    private long _version;
    private bool _hasCapture;
    private bool _targetLost;
    private bool _disposed;

    public int Columns { get; }
    public int Rows { get; }
    public bool HasFirstFrame => _hasFirstFrame;
    public long Version => Volatile.Read(ref _version);
    public bool HasVersion => true;

    private GdiScreenSampleSource(int columns, int rows, Action<string>? log, ScreenSettings? target)
    {
        Columns = columns;
        Rows = rows;
        _log = log;
        _grid = new RgbColor[columns * rows];
        _published = new RgbColor[columns * rows];
        _target = CloneTarget(target);
    }

    public void SetTarget(ScreenSettings settings)
    {
        var next = CloneTarget(settings);
        lock (_sync)
        {
            if (_disposed || _target.SameTarget(next)) return;
            _target = next;
            _hasCapture = false;
            Interlocked.Increment(ref _version);
        }
    }

    private static ScreenSettings CloneTarget(ScreenSettings? target)
    {
        var copy = (target ?? new ScreenSettings()).Clone();
        copy.Normalize();
        return copy;
    }

    public static bool Probe(out string? error)
    {
        error = null;
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
        {
            error = "GetDC 失败";
            return false;
        }
        ReleaseDC(IntPtr.Zero, screen);
        return true;
    }

    public static bool TryCreate(out GdiScreenSampleSource? source, out string? error, int columns = 9, int rows = 4, Action<string>? log = null, ScreenSettings? target = null)
    {
        source = null;
        error = null;
        if (columns <= 0 || rows <= 0)
        {
            error = "网格尺寸无效";
            return false;
        }
        var instance = new GdiScreenSampleSource(columns, rows, log, target);
        if (!instance.Initialize(out error))
        {
            instance.Dispose();
            return false;
        }
        source = instance;
        return true;
    }

    private bool Initialize(out string? error)
    {
        error = null;
        _screen = GetDC(IntPtr.Zero);
        if (_screen == IntPtr.Zero)
        {
            error = "GetDC 失败";
            return false;
        }
        _memory = CreateCompatibleDC(_screen);
        if (_memory == IntPtr.Zero)
        {
            error = "CreateCompatibleDC 失败";
            return false;
        }
        var info = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf<BitmapInfoHeader>(),
                Width = ThumbnailWidth,
                Height = -ThumbnailHeight,
                Planes = 1,
                BitCount = 32,
                Compression = 0,
            },
        };
        _bitmap = CreateDIBSection(_memory, ref info, 0, out _pixels, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero || _pixels == IntPtr.Zero)
        {
            error = "CreateDIBSection 失败";
            return false;
        }
        _oldBitmap = SelectObject(_memory, _bitmap);
        SetStretchBltMode(_memory, Halftone);
        SetBrushOrgEx(_memory, 0, 0, IntPtr.Zero);
        return true;
    }

    public void Poll()
    {
        lock (_sync)
        {
            if (_disposed) return;
            RefreshLocked();
        }
    }

    public void Sample(Span<RgbColor> grid)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                grid.Clear();
                return;
            }
            RefreshLocked();
            int n = Math.Min(grid.Length, _grid.Length);
            _grid.AsSpan(0, n).CopyTo(grid);
            if (grid.Length > n) grid[n..].Clear();
        }
    }

    private void RefreshLocked()
    {
        long now = Environment.TickCount64;
        if (_hasCapture && now - _lastCaptureTicks < MinCaptureIntervalMs) return;
        _lastCaptureTicks = now;
        var display = ScreenTargetResolver.GetVirtualScreenRect();
        var region = ScreenTargetResolver.Resolve(_target, display, out ScreenTargetFailure failure);
        if (failure == ScreenTargetFailure.None && StretchRegionLocked(region))
        {
            _hasCapture = true;
            ClearTargetLost();
            SampleGridLocked();
            if (!_hasFirstFrame)
            {
                _hasFirstFrame = true;
                int avg = ComputeAverageBrightness(_grid);
                Report($"屏幕取色后端已启用：GDI（首帧均亮 {avg}）");
            }
        }
        else if (failure != ScreenTargetFailure.None)
        {
            HandleTargetLost(failure);
            FillBlackLocked();
        }
    }

    private bool StretchRegionLocked(ScreenRect region)
    {
        if (_pixels == IntPtr.Zero || _screen == IntPtr.Zero || _memory == IntPtr.Zero) return false;
        if (region.IsEmpty) return false;
        return StretchBlt(_memory, 0, 0, ThumbnailWidth, ThumbnailHeight, _screen,
            region.X, region.Y, region.Width, region.Height, SrcCopy | CaptureBlt);
    }

    private void HandleTargetLost(ScreenTargetFailure failure)
    {
        if (_targetLost) return;
        _targetLost = true;
        string message = failure switch
        {
            ScreenTargetFailure.WindowMinimized => "屏幕同步目标窗口已最小化，已淡出至黑色",
            ScreenTargetFailure.WindowNotFound => "屏幕同步目标窗口已关闭或不可见，已淡出至黑色",
            _ => "屏幕同步目标区域不在可见桌面内，已淡出至黑色",
        };
        Report(message);
    }

    private void ClearTargetLost()
    {
        if (!_targetLost) return;
        _targetLost = false;
        Report("屏幕同步目标已恢复");
    }

    private void Report(string message)
    {
        if (_log != null) _log(message);
        else Console.WriteLine(message);
    }

    private void FillBlackLocked()
    {
        _grid.AsSpan().Fill(new RgbColor(0, 0, 0, 255));
        PublishGridLocked();
    }

    private void PublishGridLocked()
    {
        if (_grid.AsSpan().SequenceEqual(_published)) return;
        _grid.AsSpan().CopyTo(_published);
        Interlocked.Increment(ref _version);
    }

    private unsafe void SampleGridLocked()
    {
        byte* pixels = (byte*)_pixels;
        for (int r = 0; r < Rows; r++)
        {
            int y0 = r * ThumbnailHeight / Rows;
            int y1 = Math.Min(ThumbnailHeight, Math.Max(y0 + 1, (r + 1) * ThumbnailHeight / Rows));
            for (int c = 0; c < Columns; c++)
            {
                int x0 = c * ThumbnailWidth / Columns;
                int x1 = Math.Min(ThumbnailWidth, Math.Max(x0 + 1, (c + 1) * ThumbnailWidth / Columns));
                int sumR = 0, sumG = 0, sumB = 0, count = 0;
                for (int y = y0; y < y1; y++)
                {
                    byte* row = pixels + (long)y * ThumbnailWidth * 4;
                    for (int x = x0; x < x1; x++)
                    {
                        byte* px = row + x * 4;
                        sumB += px[0];
                        sumG += px[1];
                        sumR += px[2];
                        count++;
                    }
                }
                _grid[r * Columns + c] = count > 0
                    ? new RgbColor((byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count), 255)
                    : new RgbColor(0, 0, 0, 255);
            }
        }
        PublishGridLocked();
    }

    private static int ComputeAverageBrightness(RgbColor[] grid)
    {
        if (grid.Length == 0) return 0;
        long sum = 0;
        for (int i = 0; i < grid.Length; i++)
            sum += (grid[i].R + grid[i].G + grid[i].B) / 3;
        return (int)(sum / grid.Length);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_bitmap != IntPtr.Zero)
            {
                if (_oldBitmap != IntPtr.Zero && _memory != IntPtr.Zero) SelectObject(_memory, _oldBitmap);
                DeleteObject(_bitmap);
                _bitmap = IntPtr.Zero;
                _oldBitmap = IntPtr.Zero;
            }
            if (_memory != IntPtr.Zero)
            {
                DeleteDC(_memory);
                _memory = IntPtr.Zero;
            }
            if (_screen != IntPtr.Zero)
            {
                ReleaseDC(IntPtr.Zero, _screen);
                _screen = IntPtr.Zero;
            }
            _pixels = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        internal int Size;
        internal int Width;
        internal int Height;
        internal short Planes;
        internal short BitCount;
        internal int Compression;
        internal int SizeImage;
        internal int XPelsPerMeter;
        internal int YPelsPerMeter;
        internal int ClrUsed;
        internal int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal BitmapInfoHeader Header;
        internal int Colors;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo info, int usage,
        out IntPtr bits, IntPtr section, int offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr point);

    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(IntPtr dst, int xDest, int yDest, int width, int height,
        IntPtr src, int xSrc, int ySrc, int srcWidth, int srcHeight, int rop);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int index);
}
