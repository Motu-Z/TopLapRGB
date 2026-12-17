using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class FrameBudgetTests
{
    [Fact]
    public void Sampler_ComputesP95AndFrameCounts()
    {
        var sampler = new FrameBudgetSampler();
        for (int i = 0; i < 90; i++) sampler.Record(10, 2.0, wsFrame: true);
        for (int i = 0; i < 10; i++) sampler.Record(10, 12.0, wsFrame: false);

        string? report = sampler.TakeReport(10, force: true);
        Assert.NotNull(report);
        Assert.Contains("p95=12.00ms", report);
        Assert.Contains("帧=100", report);
        Assert.Contains("WS帧=90", report);
    }

    [Fact]
    public void Sampler_DropsSamplesOutsideThirtyMinuteWindow()
    {
        var sampler = new FrameBudgetSampler();
        for (int i = 0; i < 3; i++) sampler.Record(10, 30.0, true);
        for (int i = 0; i < 20; i++) sampler.Record(1500, 1.0, true);

        string? inside = sampler.TakeReport(1500, force: true);
        Assert.NotNull(inside);
        Assert.Contains("p95=30.00ms", inside);
        Assert.Contains("帧=23", inside);

        string? later = sampler.TakeReport(1810, force: true);
        Assert.NotNull(later);
        Assert.Contains("p95=1.00ms", later);
        Assert.Contains("帧=20", later);
    }

    [Fact]
    public void Sampler_ReportsEveryFiveMinutesAndSkipsEmpty()
    {
        var sampler = new FrameBudgetSampler();
        Assert.Null(sampler.TakeReport(10, force: false));
        Assert.Null(sampler.TakeReport(10, force: true));

        sampler.Record(10, 1.0, true);
        Assert.Null(sampler.TakeReport(299, force: false));
        Assert.NotNull(sampler.TakeReport(300, force: false));
        sampler.Record(301, 1.0, true);
        Assert.Null(sampler.TakeReport(310, force: false));
        Assert.NotNull(sampler.TakeReport(600, force: false));
    }
}
