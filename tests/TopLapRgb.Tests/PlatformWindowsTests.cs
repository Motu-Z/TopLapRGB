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
    public void FnBrightness_StepsIn25PercentBands()
    {
        Assert.Equal(75, FnBrightnessListener.NextBrightnessPercent(100, FnBrightnessListener.BrightnessDownCode));
        Assert.Equal(50, FnBrightnessListener.NextBrightnessPercent(75, FnBrightnessListener.BrightnessDownCode));
        Assert.Equal(25, FnBrightnessListener.NextBrightnessPercent(42, FnBrightnessListener.BrightnessDownCode));
        Assert.Equal(0, FnBrightnessListener.NextBrightnessPercent(25, FnBrightnessListener.BrightnessDownCode));
        Assert.Equal(0, FnBrightnessListener.NextBrightnessPercent(0, FnBrightnessListener.BrightnessDownCode));
        Assert.Equal(25, FnBrightnessListener.NextBrightnessPercent(0, FnBrightnessListener.BrightnessUpCode));
        Assert.Equal(50, FnBrightnessListener.NextBrightnessPercent(25, FnBrightnessListener.BrightnessUpCode));
        Assert.Equal(50, FnBrightnessListener.NextBrightnessPercent(42, FnBrightnessListener.BrightnessUpCode));
        Assert.Equal(100, FnBrightnessListener.NextBrightnessPercent(75, FnBrightnessListener.BrightnessUpCode));
        Assert.Equal(100, FnBrightnessListener.NextBrightnessPercent(100, FnBrightnessListener.BrightnessUpCode));
        Assert.Equal(100, FnBrightnessListener.NextBrightnessPercent(100, 0x99));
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
    [Trait("Category", "Hardware")]
    public async Task RealHardware_FnBrightnessListener_StartsAndStopsPromptly()
    {
        if (Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1") return;

        await using var listener = new FnBrightnessListener(_ => { });
        listener.Start();
        await Task.Delay(300);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await listener.DisposeAsync();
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
