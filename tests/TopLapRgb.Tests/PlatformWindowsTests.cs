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
