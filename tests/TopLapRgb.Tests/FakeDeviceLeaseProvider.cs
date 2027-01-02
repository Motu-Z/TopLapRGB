using TopLapRgb.Core;

namespace TopLapRgb.Tests;

/// <summary>租约提供方假体：可模拟占用与释放，计数申请与归还次数。</summary>
internal sealed class FakeDeviceLeaseProvider : IDeviceLeaseProvider
{
    private int _acquireCalls;
    private int _releases;

    public bool Busy { get; set; }
    public int AcquireCalls => _acquireCalls;
    public int Releases => _releases;
    public List<string> AcquiredKeys { get; } = [];

    public DeviceLeaseAcquireResult TryAcquire(DeviceKey key, TimeSpan wait)
    {
        Interlocked.Increment(ref _acquireCalls);
        if (Busy) return new DeviceLeaseAcquireResult(false, null, "设备租约获取失败（被占用）");
        AcquiredKeys.Add(key.Value);
        return new DeviceLeaseAcquireResult(true, new FakeLease(key, this), "");
    }

    private sealed class FakeLease : IDeviceLease
    {
        private readonly FakeDeviceLeaseProvider _owner;

        public FakeLease(DeviceKey key, FakeDeviceLeaseProvider owner)
        {
            Key = key;
            _owner = owner;
        }

        public DeviceKey Key { get; }

        public bool IsHeld => true;

        public void Dispose() => Interlocked.Increment(ref _owner._releases);
    }
}
