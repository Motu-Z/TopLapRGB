using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class LogLevelTests
{
    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 2500)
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
    public async Task Runtime_LogLevel_FiltersRuntimeLogsAndAppliesImmediately()
    {
        var layout = TestLayouts.WithLeds(1);
        var dev = new FakeLightingDevice(key: "hid:FAKE:9301:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState { TargetFps = 60, LogLevel = "error" },
        };
        doc.Devices[dev.Key.Value] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            SyncMode = "independent",
            CoordRect = new CoordRect(),
            Brightness = 1,
            Enabled = true,
            Layers = [new LayerState { Id = "l1", Effect = "static-solid", Params = new() { ["color"] = "#ff0000" } }],
        };
        var logs = new List<string>();
        int persistCount = 0;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = dev, Layout = layout }],
            FrameDemand = () => true,
            StatePersistAsync = (_, _) =>
            {
                Interlocked.Increment(ref persistCount);
                return Task.CompletedTask;
            },
            Log = m => { lock (logs) logs.Add(m); },
        });
        string[] Snapshot()
        {
            lock (logs) return [.. logs];
        }

        runtime.Start();
        Assert.True(await WaitUntil(() => dev.SoftwareStreaming));
        Assert.DoesNotContain(Snapshot(), l => l.Contains("runtime layout="));

        dev.FailWrites = true;
        Assert.True(await WaitUntil(() => Snapshot().Any(l => l.Contains("硬件帧写入失败"))));

        var global = runtime.GetGlobalStateSnapshot();
        global.LogLevel = "debug";
        runtime.ApplyGlobalState(global);
        Assert.True(runtime.AllowsLog(LogSeverity.Info));
        Assert.True(await WaitUntil(() => Snapshot().Any(l => l.Contains("状态已落盘"))));

        int debugCount = Snapshot().Count(l => l.Contains("状态已落盘"));
        int persistsBefore = Volatile.Read(ref persistCount);
        global = runtime.GetGlobalStateSnapshot();
        global.LogLevel = "warn";
        runtime.ApplyGlobalState(global);
        Assert.False(runtime.AllowsLog(LogSeverity.Info));
        Assert.True(runtime.AllowsLog(LogSeverity.Warn));
        Assert.True(await WaitUntil(() => Volatile.Read(ref persistCount) > persistsBefore));
        await Task.Delay(120);
        Assert.Equal(debugCount, Snapshot().Count(l => l.Contains("状态已落盘")));

        await runtime.StopAsync();
    }

    [Fact]
    public async Task GlobalSettings_NormalizeNewFields()
    {
        var device = new FakeLightingDevice(key: "hid:FAKE:9302:0:0");
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                IdleAction = " ECO ",
                IdleEcoMaxFps = 99,
                IdleEcoBrightnessCap = 5,
                IdleEcoSpeedScale = 0,
                ScreenBackendPref = "dxgi",
                LogLevel = "verbose",
            },
        };
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = TestLayouts.WithLeds(1) }],
        });
        var g = runtime.GetGlobalStateSnapshot();
        Assert.Equal("eco", g.IdleAction);
        Assert.Equal(30, g.IdleEcoMaxFps);
        Assert.Equal(1.0, g.IdleEcoBrightnessCap, 6);
        Assert.Equal(0.2, g.IdleEcoSpeedScale, 6);
        Assert.Equal("DXGI", g.ScreenBackendPref);
        Assert.Equal("info", g.LogLevel);

        g.IdleEcoMaxFps = 0;
        g.IdleEcoBrightnessCap = 0.01;
        g.ScreenBackendPref = "gdi";
        g.LogLevel = "Error";
        runtime.ApplyGlobalState(g);
        var n = runtime.GetGlobalStateSnapshot();
        Assert.Equal(12, n.IdleEcoMaxFps);
        Assert.Equal(0.05, n.IdleEcoBrightnessCap, 6);
        Assert.Equal("GDI", n.ScreenBackendPref);
        Assert.Equal("error", n.LogLevel);
    }
}
