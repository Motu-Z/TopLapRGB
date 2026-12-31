using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class MultiDeviceCanvasTests
{
    private static LayerState GradientLayer(string direction = "0") => new()
    {
        Id = "g1",
        Effect = "static-gradient",
        Visible = true,
        Opacity = 1,
        Params = new Dictionary<string, string>
        {
            ["palette"] = "#ff0000,#00ff00,#0000ff",
            ["direction"] = direction,
            ["spread"] = "0",
        },
    };

    private static LightingState GradientState(string direction = "0") => new()
    {
        Brightness = 1,
        TargetFps = 30,
        WakeFadeSeconds = 0,
        IdleFadeSeconds = 0,
        IdleTimeoutSeconds = 0,
        Layers = [GradientLayer(direction)],
    };

    private static void AssertColorNear(RgbColor expected, RgbColor actual, int tolerance = 2)
    {
        Assert.InRange(Math.Abs(expected.R - actual.R), 0, tolerance);
        Assert.InRange(Math.Abs(expected.G - actual.G), 0, tolerance);
        Assert.InRange(Math.Abs(expected.B - actual.B), 0, tolerance);
    }

    [Fact]
    public void Engine_CanvasMapping_SideBySideGradientIsContinuousAcrossSeam()
    {
        var layout = TestLayouts.WithLeds(4);
        var red = RgbColor.FromHex("#ff0000");
        var green = RgbColor.FromHex("#00ff00");
        var state = GradientState();
        var primary = new LightingEngine(layout);
        primary.SetCanvasMapping(new CoordRect(0, 0, 1, 1), 0, 0, 2, 1, 8f);
        primary.ApplyState(state);
        var follower = new LightingEngine(layout);
        follower.SetCanvasMapping(new CoordRect(1, 0, 1, 1), 0, 0, 2, 1, 8f);
        follower.ApplyState(state);

        var frameA = new RgbColor[4];
        var frameB = new RgbColor[4];
        primary.Render(0.1, frameA);
        follower.Render(0.1, frameB);

        for (int i = 0; i < 4; i++)
        {
            float uA = layout.Leds[i].X / 2f;
            AssertColorNear(RgbColor.Lerp(red, green, uA * 0.75f), frameA[i]);
            float uB = (1f + layout.Leds[i].X) / 2f;
            AssertColorNear(RgbColor.Lerp(red, green, uB * 0.75f), frameB[i]);
        }
        // 接缝：B 的首灯紧接 A 的末灯，步长与设备内相邻灯一致；若各自从头渲染 B 首灯会回到红色端点。
        Assert.True(frameB[0].G > frameA[3].G);
        Assert.InRange(Math.Abs((frameB[0].G - frameA[3].G) - (frameA[3].G - frameA[2].G)), 0, 5);
        Assert.True(frameB[0].G > frameA[0].G + 30);
        Assert.True(frameB[0].R < frameA[0].R);
    }

    [Fact]
    public void Engine_ClearCanvasMapping_RestoresLocalSampling()
    {
        var layout = TestLayouts.WithLeds(4);
        var state = GradientState();
        var baseline = new LightingEngine(layout);
        baseline.ApplyState(state);
        var baselineFrame = new RgbColor[4];
        baseline.Render(0.1, baselineFrame);

        var mapped = new LightingEngine(layout);
        mapped.SetCanvasMapping(new CoordRect(1, 0, 1, 1), 0, 0, 2, 1, 8f);
        mapped.ApplyState(state);
        mapped.Render(0.1, new RgbColor[4]);
        mapped.ClearCanvasMapping();
        mapped.ApplyState(state);
        var frame = new RgbColor[4];
        mapped.Render(0.1, frame);
        for (int i = 0; i < 4; i++) AssertColorNear(baselineFrame[i], frame[i]);
    }

    [Fact]
    public void Engine_CanvasMapping_StackedGradientSamplesSharedY()
    {
        var layout = TestLayouts.WithLeds(4);
        var red = RgbColor.FromHex("#ff0000");
        var green = RgbColor.FromHex("#00ff00");
        var state = GradientState("90");
        var primary = new LightingEngine(layout);
        primary.SetCanvasMapping(new CoordRect(0, 0, 1, 1), 0, 0, 1, 2, 2f);
        primary.ApplyState(state);
        var follower = new LightingEngine(layout);
        follower.SetCanvasMapping(new CoordRect(0, 1, 1, 1), 0, 0, 1, 2, 2f);
        follower.ApplyState(state);

        var frameA = new RgbColor[4];
        var frameB = new RgbColor[4];
        primary.Render(0.1, frameA);
        follower.Render(0.1, frameB);
        for (int i = 0; i < 4; i++)
        {
            AssertColorNear(RgbColor.Lerp(red, green, 0.25f * 0.75f), frameA[i]);
            AssertColorNear(RgbColor.Lerp(red, green, 0.75f * 0.75f), frameB[i]);
        }
    }

    [Fact]
    public void NormalizeCoordRect_MissingOrInvalidFallsBackToDefault()
    {
        var def = new CoordRect();
        Assert.Equal(def, LightingStateNormalizer.NormalizeCoordRect(null));
        Assert.Equal(def, LightingStateNormalizer.NormalizeCoordRect(new CoordRect(float.NaN, 0, 1, 1)));
        Assert.Equal(def, LightingStateNormalizer.NormalizeCoordRect(new CoordRect(0, float.PositiveInfinity, 1, 1)));
        Assert.Equal(def, LightingStateNormalizer.NormalizeCoordRect(new CoordRect(0, 0, 0, 1)));
        Assert.Equal(def, LightingStateNormalizer.NormalizeCoordRect(new CoordRect(0, 0, 1, -0.2f)));
    }

    [Fact]
    public void NormalizeCoordRect_ClampsOffsetsAndSizes()
    {
        var clamped = LightingStateNormalizer.NormalizeCoordRect(new CoordRect(99f, -3f, 20f, 0.5f));
        Assert.Equal(16f, clamped.X);
        Assert.Equal(0f, clamped.Y);
        Assert.Equal(16f, clamped.W);
        Assert.Equal(0.5f, clamped.H);

        var kept = LightingStateNormalizer.NormalizeCoordRect(new CoordRect(1f, 0f, 1f, 1f));
        Assert.Equal(1f, kept.X);
        Assert.Equal(0f, kept.Y);
        Assert.Equal(1f, kept.W);
        Assert.Equal(1f, kept.H);

        var physical = LightingStateNormalizer.NormalizeCoordRect(new CoordRect(4f, 0f, 3.5f, 1f));
        Assert.Equal(4f, physical.X);
        Assert.Equal(3.5f, physical.W);
    }

    [Fact]
    public void NormalizeDevice_FollowAliasMapsToLinked_AndCanvasIsPreserved()
    {
        var follow = LightingStateNormalizer.NormalizeDevice(new DeviceLightingState
        {
            SyncMode = "follow",
            CoordRect = new CoordRect(1, 0, 1, 1),
        });
        Assert.Equal("linked", follow.SyncMode);
        Assert.Equal(1f, follow.CoordRect.X);
        Assert.Equal(1f, follow.CoordRect.W);

        var canvas = LightingStateNormalizer.NormalizeDevice(new DeviceLightingState { SyncMode = "canvas" });
        Assert.Equal("canvas", canvas.SyncMode);
    }

    private static DeviceLightingState DeviceState(string syncMode, CoordRect rect, int zIndex = 0, string direction = "0") => new()
    {
        LayoutId = TestLayouts.WithLeds(4).Id,
        SyncMode = syncMode,
        CoordRect = rect,
        ZIndex = zIndex,
        Brightness = 1,
        ControlSource = DeviceControlSource.Software,
        TargetFps = 30,
        Layers = [GradientLayer(direction)],
    };

    private static LightingStateDocument TwoDeviceDocument(
        FakeLightingDevice a, FakeLightingDevice b, DeviceLightingState stateA, DeviceLightingState stateB)
    {
        return new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                Lifecycle = AppLifecycle.Active,
                PrimaryDeviceKey = a.Key.Value,
                WakeFadeSeconds = 0,
                IdleFadeSeconds = 0,
                IdleTimeoutSeconds = 0,
            },
            Devices =
            {
                [a.Key.Value] = stateA,
                [b.Key.Value] = stateB,
            },
        };
    }

    private static TopLapRgbRuntime CreateRuntime(
        FakeLightingDevice a, FakeLightingDevice b, KeyboardLayout layout, DeviceLightingState stateA, DeviceLightingState stateB)
    {
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = TwoDeviceDocument(a, b, stateA, stateB),
            Devices =
            [
                new RuntimeDeviceOptions { Device = a, Layout = layout },
                new RuntimeDeviceOptions { Device = b, Layout = layout },
            ],
            FrameDemand = () => true,
            Log = _ => { },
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
    public async Task Runtime_LinkedFollower_SamplesSharedCanvasAcrossSeam()
    {
        var layout = TestLayouts.WithLeds(4);
        var a = new FakeLightingDevice(key: "hid:FAKE:9601:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:9602:0:0");
        await using var runtime = CreateRuntime(
            a, b, layout,
            DeviceState("independent", new CoordRect()),
            DeviceState("linked", new CoordRect(1, 0, 1, 1)));
        runtime.Start();
        Assert.True(await WaitUntil(() => a.LastSubmittedFrame is { Length: 4 } && b.LastSubmittedFrame is { Length: 4 }, 3000));
        var fa = a.LastSubmittedFrame!;
        var fb = b.LastSubmittedFrame!;

        Assert.True(fa[0].G < fa[1].G && fa[1].G < fa[2].G && fa[2].G < fa[3].G);
        Assert.True(fb[0].G < fb[1].G && fb[1].G < fb[2].G && fb[2].G < fb[3].G);
        Assert.True(fb[0].G > fa[3].G);
        Assert.True(fb[0].G > fa[0].G * 3f);
        float seamStep = fb[0].G - fa[3].G;
        float intraStep = fa[3].G - fa[2].G;
        Assert.InRange(seamStep / intraStep, 0.6f, 1.6f);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IndependentDevice_IgnoresSharedCanvasRect()
    {
        var layout = TestLayouts.WithLeds(4);
        var a = new FakeLightingDevice(key: "hid:FAKE:9611:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:9612:0:0");
        await using var runtime = CreateRuntime(
            a, b, layout,
            DeviceState("independent", new CoordRect()),
            DeviceState("independent", new CoordRect(1, 0, 1, 1)));
        runtime.Start();
        Assert.True(await WaitUntil(() => a.LastSubmittedFrame is { Length: 4 } && b.LastSubmittedFrame is { Length: 4 }, 3000));
        var fa = a.LastSubmittedFrame!;
        var fb = b.LastSubmittedFrame!;
        for (int i = 0; i < 4; i++)
        {
            Assert.InRange(Math.Abs(fa[i].G - fb[i].G), 0f, 1e-3f);
            Assert.InRange(Math.Abs(fa[i].R - fb[i].R), 0f, 1e-3f);
        }
        Assert.True(fb[0].G < fb[3].G);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_LinkedDefaultRectOverlap_MatchesLegacyFullRangeAndZIndexIsPreviewOnly()
    {
        var layout = TestLayouts.WithLeds(4);
        var a = new FakeLightingDevice(key: "hid:FAKE:9621:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:9622:0:0");
        await using var runtime = CreateRuntime(
            a, b, layout,
            DeviceState("independent", new CoordRect(), zIndex: 1),
            DeviceState("linked", new CoordRect(), zIndex: 5));
        runtime.Start();
        Assert.True(await WaitUntil(() => a.LastSubmittedFrame is { Length: 4 } && b.LastSubmittedFrame is { Length: 4 }, 3000));
        var fa = a.LastSubmittedFrame!;
        var fb = b.LastSubmittedFrame!;
        // 默认 rect 重叠等同旧行为：两头都各自从起点采样整段渐变；ZIndex 不参与采样。
        for (int i = 0; i < 4; i++)
        {
            Assert.InRange(Math.Abs(fa[i].G - fb[i].G), 0f, 1e-3f);
            Assert.InRange(Math.Abs(fa[i].R - fb[i].R), 0f, 1e-3f);
        }
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FollowAlias_IsTreatedAsLinked()
    {
        var layout = TestLayouts.WithLeds(4);
        var a = new FakeLightingDevice(key: "hid:FAKE:9631:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:9632:0:0");
        await using var runtime = CreateRuntime(
            a, b, layout,
            DeviceState("independent", new CoordRect()),
            DeviceState("follow", new CoordRect(1, 0, 1, 1)));
        runtime.Start();
        Assert.Equal("linked", runtime.GetDeviceState(b.Key.Value)!.SyncMode);
        Assert.True(await WaitUntil(() => a.LastSubmittedFrame is { Length: 4 } && b.LastSubmittedFrame is { Length: 4 }, 3000));
        Assert.True(b.LastSubmittedFrame![0].G > a.LastSubmittedFrame![0].G * 3f);
        await runtime.StopAsync();
    }
}
