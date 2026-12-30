using System.Diagnostics;
using TopLapRgb.Core;
using Xunit;
using Xunit.Abstractions;

namespace TopLapRgb.Tests;

/// <summary>渲染性能基准：默认跳过，设置 TOPLAPRGB_PERF_BENCH=1 后运行。</summary>
public class PerfBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    public PerfBenchmarkTests(ITestOutputHelper output) => _output = output;

    [SkippableFact]
    [Trait("Category", "Perf")]
    public void Engine_Render_104Keys_ThreeLayers_DynamicVsStatic()
    {
        Skip.If(Environment.GetEnvironmentVariable("TOPLAPRGB_PERF_BENCH") != "1",
            "性能基准需设置 TOPLAPRGB_PERF_BENCH=1");

        var layout = TestLayouts.Generic();
        var dynamicState = DefaultState.Create();
        dynamicState.TargetFps = 60;
        dynamicState.WakeFadeSeconds = 0;
        dynamicState.Layers =
        [
            new LayerState { Id = "l1", Effect = "wave", Opacity = 1 },
            new LayerState { Id = "l2", Effect = "rainbow", Opacity = 0.6, Blend = "Add" },
            new LayerState { Id = "l3", Effect = "breathing", Opacity = 0.8 },
        ];
        var staticState = DefaultState.Create();
        staticState.TargetFps = 60;
        staticState.WakeFadeSeconds = 0;
        staticState.Layers =
        [
            new LayerState { Id = "l1", Effect = "static-gradient", Opacity = 1 },
            new LayerState { Id = "l2", Effect = "static-solid", Opacity = 0.4, Blend = "Normal" },
            new LayerState { Id = "l3", Effect = "static-solid", Opacity = 0.6, Blend = "Add" },
        ];

        Measure("动态 3 层 (wave+rainbow+breathing)", layout, dynamicState, 600);
        Measure("静态 3 层 (static-*)", layout, staticState, 600);
    }

    private void Measure(string name, KeyboardLayout layout, LightingState state, int frames)
    {
        var audio = new StubAudio();
        var screen = new StubScreen();
        var telemetry = new StubTelemetry();
        var engine = new LightingEngine(layout, audio, screen, telemetry);
        engine.ApplyState(state);
        var rgb = new RgbColor[engine.LedCount];
        var linear = new LinearRgba[engine.LedCount];

        for (int i = 0; i < 120; i++) engine.Render(i / 60.0, rgb, linear);

        var times = new double[frames];
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        double start = 1.0 + 2.0;
        for (int i = 0; i < frames; i++)
        {
            double t0 = Stopwatch.GetTimestamp();
            engine.Render(start + i / 60.0, rgb, linear);
            times[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        }
        long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int dGc0 = GC.CollectionCount(0) - gc0, dGc1 = GC.CollectionCount(1) - gc1, dGc2 = GC.CollectionCount(2) - gc2;

        Array.Sort(times);
        double p50 = times[(int)(frames * 0.50)];
        double p95 = times[(int)(frames * 0.95)];
        double max = times[^1];
        double avg = 0;
        foreach (double t in times) avg += t;
        avg /= frames;
        _output.WriteLine($"{name}: avg={avg:0.000}ms p50={p50:0.000}ms p95={p95:0.000}ms max={max:0.000}ms alloc={alloc / (double)frames:0.0}B/帧 totalAlloc={alloc}B GC={dGc0}/{dGc1}/{dGc2}");
    }
}
