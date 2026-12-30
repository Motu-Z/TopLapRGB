using System.Runtime.InteropServices;
using System.Text;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;
using Xunit;

namespace TopLapRgb.Tests;

public class WindowsPlatformTests
{
    [Fact]
    public void KeyResolver_ResolvesBySet1ScanCode()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-ansi-101.json"));
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x02, false, out int d1));
        Assert.Equal("D1", layout.Leds[d1].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x48, true, out int up));
        Assert.Equal("Up", layout.Leds[up].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x48, false, out int num8));
        Assert.Equal("Num8", layout.Leds[num8].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x53, false, out int dot));
        Assert.Equal("NumDot", layout.Leds[dot].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x0D, false, out int equal));
        Assert.Equal("Equal", layout.Leds[equal].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x5B, true, out int win));
        Assert.Equal("WinL", layout.Leds[win].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x53, true, out int del));
        Assert.Equal("Del", layout.Leds[del].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x1C, true, out int numEnter));
        Assert.Equal("NumEnter", layout.Leds[numEnter].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x1D, false, out int ctrlL));
        Assert.Equal("CtrlL", layout.Leds[ctrlL].Id);
        Assert.False(WindowsKeyResolver.TryResolveLedIndex(layout, 0x1D, true, out _));
        Assert.False(WindowsKeyResolver.TryResolveLedIndex(layout, 0x7F, false, out _));

        var generic = TestLayouts.Generic();
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(generic, 0x1D, true, out int ctrlR));
        Assert.Equal("CtrlR", generic.Leds[ctrlR].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(generic, 0x45, false, out int numLock));
        Assert.Equal("NumLock", generic.Leds[numLock].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(generic, 0x45, false, out int pause, e1: true));
        Assert.Equal("Pause", generic.Leds[pause].Id);
    }

    [Fact]
    public void PowerStatus_MapsAcDcAndNoBattery()
    {
        Assert.Equal(PowerEnv.AC, SystemPowerStatusMonitor.Map(1, 0));
        Assert.Equal(PowerEnv.DC, SystemPowerStatusMonitor.Map(0, 0));
        Assert.Equal(PowerEnv.DC, SystemPowerStatusMonitor.Map(0, 1));
        Assert.Equal(PowerEnv.None, SystemPowerStatusMonitor.Map(0, 0x80));
        Assert.Equal(PowerEnv.None, SystemPowerStatusMonitor.Map(1, 255));
        Assert.Equal(PowerEnv.AC, SystemPowerStatusMonitor.Map(255, 0));
    }

    [Fact]
    public void SuspendResumeNotification_RegistersAndDisposes()
    {
        var notification = new SuspendResumeNotification(() => { }, () => { });
        try
        {
            Assert.True(notification.IsRegistered, $"Win32 {notification.LastError}");
        }
        finally
        {
            notification.Dispose();
            notification.Dispose();
        }
    }

    [Fact]
    public void PowerDebouncer_AppliesOnlyAfterStableWindow()
    {
        var debouncer = new PowerStateDebouncer();
        Assert.Null(debouncer.Observe(PowerEnv.DC, PowerEnv.AC, 0));
        Assert.Null(debouncer.Observe(PowerEnv.DC, PowerEnv.AC, 7.9));
        Assert.Equal(PowerEnv.DC, debouncer.Observe(PowerEnv.DC, PowerEnv.AC, 8.0));
        Assert.Null(debouncer.Observe(PowerEnv.DC, PowerEnv.DC, 9.0));

        Assert.Null(debouncer.Observe(PowerEnv.DC, PowerEnv.AC, 10));
        Assert.Null(debouncer.Observe(PowerEnv.AC, PowerEnv.AC, 12));
        Assert.Null(debouncer.Observe(PowerEnv.DC, PowerEnv.AC, 12.5));
        Assert.Null(debouncer.Observe(PowerEnv.DC, PowerEnv.AC, 20.4));
        Assert.Equal(PowerEnv.DC, debouncer.Observe(PowerEnv.DC, PowerEnv.AC, 20.5));
    }

    [Fact]
    public void ArrivalDebounceWindow_CoalescesArrivalsWithinWindow()
    {
        var window = new ArrivalDebounceWindow(300);
        window.Record(1000);
        Assert.Equal(300, window.Remaining(1000));
        Assert.Equal(200, window.Remaining(1100));
        window.Record(1150);
        Assert.Equal(300, window.Remaining(1150));
        Assert.Equal(250, window.Remaining(1200));
        Assert.Equal(50, window.Remaining(1400));
        Assert.Equal(0, window.Remaining(1450));
        Assert.Equal(0, window.Remaining(2000));
    }

    [Fact]
    public void SpectrumAnalyzer_PeaksAtToneFrequencyBand()
    {
        const int sampleRate = 48000;
        const int n = SpectrumAnalyzer.FftSize;
        var samples = new float[n];
        for (int i = 0; i < n; i++)
            samples[i] = MathF.Sin(2f * MathF.PI * 1000f * i / sampleRate) * 0.8f;

        Span<float> bands = stackalloc float[SpectrumAnalyzer.BandCount];
        SpectrumAnalyzer.ComputeBands(samples, sampleRate, bands);
        int peak = -1;
        float max = 0;
        for (int b = 0; b < bands.Length; b++)
        {
            Assert.InRange(bands[b], 0f, 1f);
            if (bands[b] > max)
            {
                max = bands[b];
                peak = b;
            }
        }
        Assert.Equal(8, peak);
        Assert.True(max > 0.4f);
        for (int b = 0; b < bands.Length; b++)
            if (Math.Abs(b - peak) > 2)
                Assert.True(bands[b] < 0.05f, $"band {b} = {bands[b]}");
    }

    [Fact]
    public void GdiScreenSampleSource_CreatesGridAndSamplesWithoutThrowing()
    {
        Assert.False(GdiScreenSampleSource.TryCreate(out var invalid, out string? invalidError, 0, 4));
        Assert.Null(invalid);
        Assert.False(string.IsNullOrEmpty(invalidError));

        if (GdiScreenSampleSource.TryCreate(out var source, out string? error, 9, 4))
        {
            using (source!)
            {
                Assert.Equal(9, source!.Columns);
                Assert.Equal(4, source.Rows);
                var grid = new RgbColor[36];
                source.Sample(grid);
                source.Sample(grid);
            }
        }
        else
        {
            Assert.Null(source);
            Assert.False(string.IsNullOrEmpty(error));
        }
    }

    [Fact]
    public async Task HidDeviceChangeMonitor_FilterSkipsOtherVendorAndAcceptsTarget()
    {
        using var monitor = new HidDeviceChangeMonitor
        {
            InterfacePathFilter = path => path.Contains("vid_048d", StringComparison.OrdinalIgnoreCase),
        };
        int arrivals = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.DeviceArrived += () =>
        {
            Interlocked.Increment(ref arrivals);
            first.TrySetResult();
        };
        Assert.True(monitor.Start(), monitor.LastError);

        IntPtr other = AllocInterfaceNotification(@"\\?\hid#vid_046d&pid_c52b#1");
        IntPtr target = AllocInterfaceNotification(@"\\?\hid#vid_048d&pid_600b&mi_01#2");
        IntPtr nameless = AllocInterfaceNotification("");
        try
        {
            PostDeviceArrival(monitor.WindowHandle, other);
            await Task.Delay(450);
            Assert.Equal(0, Volatile.Read(ref arrivals));

            PostDeviceArrival(monitor.WindowHandle, target);
            await first.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, Volatile.Read(ref arrivals));
            Assert.Equal(@"\\?\hid#vid_048d&pid_600b&mi_01#2", HidDeviceChangeMonitor.ReadInterfacePath(target));

            // 路径缺失按放行处理并记日志
            var fallbackLogs = new List<string>();
            using var rejecting = new HidDeviceChangeMonitor
            {
                InterfacePathFilter = _ => false,
                Log = fallbackLogs.Add,
            };
            Assert.True(rejecting.AcceptInterfaceNotification(nameless));
            Assert.Single(fallbackLogs);
            Assert.False(rejecting.AcceptInterfaceNotification(other));
            Assert.False(rejecting.AcceptInterfaceNotification(target));
        }
        finally
        {
            Marshal.FreeHGlobal(other);
            Marshal.FreeHGlobal(target);
            Marshal.FreeHGlobal(nameless);
        }
    }

    [Fact]
    public async Task HidDeviceChangeMonitor_WithoutFilter_AcceptsAnyHidArrival()
    {
        using var monitor = new HidDeviceChangeMonitor();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.DeviceArrived += () => arrived.TrySetResult();
        Assert.True(monitor.Start(), monitor.LastError);

        IntPtr other = AllocInterfaceNotification(@"\\?\hid#vid_046d&pid_c52b#1");
        try
        {
            PostDeviceArrival(monitor.WindowHandle, other);
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            Marshal.FreeHGlobal(other);
        }
    }

    [Fact]
    public async Task HidDeviceChangeMonitor_InterfaceArrivedFiresForUnfilteredHidArrival()
    {
        using var monitor = new HidDeviceChangeMonitor
        {
            InterfacePathFilter = path => path.Contains("vid_048d", StringComparison.OrdinalIgnoreCase),
        };
        int filteredArrivals = 0;
        var any = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.DeviceArrived += () => Interlocked.Increment(ref filteredArrivals);
        monitor.InterfaceArrived += path => any.TrySetResult(path);
        Assert.True(monitor.Start(), monitor.LastError);

        IntPtr other = AllocInterfaceNotification(@"\\?\hid#vid_046d&pid_c52b#1");
        try
        {
            PostDeviceArrival(monitor.WindowHandle, other);
            string path = await any.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(@"\\?\hid#vid_046d&pid_c52b#1", path);
            await Task.Delay(100);
            Assert.Equal(0, Volatile.Read(ref filteredArrivals));
        }
        finally
        {
            Marshal.FreeHGlobal(other);
        }
    }

    private static IntPtr AllocInterfaceNotification(string path)
    {
        const int headerSize = 28; // dbcc_size + dbcc_devicetype + dbcc_reserved + dbcc_classguid
        byte[] name = Encoding.Unicode.GetBytes(path + "\0");
        IntPtr ptr = Marshal.AllocHGlobal(headerSize + name.Length);
        Marshal.WriteInt32(ptr, 0, headerSize + name.Length);
        Marshal.WriteInt32(ptr, 4, 5);
        Marshal.WriteInt32(ptr, 8, 0);
        for (int i = 12; i < headerSize; i++) Marshal.WriteByte(ptr, i, 0);
        Marshal.Copy(name, 0, IntPtr.Add(ptr, headerSize), name.Length);
        return ptr;
    }

    private static void PostDeviceArrival(IntPtr hwnd, IntPtr lParam)
    {
        IntPtr result;
        IntPtr sent = SendMessageTimeoutW(hwnd, 0x0219, new IntPtr(0x8000), lParam, 0x0002, 2000, out result);
        int error = Marshal.GetLastWin32Error();
        if (sent == IntPtr.Zero && error != 0)
            Assert.Fail($"hwnd=0x{hwnd:X} sent=0x{sent:X} result=0x{result:X} error={error}");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [Fact]
    public void RawInputKeyboard_DistinguishesExtendedAndMakeCode_AndClearPressedAllowsRetrigger()
    {
        var layout = TestLayouts.Generic();
        using var raw = new RawInputKeyboard(layout);
        var events = new List<(int Led, bool Pressed)>();
        raw.KeyChanged += (led, pressed) => events.Add((led, pressed));

        // 同一扫描码不同 extended/暂停标志，以及不同 makeCode，均应独立去重
        Assert.NotEqual(RawInputKeyboard.MakePressKey(0x1C, false), RawInputKeyboard.MakePressKey(0x1C, true));
        Assert.NotEqual(RawInputKeyboard.MakePressKey(0x45, false), RawInputKeyboard.MakePressKey(0x45, false, pause: true));
        Assert.NotEqual(RawInputKeyboard.MakePressKey(0x2A, false), RawInputKeyboard.MakePressKey(0x36, false));

        raw.HandleKeyEvent(0x0D, false, 0x1C, up: false);
        raw.HandleKeyEvent(0x0D, false, 0x1C, up: false); // 重复按下被去重
        raw.HandleKeyEvent(0x0D, true, 0x1C, up: false);  // 扩展键不应被主键吞掉
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.True(e.Pressed));
        Assert.NotEqual(events[0].Led, events[1].Led);

        // 漏收 Break 后调用 ClearPressed()，再次按下必须重新触发
        raw.ClearPressed();
        raw.HandleKeyEvent(0x0D, false, 0x1C, up: false);
        Assert.Equal(3, events.Count);
        Assert.True(events[2].Pressed);
        Assert.Equal(events[0].Led, events[2].Led);
    }

    [Fact]
    public void RawInputKeyboard_NormalizesE1PauseAndFiltersInvalidPackets()
    {
        var layout = TestLayouts.Generic();
        using var raw = new RawInputKeyboard(layout);
        var events = new List<(int Led, bool Pressed)>();
        var rawEvents = new List<(int Vk, bool Extended, ushort MakeCode, bool Up, bool Pause)>();
        raw.KeyChanged += (led, pressed) => events.Add((led, pressed));
        raw.RawKeyEvent += (vk, ext, sc, up, pause) => rawEvents.Add((vk, ext, sc, up, pause));

        // vk == 0xFF 的普通伪包被过滤
        raw.HandleRawKeyPacket(0xFF, false, 0x1C, false);
        Assert.Empty(rawEvents);
        Assert.Empty(events);

        // E1 首包（可能带 0xFF 伪 vk）先进入状态机，不能被 vk 过滤吞掉
        raw.HandleRawKeyPacket(0xFF, false, 0x1D, false, e1: true);
        Assert.Empty(rawEvents);
        raw.HandleRawKeyPacket(0x13, false, 0x45, false);
        var pauseIndex = Array.FindIndex(layout.Leds, l => l.Id == "Pause");
        Assert.Single(events);
        Assert.Equal(pauseIndex, events[0].Led);
        Assert.True(events[0].Pressed);
        Assert.Single(rawEvents);
        Assert.True(rawEvents[0].Pause);
        Assert.Equal((ushort)0x45, rawEvents[0].MakeCode);

        raw.HandleRawKeyPacket(0x13, false, 0x45, true);
        Assert.Equal(2, events.Count);
        Assert.False(events[1].Pressed);

        // 非法 E1 伪包被丢弃
        raw.HandleRawKeyPacket(0x13, false, 0x45, false, e1: true);
        Assert.Equal(2, rawEvents.Count);
        Assert.Equal(2, events.Count);

        // NumLock 仍按 !E0,!E1 独立识别
        raw.HandleRawKeyPacket(0x90, false, 0x45, false);
        var numLockIndex = Array.FindIndex(layout.Leds, l => l.Id == "NumLock");
        Assert.Equal(3, rawEvents.Count);
        Assert.False(rawEvents[2].Pause);
        Assert.Equal(numLockIndex, events[2].Led);
    }

    [Fact]
    public void RawInputKeyboard_DisposeExitsPromptly()
    {
        using var raw = new RawInputKeyboard(TestLayouts.Generic());
        Assert.True(raw.Start(), raw.LastError);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        raw.Dispose();
        Assert.True(sw.ElapsedMilliseconds < 500, $"dispose took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void WasapiAudioSource_PauseStopsCaptureAndClearsSpectrum()
    {
        var capture = new FakeLoopbackCapture("device-a");
        var replacement = new FakeLoopbackCapture("device-a");
        var factory = new FakeLoopbackCaptureFactory("device-a");
        factory.Pending.Enqueue(replacement);
        using var source = new WasapiLoopbackAudioSource(factory, capture, 0);
        source.StartRecording();
        WaitUntil(() => source.IsRecording && capture.StartCalls == 1);
        Assert.Equal(1, capture.StartCalls);

        capture.RaiseData();
        var bands = new float[source.BandCount];
        source.ReadSpectrum(bands);
        Assert.Contains(bands, b => b > 0f);

        source.StopRecording();
        Assert.False(source.IsRecording);
        Assert.Equal(1, capture.StopCalls);
        Assert.Equal(1, capture.DisposeCalls);

        source.ReadSpectrum(bands);
        Assert.All(bands, b => Assert.Equal(0f, b));
        capture.RaiseData();
        source.ReadSpectrum(bands);
        Assert.All(bands, b => Assert.Equal(0f, b));

        source.StartRecording();
        WaitUntil(() => source.IsRecording && replacement.StartCalls == 1);
        Assert.Equal(1, capture.StartCalls);
    }

    [Fact]
    public void OnDemandScreenSampleSource_StartsAndReleases()
    {
        if (OnDemandScreenSampleSource.TryCreate(out var source, out string? error, 9, 4))
        {
            using (var sampler = source!)
            {
                var grid = new RgbColor[36];
                grid.AsSpan().Fill(new RgbColor(1, 2, 3, 255));
                sampler.Sample(grid);
                Assert.All(grid, c => Assert.Equal(default, c));

                sampler.StartSampling();
                Assert.True(sampler.IsSampling);
                sampler.Sample(grid);
                sampler.StopSampling();
                Assert.False(sampler.IsSampling);
            }
        }
        else
        {
            Assert.False(string.IsNullOrEmpty(error));
        }
    }

    [Fact]
    public void OnDemandScreenSampleSource_GdiPreferenceAndRuntimeSwitch()
    {
        if (OnDemandScreenSampleSource.TryCreate(out var source, out string? error, 9, 4, preference: LightingOptions.ScreenBackendGdi))
        {
            using (var sampler = source!)
            {
                Assert.Equal("GDI", sampler.Backend);
                sampler.StartSampling();
                Assert.True(sampler.IsSampling);
                Assert.Equal("GDI", sampler.Backend);

                sampler.SetBackendPreference(LightingOptions.ScreenBackendAuto);
                Assert.True(sampler.IsSampling);
                Assert.Equal(DxgiScreenSampleSource.Probe(out _) ? "DXGI" : "GDI", sampler.Backend);

                sampler.SetBackendPreference(LightingOptions.ScreenBackendDxgi);
                Assert.True(sampler.IsSampling);
                Assert.Contains(sampler.Backend, new[] { "DXGI", "GDI" });

                var grid = new RgbColor[36];
                sampler.Sample(grid);
                sampler.SetBackendPreference(LightingOptions.ScreenBackendGdi);
                Assert.Equal("GDI", sampler.Backend);
                Assert.True(sampler.IsSampling);
                sampler.Sample(grid);

                sampler.StopSampling();
                Assert.False(sampler.IsSampling);
            }
        }
        else
        {
            Assert.False(string.IsNullOrEmpty(error));
        }
    }

    [Fact]
    public void WasapiAudioSource_DefaultDeviceChange_RebuildsCapture()
    {
        var oldCapture = new FakeLoopbackCapture("device-a");
        var newCapture = new FakeLoopbackCapture("device-b");
        var factory = new FakeLoopbackCaptureFactory("device-a");
        factory.Pending.Enqueue(newCapture);
        var source = new WasapiLoopbackAudioSource(factory, oldCapture, 0);
        source.StartRecording();
        WaitUntil(() => source.IsRecording && oldCapture.StartCalls == 1);

        factory.CurrentDeviceId = "device-b";
        var bands = new float[source.BandCount];
        source.ReadSpectrum(bands);

        WaitUntil(() => newCapture.StartCalls == 1 && source.IsRecording);
        Assert.Equal(1, oldCapture.StopCalls);
        Assert.Equal(1, oldCapture.DisposeCalls);
        Assert.True(source.IsRecording);
        Assert.Equal(0, factory.DisposeCalls);

        newCapture.RaiseData();
        source.ReadSpectrum(bands);
        Assert.Contains(bands, b => b > 0f);

        source.Dispose();
        Assert.Equal(1, newCapture.DisposeCalls);
        WaitUntil(() => factory.DisposeCalls == 1);
    }

    [Fact]
    public void WasapiAudioSource_Dispose_IsIdempotent()
    {
        var capture = new FakeLoopbackCapture("device-a");
        var factory = new FakeLoopbackCaptureFactory("device-a");
        var source = new WasapiLoopbackAudioSource(factory, capture, 0);
        source.StartRecording();
        WaitUntil(() => source.IsRecording && capture.StartCalls == 1);

        source.Dispose();
        source.Dispose();

        Assert.Equal(1, capture.StopCalls);
        Assert.Equal(1, capture.DisposeCalls);
        WaitUntil(() => factory.DisposeCalls == 1);
        source.StartRecording();
        Assert.False(source.IsRecording);
        Assert.Equal(1, capture.StartCalls);
    }

    [Fact]
    public void WasapiAudioSource_StartRecording_IsNonBlockingAndStopDiscardsPendingCapture()
    {
        var capture = new FakeLoopbackCapture("device-a");
        using var startGate = new ManualResetEventSlim(false);
        capture.StartGate = startGate;
        var factory = new FakeLoopbackCaptureFactory("device-a");
        factory.Pending.Enqueue(capture);
        using var source = new WasapiLoopbackAudioSource(factory, null, 0);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        source.StartRecording();
        Assert.True(sw.ElapsedMilliseconds < 500, $"StartRecording blocked {sw.ElapsedMilliseconds} ms");

        WaitUntil(() => capture.StartCalls == 1);
        Assert.False(source.IsRecording);

        sw.Restart();
        source.StopRecording();
        Assert.True(sw.ElapsedMilliseconds < 500, $"StopRecording blocked {sw.ElapsedMilliseconds} ms");
        startGate.Set();

        WaitUntil(() => capture.DisposeCalls == 1);
        Assert.Equal(1, capture.StopCalls);
        Assert.False(source.IsRecording);
        Assert.Equal(0, factory.DisposeCalls);
    }

    [Fact]
    public void WasapiAudioSource_DisposeDuringPendingStart_ReleasesCandidateBeforeFactory()
    {
        var capture = new FakeLoopbackCapture("device-a");
        var factory = new FakeLoopbackCaptureFactory("device-a");
        using var createGate = new ManualResetEventSlim(false);
        factory.CreateGate = createGate;
        factory.Pending.Enqueue(capture);
        var source = new WasapiLoopbackAudioSource(factory, null, 0);

        source.StartRecording();
        Thread.Sleep(50);
        source.Dispose();
        Assert.Equal(0, factory.DisposeCalls);

        createGate.Set();
        WaitUntil(() => capture.DisposeCalls == 1 && factory.DisposeCalls == 1);
        Assert.Equal(1, capture.StopCalls);
        Assert.False(source.IsRecording);
    }

    [Fact]
    public async Task WmiAcpiKeyEventSource_SubscribeRaw_ReceivesAllCodesAndIsolatesFailures()
    {
        await using var source = new WmiAcpiKeyEventSource(_ => { });
        var raw = new List<int>();
        var routed = new List<int>();
        using var route = source.Subscribe(177, code => routed.Add(code));
        using var rawSub = source.SubscribeRaw(code =>
        {
            raw.Add(code);
            if (code == 177) throw new InvalidOperationException("boom");
        });
        source.Dispatch(177);
        source.Dispatch(200);
        Assert.Equal([177, 200], raw);
        Assert.Equal([177], routed);

        rawSub.Dispose();
        source.Dispatch(177);
        Assert.Equal([177, 200], raw);
        Assert.Equal([177, 177], routed);
    }

    [SkippableFact]
    [Trait("Category", "Hardware")]
    public async Task RealHardware_WmiAcpiKeyEventSource_StartsAndStopsPromptly()
    {
        Skip.If(Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1",
            "硬件用例需设置 TOPLAPRGB_HW_TEST=1 并接入本机硬件");

        await using var source = new WmiAcpiKeyEventSource(_ => { });
        using var subscription = source.Subscribe(178, _ => { });
        source.Start();
        await Task.Delay(300);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await source.DisposeAsync();
        Assert.True(sw.ElapsedMilliseconds < 2500, $"dispose took {sw.ElapsedMilliseconds} ms");
    }

    [SkippableFact]
    [Trait("Category", "Hardware")]
    public void RealHardware_SourcesAndDeviceProbeSmoke()
    {
        Skip.If(Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1",
            "硬件用例需设置 TOPLAPRGB_HW_TEST=1 并接入本机硬件");

        using (var raw = new RawInputKeyboard(TestLayouts.Generic()))
        {
            Assert.True(raw.Start(), raw.LastError);
        }
        if (WasapiLoopbackAudioSource.TryCreate(out var audio, out _))
        {
            using (audio)
            {
                var bands = new float[audio!.BandCount];
                audio.ReadSpectrum(bands);
            }
        }
        if (DxgiScreenSampleSource.TryCreate(out var screen, out _, 9, 4))
        {
            using (screen)
            {
                var grid = new RgbColor[36];
                screen!.Sample(grid);
            }
        }
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(5);
        Assert.True(condition(), $"条件在 {timeoutMs} ms 内未满足");
    }

    private sealed class FakeLoopbackCapture : ILoopbackCaptureDevice
    {
        private readonly byte[] _sampleBytes;
        private int _startCalls;
        private int _stopCalls;
        private int _disposeCalls;

        public FakeLoopbackCapture(string deviceId)
        {
            DeviceId = deviceId;
            _sampleBytes = BitConverter.GetBytes(0.5f);
        }

        public string DeviceId { get; }
        public LoopbackAudioFormat Format { get; } = new(48000, 2, 32, true);
        public event EventHandler<LoopbackAudioDataEventArgs>? DataAvailable;
        public ManualResetEventSlim? StartGate { get; set; }
        public int StartCalls => Volatile.Read(ref _startCalls);
        public int StopCalls => Volatile.Read(ref _stopCalls);
        public int DisposeCalls => Volatile.Read(ref _disposeCalls);

        public void StartRecording()
        {
            Interlocked.Increment(ref _startCalls);
            StartGate?.Wait();
        }

        public void StopRecording() => Interlocked.Increment(ref _stopCalls);
        public void Dispose() => Interlocked.Increment(ref _disposeCalls);

        public void RaiseData(int frames = 512)
        {
            var buffer = new byte[frames * Format.Channels * 4];
            for (int i = 0; i < frames * Format.Channels; i++)
                Buffer.BlockCopy(_sampleBytes, 0, buffer, i * 4, 4);
            DataAvailable?.Invoke(this, new LoopbackAudioDataEventArgs(buffer, buffer.Length));
        }
    }

    [Fact]
    public void UserStartupRegistration_QuotesExecutablePathAndArguments()
    {
        var withArgs = new UserStartupRegistration(@"C:\Program Files\TopLapRgb\TopLapRGB.exe", "--autostart");
        Assert.Equal("\"C:\\Program Files\\TopLapRgb\\TopLapRGB.exe\" --autostart", withArgs.Command);
        var withoutArgs = new UserStartupRegistration(@"C:\TopLapRgb\TopLapRGB.exe");
        Assert.Equal("\"C:\\TopLapRgb\\TopLapRGB.exe\"", withoutArgs.Command);
    }

    private sealed class FakeLoopbackCaptureFactory : ILoopbackCaptureFactory
    {
        private int _disposeCalls;

        public FakeLoopbackCaptureFactory(string deviceId) => CurrentDeviceId = deviceId;

        public string CurrentDeviceId { get; set; }
        public Queue<FakeLoopbackCapture> Pending { get; } = new();
        public ManualResetEventSlim? CreateGate { get; set; }
        public int DisposeCalls => Volatile.Read(ref _disposeCalls);

        public string GetDefaultDeviceId() => CurrentDeviceId;

        public LoopbackAudioFormat ReadDefaultFormat() => new(48000, 2, 32, true);

        public ILoopbackCaptureDevice CreateDefault()
        {
            CreateGate?.Wait();
            return Pending.Count > 0 ? Pending.Dequeue() : throw new InvalidOperationException("没有待创建的捕获实例");
        }

        public void Dispose() => Interlocked.Increment(ref _disposeCalls);
    }
}
