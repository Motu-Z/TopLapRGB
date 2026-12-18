namespace TopLapRgb.Core;

/// <summary>厂商无关的设备键，格式约定为 hid:&lt;VID&gt;:&lt;PID&gt;:&lt;UsagePage&gt;:&lt;Interface&gt;。</summary>
public readonly record struct DeviceKey
{
    public DeviceKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("DeviceKey 不能为空", nameof(value));
        Value = value;
    }

    public string Value { get; }

    public bool Equals(DeviceKey other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
}

public interface IDeviceLease : IDisposable
{
    DeviceKey Key { get; }
    bool IsHeld { get; }
}

public sealed record DeviceLeaseAcquireResult(bool Succeeded, IDeviceLease? Lease, string Detail);

public interface IDeviceLeaseProvider
{
    DeviceLeaseAcquireResult TryAcquire(DeviceKey key, TimeSpan wait);
}

public sealed record DeviceRestoreSnapshot(string DeviceKey, string DriverId, string PayloadJson, int Version = 1);

public interface IRestoreMarkerStore
{
    bool TryRead(string deviceKey, out DeviceRestoreSnapshot? snapshot);
    bool Write(DeviceRestoreSnapshot snapshot);
    bool Clear(string deviceKey);
}
