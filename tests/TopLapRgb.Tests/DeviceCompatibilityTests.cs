using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Drivers.Tongfang.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class DeviceCompatibilityTests
{
    private const string LegacyJson =
        "{\"version\":1,\"dirty\":true,\"devicePath\":\"\\\\?\\\\hid#vid_048d&pid_600b\",\"vendorId\":1165,\"productId\":24587,"
        + "\"usagePage\":65283,\"usage\":1,\"interfaceNumber\":1,\"firmwareVersion\":34,\"lightingValid\":true,\"modeKind\":2,"
        + "\"effectCode\":2,\"speed\":5,\"brightness\":100,\"directionByte\":0,\"rawSpeedByte\":5,\"rawBrightnessByte\":50}";

    [Fact]
    public void DeviceLayoutMap_ResolvesProfileByDmiBoardAndSkipsMissingLayout()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!)!;
        string json = File.ReadAllText(Path.Combine(root, "devices.json"));
        bool HasLayout(string name) => File.Exists(TestLayouts.FindLayoutFile(name + ".json"));

        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(json, "MECHREVO CANGLONG Series-X6xR55xY", HasLayout));
        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(json, "MECHREVO YAOSHI Series-X6AR55xY", HasLayout));
        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(json, "MECHREVO CANGLONG Series-X6FR55xx", HasLayout));
        Assert.Equal("tongfang-gm5-ansi-85", DeviceLayoutMap.ResolveProfile(json, "Intel Corporation LAPKC71F", HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, "OTHER BOARD", HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, null, HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, "Intel Corporation LAPKC71F", _ => false));
        Assert.Null(DeviceLayoutMap.ResolveProfile("not json", "Intel Corporation LAPKC71F", HasLayout));
    }

    [Fact]
    public void RestoreStore_ReadsLegacyTongfangMarker()
    {
        using var scope = new TempMarkerScope();
        Directory.CreateDirectory(scope.StoreDirectory);
        File.WriteAllText(Path.Combine(scope.StoreDirectory, TongfangModeMarker.FileName), LegacyJson);
        var store = new TongfangRestoreMarkerStore();

        Assert.True(store.TryRead("hid:048D:600B:FF03:1", out var snapshot));

        Assert.NotNull(snapshot);
        Assert.Equal("tongfang-ite", snapshot!.DriverId);
        Assert.Equal("hid:048D:600B:FF03:1", snapshot.DeviceKey);
        Assert.Equal(1, snapshot.Version);
        using var payload = JsonDocument.Parse(snapshot.PayloadJson);
        Assert.True(payload.RootElement.GetProperty("lightingValid").GetBoolean());
        Assert.Equal(2, payload.RootElement.GetProperty("effectCode").GetInt32());
        Assert.Equal(50, payload.RootElement.GetProperty("rawBrightnessByte").GetInt32());
        Assert.Equal(34, payload.RootElement.GetProperty("firmwareVersion").GetInt32());
    }

    [Fact]
    public void RestoreStore_NewFormatRoundTrip_AndClearKeepsLegacyMarker()
    {
        using var scope = new TempMarkerScope();
        Directory.CreateDirectory(scope.StoreDirectory);
        var store = new TongfangRestoreMarkerStore();
        const string key = "hid:048D:600B:FF03:1";
        var written = new DeviceRestoreSnapshot(key, "tongfang-ite", "{\"effectCode\":3}", 2);

        Assert.True(store.Write(written));
        Assert.True(store.TryRead(key, out var read));
        Assert.Equal(written, read);

        string legacyPath = Path.Combine(scope.StoreDirectory, TongfangModeMarker.FileName);
        File.WriteAllText(legacyPath, LegacyJson);
        Assert.True(store.Clear(key));
        Assert.True(File.Exists(legacyPath));
        Assert.Empty(Directory.GetFiles(scope.StoreDirectory, "restore-*.json"));
        Assert.True(store.TryRead(key, out var afterClear));
        Assert.NotNull(afterClear);
        Assert.Equal("tongfang-ite", afterClear!.DriverId);
        Assert.Equal(1, afterClear.Version);
    }

    [Fact]
    public void LeaseProvider_UnsupportedKey_FailsWithoutLease()
    {
        var provider = new TongfangDeviceLeaseProvider("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));

        var wrongVendor = provider.TryAcquire(new DeviceKey("hid:1234:600B:FF03:1"), TimeSpan.FromMilliseconds(30));
        Assert.False(wrongVendor.Succeeded);
        Assert.Null(wrongVendor.Lease);
        Assert.NotEmpty(wrongVendor.Detail);

        var auxiliary = provider.TryAcquire(new DeviceKey("hid:048D:7001:FF03:1"), TimeSpan.FromMilliseconds(30));
        Assert.False(auxiliary.Succeeded);
        Assert.Null(auxiliary.Lease);

        var malformed = provider.TryAcquire(new DeviceKey("not-a-device-key"), TimeSpan.FromMilliseconds(30));
        Assert.False(malformed.Succeeded);
        Assert.Null(malformed.Lease);
    }

    [Fact]
    public void LeaseProvider_SupportedKey_ReturnsDisposableLease()
    {
        var provider = new TongfangDeviceLeaseProvider("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));
        var key = new DeviceKey("hid:048D:600B:FF03:1");

        var result = provider.TryAcquire(key, TimeSpan.FromMilliseconds(300));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Lease);
        var lease = result.Lease!;
        Assert.Equal(key, lease.Key);
        Assert.True(lease.IsHeld);
        lease.Dispose();
        Assert.False(lease.IsHeld);
        lease.Dispose();

        var again = provider.TryAcquire(key, TimeSpan.FromMilliseconds(300));
        Assert.True(again.Succeeded);
        again.Lease!.Dispose();
        Assert.False(again.Lease.IsHeld);
    }

    [Fact]
    public void HidChannel_WhenWriteUnreclaimed_IsAbandonedAndRejectsOpenAndWrite()
    {
        var native = new FakeHidNative
        {
            WriteFileResult = false, WriteFileError = 997,
            WaitDelay = true, CancelResult = false, CancelError = 5,
        };
        using var channel = new HidChannel(TongfangTestData.Descriptor(pid: 0x6003), native,
            new SafeFileHandle((IntPtr)0x1234, ownsHandle: false));

        Assert.False(channel.IsAbandoned);
        Assert.False(channel.Write(new byte[65]));
        Assert.True(channel.IsAbandoned);

        int writes = native.WritesIssued;
        Assert.False(channel.Open());
        Assert.False(channel.Write(new byte[65]));
        Assert.Equal(writes, native.WritesIssued);
        Assert.True(channel.IsAbandoned);
    }
}
