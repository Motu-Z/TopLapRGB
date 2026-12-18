using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;
using Xunit;

namespace TopLapRgb.Tests;

public class WindowsPlatformTests
{
    [Fact]
    public void KeyResolver_ResolvesTongfang101Aliases()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-ansi-101.json"));
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x31, false, out int d1));
        Assert.Equal("D1", layout.Leds[d1].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x26, false, out int up));
        Assert.Equal("Up", layout.Leds[up].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x6E, false, out int dot));
        Assert.Equal("NumDot", layout.Leds[dot].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0xBB, false, out int equal));
        Assert.Equal("Equal", layout.Leds[equal].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x5B, false, out int win));
        Assert.Equal("WinL", layout.Leds[win].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x2E, false, out int del));
        Assert.Equal("Del", layout.Leds[del].Id);
        Assert.True(WindowsKeyResolver.TryResolveLedIndex(layout, 0x0D, true, out int numEnter));
        Assert.Equal("NumEnter", layout.Leds[numEnter].Id);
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
    public void RawInputKeyboard_DisposeExitsPromptly()
    {
        using var raw = new RawInputKeyboard(TestLayouts.Generic());
        Assert.True(raw.Start(), raw.LastError);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        raw.Dispose();
        Assert.True(sw.ElapsedMilliseconds < 500, $"dispose took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public async Task RealHardware_WmiAcpiKeyEventSource_StartsAndStopsPromptly()
    {
        if (Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1") return;

        await using var source = new WmiAcpiKeyEventSource(_ => { });
        using var subscription = source.Subscribe(178, _ => { });
        source.Start();
        await Task.Delay(300);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await source.DisposeAsync();
        Assert.True(sw.ElapsedMilliseconds < 2500, $"dispose took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void RealHardware_SourcesAndDeviceProbeSmoke()
    {
        if (Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1") return;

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
}
