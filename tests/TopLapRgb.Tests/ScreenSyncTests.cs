using TopLapRgb.Core;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using Xunit;
using Xunit.Abstractions;

namespace TopLapRgb.Tests;

public class ScreenSyncTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(15).ConfigureAwait(false);
        }
        return condition();
    }

    [Fact]
    public void ScreenRoi_Normalize_ClampsAndFallsBackOnEmpty()
    {
        var clipped = new ScreenRoi { X = 0.8, Y = 0.7, W = 0.5, H = 0.5 }.Normalize();
        Assert.Equal(0.8, clipped.X, 6);
        Assert.Equal(0.7, clipped.Y, 6);
        Assert.Equal(0.2, clipped.W, 6);
        Assert.Equal(0.3, clipped.H, 6);

        var negative = new ScreenRoi { X = -2, Y = -1, W = 3, H = 4 }.Normalize();
        Assert.Equal(0, negative.X, 6);
        Assert.Equal(0, negative.Y, 6);
        Assert.Equal(1, negative.W, 6);
        Assert.Equal(1, negative.H, 6);

        var empty = new ScreenRoi { X = 0.5, Y = 0.5, W = 0, H = 0.2 }.Normalize();
        Assert.Equal(1, empty.W, 6);
        Assert.Equal(1, empty.H, 6);

        var nan = new ScreenRoi { X = double.NaN, Y = double.PositiveInfinity, W = double.NaN, H = 0.5 }.Normalize();
        Assert.Equal(0, nan.X, 6);
        Assert.Equal(0, nan.Y, 6);
        Assert.Equal(1, nan.W, 6);
        Assert.Equal(0.5, nan.H, 6);
    }

    [Fact]
    public void ScreenSettings_Normalize_LegacyDefaultsAndInvalidWindow()
    {
        var legacy = new ScreenSettings();
        legacy.Normalize();
        Assert.Equal(LightingOptions.ScreenModeFullscreen, legacy.Mode);
        Assert.Null(legacy.Roi);

        var windowWithoutHandle = new ScreenSettings { Mode = "window", WindowHandle = 0 };
        windowWithoutHandle.Normalize();
        Assert.Equal(LightingOptions.ScreenModeWindow, windowWithoutHandle.Mode);
        Assert.Null(windowWithoutHandle.WindowHandle);
        Assert.Null(windowWithoutHandle.WindowTitle);

        var roi = new ScreenSettings { Mode = "ROI", Roi = new ScreenRoi { X = 0.9, Y = 0.9, W = 0.5, H = 0.5 } };
        roi.Normalize();
        Assert.Equal(LightingOptions.ScreenModeRoi, roi.Mode);
        Assert.NotNull(roi.Roi);
        Assert.Equal(0.1, roi.Roi!.W, 6);
        Assert.Equal(0.1, roi.Roi.H, 6);

        var missingRoi = new ScreenSettings { Mode = "roi" };
        missingRoi.Normalize();
        Assert.NotNull(missingRoi.Roi);
        Assert.Equal(1, missingRoi.Roi!.W, 6);
    }

    [Fact]
    public void ScreenTargetResolver_MapsRoiWithinDisplayBounds()
    {
        var display = new ScreenRect(100, 50, 1920, 1080);
        var target = new ScreenSettings { Mode = LightingOptions.ScreenModeRoi, Roi = new ScreenRoi { X = 0.5, Y = 0.25, W = 0.5, H = 0.5 } };
        var rect = ScreenTargetResolver.Resolve(target, display, out var failure);
        Assert.Equal(ScreenTargetFailure.None, failure);
        Assert.Equal(new ScreenRect(1060, 320, 960, 540), rect);

        var full = ScreenTargetResolver.Resolve(new ScreenSettings(), display, out failure);
        Assert.Equal(ScreenTargetFailure.None, failure);
        Assert.Equal(display, full);
    }

    [Fact]
    public void ScreenTargetResolver_DegradesWhenWindowMissingMinimizedOrOffscreen()
    {
        var display = new ScreenRect(0, 0, 1920, 1080);
        var target = new ScreenSettings { Mode = LightingOptions.ScreenModeWindow, WindowHandle = 42 };

        _ = ScreenTargetResolver.Resolve(target, display, _ => new WindowProbeResult(false, false, false, 0, 0, 0, 0), out var missing);
        Assert.Equal(ScreenTargetFailure.WindowNotFound, missing);

        _ = ScreenTargetResolver.Resolve(target, display, _ => new WindowProbeResult(true, true, true, 0, 0, 0, 0), out var minimized);
        Assert.Equal(ScreenTargetFailure.WindowMinimized, minimized);

        _ = ScreenTargetResolver.Resolve(target, display, _ => new WindowProbeResult(true, true, false, 2000, 0, 100, 100), out var offscreen);
        Assert.Equal(ScreenTargetFailure.RegionEmpty, offscreen);

        var clipped = ScreenTargetResolver.Resolve(target, display, _ => new WindowProbeResult(true, true, false, 1800, 1000, 300, 300), out var ok);
        Assert.Equal(ScreenTargetFailure.None, ok);
        Assert.Equal(new ScreenRect(1800, 1000, 120, 80), clipped);
    }

    [Fact]
    public void ScreenTargetResolver_MissingWindowHandleAndBogusHwnd_DoNotThrow()
    {
        var display = new ScreenRect(0, 0, 1280, 720);
        var noHandle = new ScreenSettings { Mode = LightingOptions.ScreenModeWindow };
        var rect = ScreenTargetResolver.Resolve(noHandle, display, _ => default, out var failure);
        Assert.Equal(ScreenTargetFailure.WindowNotFound, failure);
        Assert.True(rect.IsEmpty);

        var bogus = new ScreenSettings { Mode = LightingOptions.ScreenModeWindow, WindowHandle = 0x7FFFFFFF };
        _ = ScreenTargetResolver.Resolve(bogus, display, out var bogusFailure);
        Assert.Equal(ScreenTargetFailure.WindowNotFound, bogusFailure);
    }

    [Fact]
    public void ScreenTargetResolver_FollowsForegroundWindowAndKeepsPinnedHandle()
    {
        var display = new ScreenRect(0, 0, 1920, 1080);
        var follow = new ScreenSettings { Mode = LightingOptions.ScreenModeWindow };
        var rect = ScreenTargetResolver.Resolve(follow, display, _ => default,
            () => new WindowProbeResult(true, true, false, 100, 200, 800, 600), out var ok);
        Assert.Equal(ScreenTargetFailure.None, ok);
        Assert.Equal(new ScreenRect(100, 200, 800, 600), rect);

        _ = ScreenTargetResolver.Resolve(follow, display, _ => default, () => default, out var none);
        Assert.Equal(ScreenTargetFailure.WindowNotFound, none);

        _ = ScreenTargetResolver.Resolve(follow, display, _ => default,
            () => new WindowProbeResult(true, true, true, 0, 0, 0, 0), out var minimized);
        Assert.Equal(ScreenTargetFailure.WindowMinimized, minimized);

        var pinned = new ScreenSettings { Mode = LightingOptions.ScreenModeWindow, WindowHandle = 77 };
        var pinnedRect = ScreenTargetResolver.Resolve(pinned, display,
            h => h == 77 ? new WindowProbeResult(true, true, false, 10, 20, 300, 200) : default,
            () => new WindowProbeResult(true, true, false, 900, 900, 100, 100), out var pinnedFailure);
        Assert.Equal(ScreenTargetFailure.None, pinnedFailure);
        Assert.Equal(new ScreenRect(10, 20, 300, 200), pinnedRect);
    }

    [Fact]
    public void Engine_SwitchFullscreenToCurrentWindow_WakesAndFollowsForegroundColors()
    {
        var screen = new TargetAwareScreen(new RgbColor(220, 30, 30, 255), new RgbColor(30, 60, 230, 255));
        var state = new LightingState
        {
            TargetFps = 30,
            Layers =
            [
                new LayerState
                {
                    Id = "s",
                    Effect = "screen-ambient",
                    Params = new Dictionary<string, string> { ["style"] = "average", ["smoothing"] = "0", ["brightness"] = "1" },
                },
            ],
        };
        var engine = new LightingEngine(TestLayouts.Tiny(), screen: screen);
        engine.ApplyState(state);
        var frame = new RgbColor[engine.LedCount];
        for (int i = 0; i < 60; i++)
        {
            engine.Render(i / 30.0, frame);
            if (!engine.NeedsContinuousFramesAt((i + 1) / 30.0)) break;
        }
        Assert.False(engine.NeedsContinuousFramesAt(10));
        Assert.True(frame[0].R > frame[0].G);

        long beforeSwitch = screen.Version;
        screen.SetForeground(new ScreenRect(200, 100, 800, 600));
        screen.SetTarget(new ScreenSettings { Mode = LightingOptions.ScreenModeWindow });
        Assert.True(screen.Version > beforeSwitch);
        Assert.True(engine.NeedsContinuousFramesAt(10));
        engine.Render(10, frame);
        Assert.True(frame[0].B > frame[0].R);

        long beforeMove = screen.Version;
        screen.SetForeground(new ScreenRect(300, 150, 640, 480));
        Assert.True(engine.NeedsContinuousFramesAt(10.1));
        engine.Render(10.1, frame);
        Assert.True(frame[0].G > frame[0].B);
        Assert.True(screen.Version > beforeMove);
    }

    [Fact]
    public void ScreenWindowEnumerator_EnumeratesWithoutThrowing()
    {
        var windows = ScreenWindowEnumerator.Enumerate();
        Assert.NotNull(windows);
        Assert.All(windows, w => Assert.False(string.IsNullOrWhiteSpace(w.Title)));
    }

    [Fact]
    public void GdiScreenSampleSource_MissingWindowTargetFillsBlackAndLogsOnce()
    {
        if (!GdiScreenSampleSource.TryCreate(out var source, out _, 9, 4, null,
                new ScreenSettings { Mode = LightingOptions.ScreenModeWindow, WindowHandle = 0x7FFFFFFF }))
            return;

        var logs = new List<string>();
        source!.Dispose();
        Assert.True(GdiScreenSampleSource.TryCreate(out source, out _, 9, 4, logs.Add,
            new ScreenSettings { Mode = LightingOptions.ScreenModeWindow, WindowHandle = 0x7FFFFFFF }));
        using (source)
        {
            var grid = new RgbColor[36];
            source!.Sample(grid);
            source.Sample(grid);
            Assert.All(grid, c => Assert.Equal(new RgbColor(0, 0, 0, 255), c));
            Assert.True(source.Version > 0);
            Assert.Single(logs);
            Assert.Contains("已淡出", logs[0]);
        }
    }

    [Fact]
    public void OnDemandScreenSampleSource_WgcPreferenceFallsBackAndReportsAvailability()
    {
        var logs = new List<string>();
        if (!OnDemandScreenSampleSource.TryCreate(out var source, out _, 9, 4, logs.Add, LightingOptions.ScreenBackendWgc))
            return;
        using (var sampler = source!)
        {
            Assert.False(sampler.IsBackendAvailable(LightingOptions.ScreenBackendWgc));
            Assert.False(string.IsNullOrEmpty(sampler.BackendUnavailableReason(LightingOptions.ScreenBackendWgc)));
            Assert.True(sampler.IsBackendAvailable(LightingOptions.ScreenBackendGdi));
            sampler.StartSampling();
            Assert.Contains(sampler.Backend, new[] { "DXGI", "GDI" });
            Assert.Contains(logs, m => m.Contains("WGC 不可用", StringComparison.Ordinal));
            sampler.StopSampling();
        }
    }

    [Fact]
    public void Engine_ScreenAmbient_SkipsAfterSettlingAndWakesOnNewVersion()
    {
        var screen = new VersionedScreen(new RgbColor(120, 80, 200, 255));
        var state = new LightingState
        {
            TargetFps = 30,
            Layers =
            [
                new LayerState
                {
                    Id = "s",
                    Effect = "screen-ambient",
                    Params = new Dictionary<string, string> { ["style"] = "average", ["smoothing"] = "0.2", ["brightness"] = "1" },
                },
            ],
        };
        var engine = new LightingEngine(TestLayouts.Tiny(), screen: screen);
        engine.ApplyState(state);
        var frame = new RgbColor[engine.LedCount];
        Assert.True(engine.NeedsContinuousFramesAt(0));
        for (int i = 0; i < 240; i++)
        {
            engine.Render(i / 30.0, frame);
            if (!engine.NeedsContinuousFramesAt((i + 1) / 30.0)) break;
        }
        Assert.False(engine.NeedsContinuousFramesAt(20));
        Assert.True(frame[0].R > 0);

        screen.SetColor(new RgbColor(20, 230, 50, 255));
        Assert.True(engine.NeedsContinuousFramesAt(20));
        engine.Render(20, frame);
        Assert.True(frame[0].G > frame[0].R);
    }

    [Fact]
    public void Engine_AudioViz_SkipsWhenSilentAndWakesOnEnergy()
    {
        var audio = new VersionedAudio { Level = 0.6f };
        var state = new LightingState
        {
            TargetFps = 30,
            Layers =
            [
                new LayerState
                {
                    Id = "a",
                    Effect = "audio-viz",
                    Params = new Dictionary<string, string> { ["style"] = "bars", ["release"] = "0.1", ["attack"] = "0.1" },
                },
            ],
        };
        var engine = new LightingEngine(TestLayouts.Tiny(), audio);
        engine.ApplyState(state);
        var frame = new RgbColor[engine.LedCount];
        engine.Render(0, frame);
        engine.Render(0.05, frame);
        Assert.True(engine.NeedsContinuousFramesAt(0.1));

        audio.SetLevel(0f);
        for (int i = 0; i < 200; i++)
        {
            engine.Render(0.05 + i * 0.05, frame);
            if (!engine.NeedsContinuousFramesAt(0.05 + (i + 1) * 0.05)) break;
        }
        Assert.False(engine.NeedsContinuousFramesAt(15));

        audio.SetLevel(0.6f);
        Assert.True(engine.NeedsContinuousFramesAt(15));
        engine.Render(15, frame);
        Assert.True(engine.NeedsContinuousFramesAt(15.05));
    }

    [Fact]
    public void LightingStateNormalizer_NormalizesScreenTargetAndPersistsRoundTrip()
    {
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                Screen = new ScreenSettings
                {
                    Mode = "roi",
                    Roi = new ScreenRoi { X = -0.2, Y = -0.2, W = 0.8, H = 1.4 },
                    WindowHandle = 123,
                    WindowTitle = "  Editor  ",
                },
            },
        };
        var normalized = LightingStateNormalizer.NormalizeDocument(doc);
        Assert.Equal(LightingOptions.ScreenModeRoi, normalized.Global.Screen.Mode);
        Assert.Equal(0, normalized.Global.Screen.Roi!.X, 6);
        Assert.Equal(0, normalized.Global.Screen.Roi.Y, 6);
        Assert.Equal(0.8, normalized.Global.Screen.Roi.W, 6);
        Assert.Equal(1, normalized.Global.Screen.Roi.H, 6);
        Assert.Equal("Editor", normalized.Global.Screen.WindowTitle);

        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-screen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "state.json");
            normalized.Global.Screen = new ScreenSettings
            {
                Mode = LightingOptions.ScreenModeWindow,
                WindowHandle = 456,
                WindowTitle = "Target",
            };
            HotkeyConfigJson.WriteStateFile(path, normalized, HotkeyConfig.CreateDefault());
            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Equal(LightingOptions.ScreenModeWindow, loaded.Global.Screen.Mode);
            Assert.Equal(456, loaded.Global.Screen.WindowHandle);
            Assert.Equal("Target", loaded.Global.Screen.WindowTitle);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Engine_ScreenAmbient_IdleSkip_QuantifiesRenderCountAndZeroAlloc()
    {
        var layout = TestLayouts.Generic();
        var screen = new VersionedScreen(new RgbColor(120, 80, 200, 255));
        var state = new LightingState
        {
            TargetFps = 60,
            WakeFadeSeconds = 0,
            IdleFadeSeconds = 0,
            IdleTimeoutSeconds = 0,
            Layers =
            [
                new LayerState
                {
                    Id = "s",
                    Effect = "screen-ambient",
                    Params = new Dictionary<string, string> { ["style"] = "edge", ["smoothing"] = "0", ["brightness"] = "1" },
                },
            ],
        };
        var engine = new LightingEngine(layout, screen: screen);
        engine.ApplyState(state);
        var frame = new RgbColor[engine.LedCount];

        // 模拟 10s@60Hz 的调度门控：旧行为 screen-ambient 非静态，600 次全渲染。
        const int ticks = 600;
        double t = 0;
        int renders = 0;
        for (int tick = 0; tick < ticks; tick++)
        {
            if (tick == 0 || engine.NeedsContinuousFramesAt(t))
            {
                engine.Render(t, frame);
                renders++;
            }
            t += 1.0 / 60.0;
        }
        Assert.False(engine.NeedsContinuousFramesAt(t));
        Assert.True(renders <= 5, $"稳定前渲染了 {renders} 次");

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++) engine.Render(t + i / 60.0, frame);
        long settledAlloc = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++)
        {
            screen.SetColor(new RgbColor((byte)(i % 250), 80, 200, 255));
            engine.Render(t + i / 60.0, frame);
        }
        long activeAlloc = GC.GetAllocatedBytesForCurrentThread() - before;

        _output.WriteLine($"10s@60Hz 门控渲染 {renders}/{ticks} 次（跳过 {ticks - renders} 次）；稳定短路分配 {settledAlloc / 600.0:0.0}B/帧，新帧渲染分配 {activeAlloc / 600.0:0.0}B/帧");
        Assert.Equal(0, settledAlloc);
        Assert.Equal(0, activeAlloc);
    }

    [Fact]
    public async Task Runtime_ScreenAmbient_HoldsFramesAndWakesWhenFrameChanges()
    {
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9201:0:0");
        var screen = new VersionedScreen(new RgbColor(200, 40, 40, 255));
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleTimeoutSeconds = 0,
                IdleFadeSeconds = 0,
                WakeFadeSeconds = 0,
            },
        };
        doc.Devices[dev.Key.Value] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            SyncMode = "independent",
            CoordRect = new CoordRect(),
            Brightness = 1,
            Enabled = true,
            TargetFps = 30,
            Layers =
            [
                new LayerState
                {
                    Id = "s",
                    Effect = "screen-ambient",
                    Params = new Dictionary<string, string> { ["style"] = "average", ["smoothing"] = "0", ["brightness"] = "1" },
                },
            ],
        };

        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            Screen = screen,
            FrameDemand = () => true,
        });
        int frames = 0;
        int lastR = 0;
        runtime.FrameRendered += (_, _, frame) =>
        {
            Interlocked.Increment(ref frames);
            Volatile.Write(ref lastR, frame.Span[0].R);
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) >= 1));
        Assert.True(await WaitUntil(() => Volatile.Read(ref lastR) > 150));

        await Task.Delay(600);
        int parked = Volatile.Read(ref frames);
        await Task.Delay(1300);
        int afterHold = Volatile.Read(ref frames);
        Assert.True(afterHold - parked <= 2, $"静态保持期间仍渲染了 {afterHold - parked} 帧");

        screen.SetColor(new RgbColor(30, 220, 60, 255));
        Assert.True(await WaitUntil(() => Volatile.Read(ref lastR) > 0 && Volatile.Read(ref frames) > afterHold, 1500));
        Assert.True(Volatile.Read(ref frames) - afterHold <= 3);
        await runtime.StopAsync();
    }

    [Fact]
    public void GdiScreenSampleSource_SetTargetBumpsVersionAndResamples()
    {
        if (!GdiScreenSampleSource.TryCreate(out var source, out _, 9, 4, null, new ScreenSettings()))
            return;
        using (source)
        {
            var grid = new RgbColor[36];
            source!.Sample(grid);
            long before = source.Version;
            source.SetTarget(new ScreenSettings { Mode = LightingOptions.ScreenModeRoi, Roi = new ScreenRoi { X = 0, Y = 0, W = 0.5, H = 0.5 } });
            Assert.True(source.Version > before);
            source.Sample(grid);
            Assert.True(source.Version >= before);
        }
    }

    private sealed class TargetAwareScreen(RgbColor fullColor, RgbColor windowColor) : IScreenSampleSource, IFrameVersionSource, IScreenTargetControl, IFramePollSource
    {
        private long _version;
        private ScreenSettings _target = new();
        private ScreenRect _foreground = new(0, 0, 1920, 1080);
        private ScreenRect _lastRect = new(-1, -1, -1, -1);
        public int Columns => 4;
        public int Rows => 2;
        public long Version => Volatile.Read(ref _version);
        public bool HasVersion => true;

        public void SetForeground(ScreenRect rect) => _foreground = rect;

        public void SetTarget(ScreenSettings settings)
        {
            _target = settings.Clone();
            _target.Normalize();
            Interlocked.Increment(ref _version);
        }

        public void Poll()
        {
            if (_target.Mode != LightingOptions.ScreenModeWindow) return;
            if (_lastRect == _foreground) return;
            _lastRect = _foreground;
            Interlocked.Increment(ref _version);
        }

        public void Sample(Span<RgbColor> grid)
        {
            var color = _target.Mode != LightingOptions.ScreenModeWindow
                ? fullColor
                : _foreground.X >= 300 ? new RgbColor(30, 200, 60, 255) : windowColor;
            grid.Fill(color);
        }
    }

    private sealed class VersionedScreen(RgbColor color) : IScreenSampleSource, IFrameVersionSource
    {
        private long _version;
        private RgbColor _color = color;
        public int Columns => 4;
        public int Rows => 2;
        public long Version => Volatile.Read(ref _version);
        public bool HasVersion => true;

        public void SetColor(RgbColor next)
        {
            _color = next;
            Interlocked.Increment(ref _version);
        }

        public void Sample(Span<RgbColor> grid)
        {
            grid.Fill(_color);
            if (grid.Length > 0) grid[0] = _color;
        }
    }

    private sealed class VersionedAudio : IAudioSpectrumSource, IFrameVersionSource
    {
        private long _version;
        private float _level;
        public int BandCount => 16;
        public long Version => Volatile.Read(ref _version);
        public bool HasVersion => true;
        public float Level { get => _level; set => SetLevel(value); }

        public void SetLevel(float level)
        {
            _level = level;
            Interlocked.Increment(ref _version);
        }

        public void ReadSpectrum(Span<float> bands)
        {
            for (int i = 0; i < bands.Length; i++)
                bands[i] = _level * (0.35f + 0.65f * (i + 1) / bands.Length);
        }
    }
}
