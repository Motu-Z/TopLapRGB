using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class HostRuntimeTests
{
    private static readonly byte[] NativeReadback = [0, 0x88, 2, 3, 5, 25, 8, 2, 0];

    private static (FakeHidChannel Channel, TongfangProbeResult Probe, TongfangKeyboard Keyboard) CreateKeyboard()
    {
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        for (int i = 0; i < 500; i++) channel.FeatureResponses.Enqueue(NativeReadback.ToArray());
        var probe = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        Assert.NotNull(probe.Keyboard);
        return (channel, probe, probe.Keyboard!);
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    private static bool[] Snapshot(List<bool> events)
    {
        lock (events) return [.. events];
    }

    private static string[] Snapshot(List<string> logs)
    {
        lock (logs) return [.. logs];
    }

    private static TopLapRgbRuntime CreateRuntime(TongfangKeyboard keyboard, Func<bool> demand, List<bool> events, List<string> logs)
    {
        var layout = TestLayouts.Generic();
        var state = DefaultState.Create();
        state.RunMode = RunMode.ActiveSoftware;
        var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = demand,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        runtime.SoftwareOutputChanged += active =>
        {
            lock (events) events.Add(active);
        };
        return runtime;
    }

    [Fact]
    public async Task Runtime_TakesOverOnlyWithConsoleDemand_AndHandsBackAfterClose()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 0;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();

        await Task.Delay(250);
        Assert.False(keyboard.SoftwareStreaming);
        Assert.DoesNotContain(channel.SnapshotFeatureWrites(), w => w.Length >= 4 && w[1] == 8 && w[3] == 51);

        Volatile.Write(ref demand, 1);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.Contains(true, Snapshot(events));

        Volatile.Write(ref demand, 0);
        int mark = channel.SnapshotFeatureWrites().Length;
        await Task.Delay(300);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.True(await WaitUntil(() => !keyboard.SoftwareStreaming, 3000));
        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
        Assert.DoesNotContain(channel.SnapshotFeatureWrites().Skip(mark), w => w.Length >= 4 && w[1] == 8 && w[3] == 51);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IdleMode_HandsBackInsteadOfWritingBlackCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        int mark = channel.SnapshotFeatureWrites().Length;
        var next = runtime.GetStateSnapshot();
        next.RunMode = RunMode.Idle;
        runtime.ApplyState(next);

        Assert.False(keyboard.SoftwareStreaming);
        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.DoesNotContain(channel.SnapshotFeatureWrites().Skip(mark), w => w.Length >= 4 && w[1] == 8 && w[3] == 51);
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FirmwareNativeMode_NeverEntersCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var layout = TestLayouts.Generic();
        var state = DefaultState.Create();
        state.RunMode = RunMode.FirmwareNative;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => Volatile.Read(ref demand) == 1,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        runtime.Start();
        await Task.Delay(300);
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Empty(Snapshot(events));
        Assert.DoesNotContain(channel.SnapshotFeatureWrites(), w => w.Length >= 4 && w[1] == 8 && w[3] == 51);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FrameWriteFailure_StopsHardwareWithoutHandBackWrites()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        channel.FailWrites = true;
        Assert.True(await WaitUntil(() => keyboard.Faulted, 2000));
        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.Contains(Snapshot(logs), l => l.Contains("硬件帧写入失败"));

        await Task.Delay(100);
        int features = channel.SnapshotFeatureWrites().Length;
        int outputs = channel.OutputWrites.Count;
        await Task.Delay(300);
        Assert.Equal(features, channel.SnapshotFeatureWrites().Length);
        Assert.Equal(outputs, channel.OutputWrites.Count);
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
        await runtime.StopAsync();
    }
}
