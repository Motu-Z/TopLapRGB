using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class RuntimeRenderingTests
{
    private static LightingState StaticState(string color = "#808080") => new()
    {
        Brightness = 1,
        TargetFps = 30,
        WakeFadeSeconds = 0,
        IdleFadeSeconds = 0,
        IdleTimeoutSeconds = 0,
        Layers =
        [
            new LayerState
            {
                Id = "l1",
                Effect = "static-solid",
                Opacity = 1,
                Params = new Dictionary<string, string> { ["color"] = color },
            },
        ],
    };

    private static LightingStateDocument Document(LightingState state, KeyboardLayout layout, ILightingDevice device)
    {
        var document = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                Lifecycle = AppLifecycle.Active,
                GlobalSpeedScale = state.GlobalSpeedScale,
                UseGlobalInput = state.UseGlobalInput,
                IdleTimeoutSeconds = state.IdleTimeoutSeconds,
                IdleFadeSeconds = state.IdleFadeSeconds,
                WakeFadeSeconds = state.WakeFadeSeconds,
                IdleAction = state.IdleAction,
                IdleEcoMaxFps = state.IdleEcoMaxFps,
                IdleEcoBrightnessCap = state.IdleEcoBrightnessCap,
                IdleEcoSpeedScale = state.IdleEcoSpeedScale,
                DcPolicy = state.DcPolicy,
                DcMaxFps = state.DcMaxFps,
                DcBrightnessCap = state.DcBrightnessCap,
                DcSpeedScale = state.DcSpeedScale,
            },
        };
        document.Devices[device.Key.Value] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            SyncMode = "independent",
            CoordRect = new CoordRect(),
            Brightness = state.Brightness,
            ControlSource = DeviceControlSource.Software,
            TargetFps = state.TargetFps,
            Layers = state.Layers,
        };
        return document;
    }

    private static TopLapRgbRuntime CreateRuntime(ILightingDevice device, LightingState state, List<string> logs)
    {
        var layout = TestLayouts.Generic();
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = Document(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            FrameDemand = () => true,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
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

    [Fact]
    public void Engine_NeedsContinuousFrames_StaticVsDynamicVsFade()
    {
        var layout = TestLayouts.Generic();
        var engine = new LightingEngine(layout);

        engine.ApplyState(StaticState());
        Assert.False(engine.NeedsContinuousFramesAt(1.0));

        engine.ApplyState(DefaultState.Create());
        Assert.True(engine.NeedsContinuousFramesAt(1.0));

        var wakeState = StaticState();
        wakeState.WakeFadeSeconds = 2;
        engine.ApplyState(wakeState);
        engine.BeginWakeFade(10.0, 0.0);
        Assert.True(engine.NeedsContinuousFramesAt(10.5));

        var idleState = StaticState();
        idleState.IdleTimeoutSeconds = 1;
        idleState.IdleFadeSeconds = 2;
        idleState.IdleAction = LightingOptions.IdleActionOff;
        engine.ApplyState(idleState);
        Assert.True(engine.NeedsContinuousFramesAt(1.5));
        Assert.False(engine.NeedsContinuousFramesAt(5.0));
    }

    [SkippableFact]
    public async Task Runtime_StaticScene_HoldsFramesAndRendersOnStateChange()
    {
        using var marker = new TempMarkerScope();
        var device = new FakeLightingDevice();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(device, StaticState(), logs);
        int frames = 0;
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        runtime.Start();

        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
        Assert.True(await WaitUntil(() => device.SubmitCalls > 0, 2000));
        await Task.Delay(150);
        int baseline = Volatile.Read(ref frames);
        await Task.Delay(450);
        int held = Volatile.Read(ref frames) - baseline;
        // 30 FPS 下 450ms 原本约 13 帧；静态保持只允许 0~1 次心跳。
        Assert.True(held <= 2, $"静态场景仍渲染了 {held} 帧");

        int beforeChange = Volatile.Read(ref frames);
        var next = runtime.GetStateSnapshot();
        next.Brightness = 0.5;
        runtime.ApplyState(next);
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > beforeChange, 1000));
        await runtime.StopAsync();
    }

    [SkippableFact]
    public async Task Runtime_WeakLink_SkipsToleranceDirtyFrameAndKeepsHeartbeat()
    {
        using var marker = new TempMarkerScope();
        var device = new FakeLightingDevice { FrameToleranceRgb = 4, FrameHeartbeatSeconds = 2 };
        var logs = new List<string>();
        await using var runtime = CreateRuntime(device, StaticState("#808080"), logs);
        runtime.Start();

        Assert.True(await WaitUntil(() => device.SubmitCalls > 0, 2000));
        await Task.Delay(120);
        int submits = device.SubmitCalls;

        var next = runtime.GetStateSnapshot();
        next.Layers[0].Params!["color"] = "#818181";
        runtime.ApplyState(next);
        await Task.Delay(350);
        Assert.Equal(submits, device.SubmitCalls);

        // 心跳到期后整帧重发，即使内容仍在容差内。
        Assert.True(await WaitUntil(() => device.SubmitCalls > submits, 3000));
        await runtime.StopAsync();
    }

    [SkippableFact]
    public async Task Runtime_SlowDevice_DoesNotBlockFastDevice()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var fast = new FakeLightingDevice(key: "hid:FAKE:9301:0:0");
        var slow = new FakeLightingDevice(key: "hid:FAKE:9302:0:0") { SubmitDelayMs = 250 };
        var state = DefaultState.Create();
        state.TargetFps = 30;
        var doc = Document(state, layout, fast);
        doc.Devices[slow.Key.Value] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            SyncMode = "independent",
            CoordRect = new CoordRect(),
            Brightness = 1,
            ControlSource = DeviceControlSource.Software,
            TargetFps = 30,
            Layers = state.Layers,
        };
        var logs = new List<string>();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = fast, Layout = layout },
                new RuntimeDeviceOptions { Device = slow, Layout = layout },
            ],
            FrameDemand = () => true,
            Log = m => { lock (logs) logs.Add(m); },
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => fast.SubmitCalls > 0 && slow.SubmitCalls > 0, 3000));

        int fastBefore = fast.SubmitCalls;
        int slowBefore = slow.SubmitCalls;
        await Task.Delay(1000);
        int fastDelta = fast.SubmitCalls - fastBefore;
        int slowDelta = slow.SubmitCalls - slowBefore;
        Assert.True(fastDelta >= 15, $"快设备被慢设备拖慢：1s 仅提交 {fastDelta} 次");
        Assert.True(slowDelta >= 1 && slowDelta <= 8, $"慢设备提交次数异常：{slowDelta}");
        await runtime.StopAsync();
    }

    [Fact]
    public void Sampler_ReportIncludesRenderAndAllocAverages()
    {
        var sampler = new FrameBudgetSampler();
        sampler.Record(10, 2.0, wsFrame: true, renderMs: 0.5, allocatedBytes: 128);
        sampler.Record(10, 4.0, wsFrame: true, renderMs: 1.5, allocatedBytes: 256);

        string? report = sampler.TakeReport(10, force: true);
        Assert.NotNull(report);
        Assert.Contains("渲染均=1.00ms", report);
        Assert.Contains("分配均=192B/帧", report);
    }
}
