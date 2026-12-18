using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class DeviceArbiterTests
{
    private const string Device = "tongfang-ansi-101";
    private static readonly OwnerId Embedded = new("embedded-host");
    private static readonly OwnerId Standalone = new("standalone-app");
    private static readonly OwnerId Legacy = new("legacy-fallback");

    [Fact]
    public async Task Acquire_SameOwnerTwice_IsIdempotent()
    {
        var arbiter = new InProcessDeviceArbiter();
        using var _ = arbiter.RegisterOwner(new OwnerRegistration(Embedded, "内嵌宿主", OwnerPriority.EmbeddedHost));

        var first = await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200));
        var second = await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200));

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.NotNull(first.Token);
        Assert.Equal(first.Token, second.Token);
        Assert.Equal(first.Token!.Value.Generation, second.Token!.Value.Generation);
        Assert.True(arbiter.IsCurrent(first.Token.Value));
    }

    [Fact]
    public async Task Acquire_LowerOrEqualPriority_IsRejected()
    {
        var arbiter = new InProcessDeviceArbiter();
        var otherEmbedded = new OwnerId("embedded-host-2");
        using var r1 = arbiter.RegisterOwner(new OwnerRegistration(Embedded, "宿主A", OwnerPriority.EmbeddedHost));
        using var r2 = arbiter.RegisterOwner(new OwnerRegistration(otherEmbedded, "宿主B", OwnerPriority.EmbeddedHost));
        using var r3 = arbiter.RegisterOwner(new OwnerRegistration(Legacy, "旧灯效", OwnerPriority.LegacyFallback));
        Assert.True((await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200))).Succeeded);

        var lower = await arbiter.AcquireAsync(Device, Legacy, TimeSpan.FromMilliseconds(200));
        Assert.False(lower.Succeeded);
        Assert.Equal(AcquireFailureReason.HeldByHigherPriority, lower.Reason);
        Assert.Equal(Embedded, lower.CurrentOwner);
        Assert.Null(lower.Token);

        var same = await arbiter.AcquireAsync(Device, otherEmbedded, TimeSpan.FromMilliseconds(200));
        Assert.False(same.Succeeded);
        Assert.Equal(AcquireFailureReason.HeldBySamePriority, same.Reason);
        Assert.Equal(Embedded, same.CurrentOwner);
        Assert.Null(same.Token);
    }

    [Fact]
    public async Task Preempt_InvalidatesOldToken_AndRaisesEventsInOrder()
    {
        var arbiter = new InProcessDeviceArbiter();
        var events = new List<OwnerId?>();
        arbiter.OwnershipChanged += (_, owner) => events.Add(owner);
        using var r1 = arbiter.RegisterOwner(new OwnerRegistration(Embedded, "内嵌宿主", OwnerPriority.EmbeddedHost));
        using var r2 = arbiter.RegisterOwner(new OwnerRegistration(Standalone, "独立版", OwnerPriority.StandaloneApp));

        var first = await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200));
        Assert.True(first.Succeeded);
        var oldToken = first.Token!.Value;

        var second = await arbiter.AcquireAsync(Device, Standalone, TimeSpan.FromMilliseconds(500));
        Assert.True(second.Succeeded);
        var newToken = second.Token!.Value;

        Assert.False(arbiter.IsCurrent(oldToken));
        bool oldWriteRan = false;
        Assert.False(arbiter.TryExecuteWrite(oldToken, () => oldWriteRan = true));
        Assert.False(oldWriteRan);

        bool newWriteRan = false;
        Assert.True(arbiter.TryExecuteWrite(newToken, () => newWriteRan = true));
        Assert.True(newWriteRan);
        Assert.Equal(Standalone, arbiter.GetCurrentOwner(Device));
        Assert.Equal(new OwnerId?[] { Embedded, Standalone }, events);

        Assert.Equal(ReleaseOutcome.NotOwner, await arbiter.ReleaseAsync(oldToken));
        Assert.Equal(ReleaseOutcome.Released, await arbiter.ReleaseAsync(newToken));
        Assert.Equal(ReleaseOutcome.StaleToken, await arbiter.ReleaseAsync(newToken));
        Assert.Null(arbiter.GetCurrentOwner(Device));
        Assert.Equal(new OwnerId?[] { Embedded, Standalone, null }, events);
    }

    [Fact]
    public async Task Release_WaitsForInFlightWriteBeforeCompleting()
    {
        var arbiter = new InProcessDeviceArbiter(TimeSpan.FromSeconds(2));
        using var _ = arbiter.RegisterOwner(new OwnerRegistration(Embedded, "内嵌宿主", OwnerPriority.EmbeddedHost));
        var token = (await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200))).Token!.Value;
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var write = Task.Run(() => arbiter.TryExecuteWrite(token, () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        }));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));

        var releasing = arbiter.ReleaseAsync(token).AsTask();
        await Task.Delay(100);
        Assert.False(releasing.IsCompleted);
        Assert.Null(arbiter.GetCurrentOwner(Device));

        release.Set();
        Assert.True(await write);
        Assert.Equal(ReleaseOutcome.Released, await releasing);
        Assert.False(arbiter.IsCurrent(token));
    }

    [Fact]
    public async Task Release_InFlightWriteExceedsDrainTimeout_ReturnsDrainTimedOutAndUnowned()
    {
        var arbiter = new InProcessDeviceArbiter(TimeSpan.FromMilliseconds(60));
        var events = new List<OwnerId?>();
        arbiter.OwnershipChanged += (_, owner) => events.Add(owner);
        using var _ = arbiter.RegisterOwner(new OwnerRegistration(Embedded, "内嵌宿主", OwnerPriority.EmbeddedHost));
        var token = (await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200))).Token!.Value;
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var write = Task.Run(() => arbiter.TryExecuteWrite(token, () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        }));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));

        var outcome = await arbiter.ReleaseAsync(token);
        Assert.Equal(ReleaseOutcome.DrainTimedOut, outcome);
        Assert.Null(arbiter.GetCurrentOwner(Device));
        Assert.False(arbiter.IsCurrent(token));

        release.Set();
        Assert.True(await write);
        Assert.False(arbiter.TryExecuteWrite(token, () => { }));
        Assert.Equal(new OwnerId?[] { Embedded, null }, events);
    }

    [Fact]
    public async Task Preempt_WhenOldOwnerCallbackThrows_ReturnsOwnerDrainFailedWithoutNewToken()
    {
        var arbiter = new InProcessDeviceArbiter(TimeSpan.FromSeconds(1));
        var events = new List<OwnerId?>();
        arbiter.OwnershipChanged += (_, owner) => events.Add(owner);
        using var r1 = arbiter.RegisterOwner(new OwnerRegistration(Embedded, "内嵌宿主", OwnerPriority.EmbeddedHost,
            _ => throw new InvalidOperationException("drain boom")));
        using var r2 = arbiter.RegisterOwner(new OwnerRegistration(Standalone, "独立版", OwnerPriority.StandaloneApp));
        var oldToken = (await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200))).Token!.Value;

        var result = await arbiter.AcquireAsync(Device, Standalone, TimeSpan.FromMilliseconds(500));

        Assert.False(result.Succeeded);
        Assert.Null(result.Token);
        Assert.Null(result.CurrentOwner);
        Assert.Equal(AcquireFailureReason.OwnerDrainFailed, result.Reason);
        Assert.Null(arbiter.GetCurrentOwner(Device));
        Assert.False(arbiter.IsCurrent(oldToken));
        Assert.Equal(new OwnerId?[] { Embedded, null }, events);
        Assert.True((await arbiter.AcquireAsync(Device, Standalone, TimeSpan.FromMilliseconds(200))).Succeeded);
    }

    [Fact]
    public async Task Preempt_WhenOldOwnerCallbackHangs_ReturnsDrainTimedOutAndUnowned()
    {
        var arbiter = new InProcessDeviceArbiter(TimeSpan.FromMilliseconds(80));
        using var r1 = arbiter.RegisterOwner(new OwnerRegistration(Embedded, "内嵌宿主", OwnerPriority.EmbeddedHost,
            async ct => await Task.Delay(TimeSpan.FromSeconds(5), ct)));
        using var r2 = arbiter.RegisterOwner(new OwnerRegistration(Standalone, "独立版", OwnerPriority.StandaloneApp));
        Assert.True((await arbiter.AcquireAsync(Device, Embedded, TimeSpan.FromMilliseconds(200))).Succeeded);

        var result = await arbiter.AcquireAsync(Device, Standalone, TimeSpan.FromMilliseconds(80));

        Assert.False(result.Succeeded);
        Assert.Equal(AcquireFailureReason.DrainTimedOut, result.Reason);
        Assert.Null(result.Token);
        Assert.Null(arbiter.GetCurrentOwner(Device));
    }

    [Fact]
    public async Task Acquire_UnregisteredOwner_ReturnsOwnerNotRegistered()
    {
        var arbiter = new InProcessDeviceArbiter();
        var result = await arbiter.AcquireAsync(Device, new OwnerId("ghost"), TimeSpan.FromMilliseconds(100));

        Assert.False(result.Succeeded);
        Assert.Equal(AcquireFailureReason.OwnerNotRegistered, result.Reason);
        Assert.Null(result.Token);
        Assert.Null(result.CurrentOwner);

        Assert.Throws<ArgumentException>(() => new OwnerId(" "));
        Assert.Throws<ArgumentException>(() => arbiter.GetCurrentOwner(" "));
        Assert.Throws<ArgumentNullException>(() =>
            arbiter.TryExecuteWrite(new DeviceLeaseToken(Device, Embedded, 1, DateTimeOffset.UtcNow), null!));
    }
}
