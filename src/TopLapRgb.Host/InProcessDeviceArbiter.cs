using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>进程内设备写入权仲裁：按设备维护唯一持有者，令牌失效后写入立即被拒。</summary>
public sealed class InProcessDeviceArbiter : IDeviceArbiter
{
    private static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan MaxDrainTimeout = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly Dictionary<OwnerId, OwnerRegistration> _owners = new();
    private readonly Dictionary<string, DeviceState> _devices = new(StringComparer.Ordinal);
    private readonly TimeSpan _drainTimeout;

    public InProcessDeviceArbiter(TimeSpan? drainTimeout = null)
    {
        _drainTimeout = drainTimeout is { } value && value > TimeSpan.Zero && value <= MaxDrainTimeout
            ? value
            : DefaultDrainTimeout;
    }

    public event Action<string, OwnerId?>? OwnershipChanged;

    public IDisposable RegisterOwner(OwnerRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ValidateOwner(registration.Id);
        lock (_gate)
        {
            if (_owners.ContainsKey(registration.Id))
                throw new InvalidOperationException("owner 已注册：" + registration.Id.Value);
            _owners.Add(registration.Id, registration);
        }
        return new RegistrationHandle(this, registration);
    }

    public async ValueTask<LeaseAcquireResult> AcquireAsync(
        string deviceKey, OwnerId owner, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ValidateKey(deviceKey);
        ValidateOwner(owner);
        cancellationToken.ThrowIfCancellationRequested();
        if (timeout < TimeSpan.Zero) timeout = TimeSpan.Zero;
        DateTime deadline = DateTime.UtcNow + timeout;
        DeviceState device = GetOrCreateDevice(deviceKey);
        if (!await device.Operations.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
            return Failure(AcquireFailureReason.DrainTimedOut, "等待设备交接超时", SnapshotOwner(device));
        try
        {
            OwnerRegistration? registration;
            OwnerId? currentOwner;
            DeviceLeaseToken? currentToken;
            OwnerPriority? currentPriority;
            lock (_gate)
            {
                _owners.TryGetValue(owner, out registration);
                currentOwner = device.Owner;
                currentToken = device.Token;
                currentPriority = device.Priority;
            }
            if (registration == null)
                return Failure(AcquireFailureReason.OwnerNotRegistered, "owner 未注册", currentOwner);
            if (currentOwner is { } holder)
            {
                if (holder == owner)
                    return new LeaseAcquireResult(true, currentToken, owner, AcquireFailureReason.None, "");
                if (registration.Priority < (currentPriority ?? OwnerPriority.LegacyFallback))
                    return Failure(AcquireFailureReason.HeldByHigherPriority, "设备由更高优先级持有", holder);
                if (registration.Priority == (currentPriority ?? OwnerPriority.LegacyFallback))
                    return Failure(AcquireFailureReason.HeldBySamePriority, "设备由同优先级持有", holder);
            }

            long generation;
            lock (_gate)
            {
                generation = ++device.Generation;
                device.Owner = null;
                device.Token = null;
                device.Priority = null;
            }

            if (currentOwner is { } oldOwner)
            {
                OwnerRegistration? oldRegistration;
                lock (_gate)
                {
                    _owners.TryGetValue(oldOwner, out oldRegistration);
                }
                HandoffFailure? handoff;
                try
                {
                    handoff = await DrainAndReleaseAsync(device, oldRegistration, deadline, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    RaiseOwnershipChanged(deviceKey, null);
                    throw;
                }
                if (handoff != null)
                {
                    RaiseOwnershipChanged(deviceKey, null);
                    return Failure(handoff.Reason, handoff.Detail, null);
                }
            }

            var token = new DeviceLeaseToken(deviceKey, owner, generation, DateTimeOffset.UtcNow);
            lock (_gate)
            {
                device.Owner = owner;
                device.Token = token;
                device.Priority = registration.Priority;
            }
            RaiseOwnershipChanged(deviceKey, owner);
            return new LeaseAcquireResult(true, token, owner, AcquireFailureReason.None, "");
        }
        finally
        {
            device.Operations.Release();
        }
    }

    public async ValueTask<ReleaseOutcome> ReleaseAsync(DeviceLeaseToken token, CancellationToken cancellationToken = default)
    {
        ValidateToken(token);
        cancellationToken.ThrowIfCancellationRequested();
        DeviceState device = GetOrCreateDevice(token.DeviceKey);
        DateTime deadline = DateTime.UtcNow + _drainTimeout;
        if (!await device.Operations.WaitAsync(_drainTimeout, cancellationToken).ConfigureAwait(false))
            return ReleaseOutcome.DrainTimedOut;
        try
        {
            OwnerRegistration? oldRegistration = null;
            lock (_gate)
            {
                if (device.Owner is not { } owner) return ReleaseOutcome.StaleToken;
                if (owner != token.Owner) return ReleaseOutcome.NotOwner;
                if (device.Generation != token.Generation) return ReleaseOutcome.StaleToken;
                _owners.TryGetValue(owner, out oldRegistration);
                device.Generation++;
                device.Owner = null;
                device.Token = null;
                device.Priority = null;
            }

            HandoffFailure? handoff;
            try
            {
                handoff = await DrainAndReleaseAsync(device, oldRegistration, deadline, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                RaiseOwnershipChanged(token.DeviceKey, null);
                throw;
            }
            RaiseOwnershipChanged(token.DeviceKey, null);
            if (handoff == null) return ReleaseOutcome.Released;
            return handoff.Reason == AcquireFailureReason.OwnerDrainFailed
                ? ReleaseOutcome.OwnerDrainFailed
                : ReleaseOutcome.DrainTimedOut;
        }
        finally
        {
            device.Operations.Release();
        }
    }

    public bool IsCurrent(DeviceLeaseToken token)
    {
        ValidateToken(token);
        lock (_gate)
        {
            if (!_devices.TryGetValue(token.DeviceKey, out var device)) return false;
            return device.Owner is { } owner && owner == token.Owner && device.Generation == token.Generation;
        }
    }

    public bool TryExecuteWrite(DeviceLeaseToken token, Action writeAction)
    {
        ArgumentNullException.ThrowIfNull(writeAction);
        ValidateToken(token);
        DeviceState? device;
        lock (_gate)
        {
            if (!_devices.TryGetValue(token.DeviceKey, out device)) return false;
            if (device.Owner is not { } owner || owner != token.Owner) return false;
            if (device.Generation != token.Generation) return false;
            Interlocked.Increment(ref device.InFlight);
            if (device.InFlight == 1)
                device.Drained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            writeAction();
            return true;
        }
        finally
        {
            lock (_gate)
            {
                if (Interlocked.Decrement(ref device.InFlight) == 0)
                    device.Drained.TrySetResult(true);
            }
        }
    }

    public OwnerId? GetCurrentOwner(string deviceKey)
    {
        ValidateKey(deviceKey);
        lock (_gate)
        {
            return _devices.TryGetValue(deviceKey, out var device) ? device.Owner : null;
        }
    }

    private async ValueTask<HandoffFailure?> DrainAndReleaseAsync(
        DeviceState device, OwnerRegistration? oldRegistration, DateTime deadline, CancellationToken cancellationToken)
    {
        if (!await WaitDrainedAsync(device, Remaining(deadline), cancellationToken).ConfigureAwait(false))
            return new HandoffFailure(AcquireFailureReason.DrainTimedOut, "等待在途写入结束超时");
        if (oldRegistration?.OnDrainAndReleaseAsync is not { } callback) return null;
        TimeSpan remaining = Remaining(deadline);
        if (remaining <= TimeSpan.Zero)
            return new HandoffFailure(AcquireFailureReason.DrainTimedOut, "等待旧持有方释放超时");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(remaining);
        try
        {
            await callback(cts.Token).WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (TimeoutException)
        {
            return new HandoffFailure(AcquireFailureReason.DrainTimedOut, "旧持有方释放回调超时");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new HandoffFailure(AcquireFailureReason.DrainTimedOut, "旧持有方释放回调超时");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new HandoffFailure(AcquireFailureReason.OwnerDrainFailed, "旧持有方释放回调异常：" + ex.Message);
        }
    }

    private async ValueTask<bool> WaitDrainedAsync(DeviceState device, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task drained;
        lock (_gate)
        {
            if (device.InFlight == 0) return true;
            drained = device.Drained.Task;
        }
        try
        {
            await drained.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private DeviceState GetOrCreateDevice(string deviceKey)
    {
        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceKey, out var device))
            {
                device = new DeviceState();
                _devices.Add(deviceKey, device);
            }
            return device;
        }
    }

    private OwnerId? SnapshotOwner(DeviceState device)
    {
        lock (_gate)
        {
            return device.Owner;
        }
    }

    private void RaiseOwnershipChanged(string deviceKey, OwnerId? owner) => OwnershipChanged?.Invoke(deviceKey, owner);

    private static TimeSpan Remaining(DateTime deadline)
    {
        TimeSpan remaining = deadline - DateTime.UtcNow;
        return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
    }

    private static LeaseAcquireResult Failure(AcquireFailureReason reason, string detail, OwnerId? currentOwner) =>
        new(false, null, currentOwner, reason, detail);

    private static void ValidateKey(string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) throw new ArgumentException("deviceKey 不能为空", nameof(deviceKey));
    }

    private static void ValidateOwner(OwnerId owner)
    {
        if (string.IsNullOrWhiteSpace(owner.Value)) throw new ArgumentException("OwnerId 不能为空", nameof(owner));
    }

    private static void ValidateToken(DeviceLeaseToken token)
    {
        ValidateKey(token.DeviceKey);
        ValidateOwner(token.Owner);
    }

    private void Unregister(OwnerRegistration registration)
    {
        lock (_gate)
        {
            if (_owners.TryGetValue(registration.Id, out var existing) && ReferenceEquals(existing, registration))
                _owners.Remove(registration.Id);
        }
    }

    private sealed class RegistrationHandle(InProcessDeviceArbiter arbiter, OwnerRegistration registration) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) arbiter.Unregister(registration);
        }
    }

    private sealed class DeviceState
    {
        public SemaphoreSlim Operations { get; } = new(1, 1);
        public OwnerId? Owner;
        public DeviceLeaseToken? Token;
        public OwnerPriority? Priority;
        public long Generation;
        public int InFlight;
        public TaskCompletionSource<bool> Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record HandoffFailure(AcquireFailureReason Reason, string Detail);
}
