namespace TopLapRgb.Core;

public readonly record struct OwnerId
{
    public OwnerId(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("OwnerId 不能为空", nameof(value));
        Value = value;
    }

    public string Value { get; }
}

public enum OwnerPriority
{
    LegacyFallback = 10,
    EmbeddedHost = 50,
    StandaloneApp = 60,
    RecoveryGuard = 90,
    ManualOverride = 100
}

public readonly record struct DeviceLeaseToken(
    string DeviceKey, OwnerId Owner, long Generation, DateTimeOffset AcquiredUtc);

public enum AcquireFailureReason
{
    None,
    OwnerNotRegistered,
    HeldByHigherPriority,
    HeldBySamePriority,
    CrossProcessBusy,
    DeviceFaultedOrAbandoned,
    OwnerDrainFailed,
    DrainTimedOut
}

public sealed record LeaseAcquireResult(
    bool Succeeded, DeviceLeaseToken? Token, OwnerId? CurrentOwner,
    AcquireFailureReason Reason, string Detail);

public sealed record OwnerRegistration(
    OwnerId Id, string DisplayName, OwnerPriority Priority,
    Func<CancellationToken, Task>? OnDrainAndReleaseAsync = null);

public enum ReleaseOutcome
{
    Released,
    StaleToken,
    NotOwner,
    OwnerDrainFailed,
    DrainTimedOut
}

public interface IDeviceArbiter
{
    IDisposable RegisterOwner(OwnerRegistration registration);

    ValueTask<LeaseAcquireResult> AcquireAsync(
        string deviceKey, OwnerId owner, TimeSpan timeout, CancellationToken cancellationToken = default);

    ValueTask<ReleaseOutcome> ReleaseAsync(DeviceLeaseToken token, CancellationToken cancellationToken = default);

    bool IsCurrent(DeviceLeaseToken token);

    bool TryExecuteWrite(DeviceLeaseToken token, Action writeAction);

    OwnerId? GetCurrentOwner(string deviceKey);

    event Action<string, OwnerId?>? OwnershipChanged;
}
