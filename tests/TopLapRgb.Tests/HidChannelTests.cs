using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

internal sealed class FakeHidNative : IHidNative
{
    private int _lastError;
    private long _next = 0x10000;

    public bool WriteFileResult { get; set; }
    public int WriteFileError { get; set; }
    public bool ReadFileResult { get; set; }
    public int ReadFileError { get; set; }
    public int ReadsIssued { get; private set; }
    public bool IoctlResult { get; set; }
    public int IoctlError { get; set; }
    public Queue<uint> WaitResults { get; } = new();
    public bool WaitDelay { get; set; }
    public bool CancelResult { get; set; }
    public int CancelError { get; set; }
    public bool GetResult { get; set; } = true;
    public int GetError { get; set; }
    public uint Transferred { get; set; } = 65;
    public int WritesIssued { get; private set; }
    public int CreateEventCalls { get; private set; }
    public int AllocBufferCalls { get; private set; }
    public int AllocOverlappedCalls { get; private set; }
    public int ResetEventCalls { get; private set; }
    public int ResetOverlappedCalls { get; private set; }
    public int SetOverlappedEventCalls { get; private set; }
    public List<IntPtr> ClosedEvents { get; } = new();
    public List<IntPtr> FreedBuffers { get; } = new();
    public List<IntPtr> FreedOverlaps { get; } = new();
    public List<byte[]> CopiedBuffers { get; } = new();
    public uint LastIoctlInSize { get; private set; }
    public bool LastIoctlInBufferWasNull { get; private set; }

    public IntPtr CreateEvent() { CreateEventCalls++; return (IntPtr)(_next++); }
    public void ResetEvent(IntPtr handle) => ResetEventCalls++;
    public bool CloseHandle(IntPtr handle) { ClosedEvents.Add(handle); return true; }
    public uint WaitForSingleObject(IntPtr handle, uint milliseconds)
    {
        if (WaitDelay) Thread.Sleep((int)milliseconds);
        return WaitResults.Count > 0 ? WaitResults.Dequeue() : 258u;
    }
    public bool CancelIoEx(SafeFileHandle file, IntPtr overlapped)
    {
        if (!CancelResult) _lastError = CancelError;
        return CancelResult;
    }
    public bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped, out uint transferred, bool wait)
    {
        if (!GetResult) { _lastError = GetError; transferred = 0; return false; }
        transferred = Transferred;
        return true;
    }
    public bool WriteFile(SafeFileHandle file, IntPtr buffer, uint bytesToWrite, out uint written, IntPtr overlapped)
    {
        WritesIssued++;
        if (!WriteFileResult) { _lastError = WriteFileError; written = 0; return false; }
        written = (uint)bytesToWrite;
        return true;
    }
    public bool ReadFile(SafeFileHandle file, IntPtr buffer, uint bytesToRead, out uint read, IntPtr overlapped)
    {
        ReadsIssued++;
        if (!ReadFileResult) { _lastError = ReadFileError; read = 0; return false; }
        read = (uint)bytesToRead;
        return true;
    }
    public bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr inBuffer, uint inSize, IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped)
    {
        LastIoctlInSize = inSize;
        LastIoctlInBufferWasNull = inBuffer == IntPtr.Zero;
        if (!IoctlResult) { _lastError = IoctlError; returned = 0; return false; }
        returned = outSize;
        return true;
    }
    public IntPtr AllocBuffer(int size) { AllocBufferCalls++; return (IntPtr)(_next++); }
    public void FreeBuffer(IntPtr buffer) => FreedBuffers.Add(buffer);
    public IntPtr AllocOverlapped() { AllocOverlappedCalls++; return (IntPtr)(_next++); }
    public void FreeOverlapped(IntPtr overlapped) => FreedOverlaps.Add(overlapped);
    public void ResetOverlapped(IntPtr overlapped) => ResetOverlappedCalls++;
    public void SetOverlappedEvent(IntPtr overlapped, IntPtr evt) => SetOverlappedEventCalls++;
    public void CopyToBuffer(byte[] source, IntPtr dest, int length)
    {
        var copy = new byte[length];
        Array.Copy(source, copy, length);
        CopiedBuffers.Add(copy);
    }
    public void CopyFromBuffer(IntPtr source, byte[] dest, int length) => Array.Clear(dest, 0, dest.Length);
    public int GetLastWin32Error() => _lastError;
}

internal sealed class FakeHidInspectNative : IHidInspectNative
{
    public List<uint> Accesses { get; } = new();
    public bool RejectReadWrite { get; set; }
    public bool FailIdentity { get; set; }
    public bool FailCaps { get; set; }
    public ushort VendorId { get; set; } = 0x048D;
    public ushort ProductId { get; set; } = 0x6001;
    public ushort VersionNumber { get; set; } = 0x0002;
    public string? ProductString { get; set; }
    public Dictionary<uint, string?> RegistryStrings { get; } = new();

    public SafeFileHandle Open(string path, uint access)
    {
        Accesses.Add(access);
        return access == 0 || !RejectReadWrite
            ? new SafeFileHandle((IntPtr)0x1234, ownsHandle: false)
            : new SafeFileHandle(new IntPtr(-1), ownsHandle: false);
    }

    public bool TryGetIdentity(SafeFileHandle handle, out ushort vendorId, out ushort productId, out ushort versionNumber)
    {
        vendorId = FailIdentity ? (ushort)0 : VendorId;
        productId = FailIdentity ? (ushort)0 : ProductId;
        versionNumber = FailIdentity ? (ushort)0 : VersionNumber;
        return !FailIdentity;
    }

    public bool TryGetCaps(SafeFileHandle handle, out Native.HidpCaps caps)
    {
        caps = FailCaps ? default : new Native.HidpCaps
        {
            UsagePage = 0xFF03,
            Usage = 1,
            OutputReportByteLength = 65,
            FeatureReportByteLength = 9,
        };
        return !FailCaps;
    }

    public string? TryGetProductString(SafeFileHandle handle) => ProductString;

    public string? TryGetRegistryProperty(IntPtr deviceInfoSet, ref Native.SpDeviceInfoData deviceInfo, uint property) =>
        RegistryStrings.TryGetValue(property, out string? value) ? value : null;
}

public class HidChannelTests
{
    private static HidChannel Create(FakeHidNative native) =>
        new(TongfangTestData.Descriptor(pid: 0x6003), native, new SafeFileHandle((IntPtr)0x1234, ownsHandle: false));

    [Fact]
    public void Write_WhenCancelDeniedAndIrpNeverCompletes_IsBoundedAndLeaksResources()
    {
        var native = new FakeHidNative
        {
            WriteFileResult = false, WriteFileError = 997,
            WaitDelay = true, CancelResult = false, CancelError = 5,
        };
        using var channel = Create(native);
        var sw = Stopwatch.StartNew();
        Assert.False(channel.Write(new byte[65]));
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 1000, $"elapsed {sw.ElapsedMilliseconds}ms");
        Assert.Equal(5, channel.LastError);
        Assert.True(channel.IsAbandoned);
        Assert.False(channel.Open());
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);

        int writes = native.WritesIssued;
        Assert.False(channel.Write(new byte[65]));
        Assert.Equal(writes, native.WritesIssued);

        var dispose = Stopwatch.StartNew();
        channel.Dispose();
        channel.Dispose();
        dispose.Stop();
        Assert.True(dispose.ElapsedMilliseconds < 500);
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
    }

    [Fact]
    public void Write_WhenCancelNotFoundAndIrpNeverCompletes_LeaksResources()
    {
        var native = new FakeHidNative
        {
            WriteFileResult = false, WriteFileError = 997,
            CancelResult = false, CancelError = 1168,
        };
        using var channel = Create(native);
        Assert.False(channel.Write(new byte[65]));
        Assert.True(channel.IsAbandoned);
        Assert.False(channel.Open());
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
        channel.Dispose();
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
    }

    [Fact]
    public void Feature_WhenCancelDeniedButIrpCompletesLater_KeepsResourcesForReuse()
    {
        var native = new FakeHidNative
        {
            IoctlResult = false, IoctlError = 997,
            CancelResult = false, CancelError = 5,
            GetResult = false, GetError = 995,
        };
        native.WaitResults.Enqueue(258);
        native.WaitResults.Enqueue(0);
        using var channel = Create(native);
        Assert.False(channel.SetFeature(new byte[9]));
        Assert.Equal(1460, channel.LastError);
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
        channel.Dispose();
        Assert.Single(native.FreedOverlaps);
        Assert.Single(native.FreedBuffers);
        Assert.Single(native.ClosedEvents);
    }

    [Fact]
    public void Write_WhenCompletedNormally_ReturnsTrueAndReusesResources()
    {
        var native = new FakeHidNative { WriteFileResult = true, Transferred = 65 };
        using var channel = Create(native);
        Assert.True(channel.Write(new byte[65]));
        Assert.Equal(1, native.CreateEventCalls);
        Assert.Equal(1, native.AllocBufferCalls);
        Assert.Equal(1, native.AllocOverlappedCalls);
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
        channel.Dispose();
        Assert.Single(native.FreedOverlaps);
        Assert.Single(native.FreedBuffers);
        Assert.Single(native.ClosedEvents);
    }

    [Fact]
    public void Write_WhenImmediateFailure_ReturnsFalseAndKeepsResourcesForReuse()
    {
        var native = new FakeHidNative { WriteFileResult = false, WriteFileError = 87 };
        using var channel = Create(native);
        Assert.False(channel.Write(new byte[65]));
        Assert.Equal(87, channel.LastError);
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
        channel.Dispose();
        Assert.Single(native.FreedOverlaps);
        Assert.Single(native.FreedBuffers);
        Assert.Single(native.ClosedEvents);
    }

    [Fact]
    public void GetFeature_KeepsReportIdInOutputBufferWithoutInputBuffer()
    {
        var native = new FakeHidNative { IoctlResult = true, Transferred = 9 };
        using var channel = Create(native);
        var report = new byte[9];
        report[0] = 0x06;
        Assert.True(channel.GetFeature(report));
        Assert.True(native.LastIoctlInBufferWasNull);
        Assert.Equal(0u, native.LastIoctlInSize);
        Assert.Contains(native.CopiedBuffers, b => b.Length == 9 && b[0] == 0x06 && b.Skip(1).All(v => v == 0));
    }

    [Fact]
    public void GetFeature_WhenDriverReturnsPayloadLengthOnly_Succeeds()
    {
        var native = new FakeHidNative { IoctlResult = true, Transferred = 8 };
        using var channel = Create(native);
        Assert.True(channel.GetFeature(new byte[9]));
        Assert.Equal(0, channel.LastError);
    }

    [Fact]
    public void Write_WhenCancelFailsWithoutErrorCode_FallsBackToTimeoutAndLeaksResources()
    {
        var native = new FakeHidNative
        {
            WriteFileResult = false, WriteFileError = 997,
            CancelResult = false, CancelError = 0,
        };
        using var channel = Create(native);
        Assert.False(channel.Write(new byte[65]));
        Assert.Equal(1460, channel.LastError);
        Assert.True(channel.IsAbandoned);
        Assert.False(channel.Open());
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
    }

    [Fact]
    public void Write_MultipleCalls_ReusesSingleNativeAllocationAndResetsEventEachIo()
    {
        var native = new FakeHidNative { WriteFileResult = true, Transferred = 65 };
        using var channel = Create(native);
        Assert.True(channel.Write(new byte[65]));
        Assert.True(channel.Write(new byte[65]));
        Assert.True(channel.Write(new byte[65]));
        Assert.Equal(1, native.CreateEventCalls);
        Assert.Equal(1, native.AllocBufferCalls);
        Assert.Equal(1, native.AllocOverlappedCalls);
        Assert.Equal(3, native.ResetEventCalls);
        Assert.Equal(3, native.ResetOverlappedCalls);
        Assert.Equal(3, native.SetOverlappedEventCalls);
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
        channel.Dispose();
        Assert.Single(native.FreedOverlaps);
        Assert.Single(native.FreedBuffers);
        Assert.Single(native.ClosedEvents);
    }

    [Fact]
    public void Feature_MultipleCalls_ReusesBuffersAndResetsEventEachIo()
    {
        var native = new FakeHidNative { IoctlResult = true, Transferred = 9 };
        using var channel = Create(native);
        Assert.True(channel.SetFeature(new byte[9]));
        Assert.True(channel.SetFeature(new byte[9]));
        Assert.True(channel.GetFeature(new byte[9]));
        Assert.Equal(1, native.CreateEventCalls);
        Assert.Equal(1, native.AllocOverlappedCalls);
        Assert.Equal(2, native.AllocBufferCalls);
        Assert.Equal(3, native.ResetEventCalls);
        Assert.Equal(3, native.ResetOverlappedCalls);
        Assert.Equal(3, native.SetOverlappedEventCalls);
        channel.Dispose();
        Assert.Equal(2, native.FreedBuffers.Count);
        Assert.Single(native.FreedOverlaps);
        Assert.Single(native.ClosedEvents);
    }

    [Fact]
    public void TryInspect_WhenReadWriteOpenFails_FallsBackToZeroAccessAndReturnsDescriptor()
    {
        var native = new FakeHidInspectNative { RejectReadWrite = true };
        string path = @"\\?\hid#vid_048d&pid_6001&mi_01#7&1234&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";

        Assert.True(HidEnumerator.TryInspect(path, 0x048D, native, out var descriptor));
        Assert.Equal([0xC0000000u, 0u], native.Accesses);
        Assert.Equal((ushort)0x048D, descriptor.VendorId);
        Assert.Equal((ushort)0x6001, descriptor.ProductId);
        Assert.Equal((ushort)0xFF03, descriptor.UsagePage);
        Assert.Equal((ushort)1, descriptor.Usage);
        Assert.Equal(1, descriptor.InterfaceNumber);
        Assert.Equal((ushort)65, descriptor.OutputReportLength);
        Assert.Equal((ushort)9, descriptor.FeatureReportLength);
        Assert.Equal((ushort)0x0002, descriptor.VersionNumber);
        Assert.Equal(path, descriptor.Path);
    }

    [Fact]
    public void TryInspect_WhenReadWriteOpenSucceeds_UsesSingleOpen()
    {
        var native = new FakeHidInspectNative { RejectReadWrite = false };
        Assert.True(HidEnumerator.TryInspect(@"\\?\hid#vid_048d&pid_6001&mi_00#test", 0, native, out _));
        Assert.Equal([0xC0000000u], native.Accesses);
    }

    [Fact]
    public void TryInspect_VendorFilterZero_AcceptsForeignVendorWhileNonZeroRejects()
    {
        var native = new FakeHidInspectNative { VendorId = 0x1234, ProductId = 0x0001 };
        Assert.False(HidEnumerator.TryInspect(@"\\?\hid#vid_1234&pid_0001&mi_00#test", 0x048D, native, out _));
        Assert.True(HidEnumerator.TryInspect(@"\\?\hid#vid_1234&pid_0001&mi_00#test", 0, native, out var descriptor));
        Assert.Equal((ushort)0x1234, descriptor.VendorId);
        Assert.Equal((ushort)0x0001, descriptor.ProductId);
    }

    [Fact]
    public void TryInspect_PrefersProductStringThenFriendlyNameThenDeviceDesc()
    {
        const string path = @"\\?\hid#vid_048d&pid_6001&mi_00#test";
        var native = new FakeHidInspectNative
        {
            ProductString = "  Board Keyboard  ",
            RegistryStrings =
            {
                [0x0000000E] = "Friendly Keyboard",
                [0x00000000] = "Desc Keyboard",
            },
        };
        IntPtr set = new(0x1234);
        Assert.True(HidEnumerator.TryInspect(path, 0x048D, native, out var first, set));
        Assert.Equal("Board Keyboard", first.DeviceName);

        native.ProductString = "HID-compliant device";
        Assert.True(HidEnumerator.TryInspect(path, 0x048D, native, out var second, set));
        Assert.Equal("Friendly Keyboard", second.DeviceName);

        native.RegistryStrings[0x0000000E] = "USB Input Device";
        Assert.True(HidEnumerator.TryInspect(path, 0x048D, native, out var third, set));
        Assert.Equal("Desc Keyboard", third.DeviceName);

        Assert.Null(HidEnumerator.CleanDeviceName("hId-CoMpLiAnT DeViCe"));
        Assert.Null(HidEnumerator.CleanDeviceName("hid-compliant game controller"));
        Assert.Null(HidEnumerator.CleanDeviceName("  "));
        Assert.Equal("Custom Pad", HidEnumerator.CleanDeviceName("  Custom Pad  "));
    }

    [Fact]
    public void GetFeature_WhenDriverReturnsZeroBytes_FailsAndKeepsResourcesForReuse()
    {
        var native = new FakeHidNative { IoctlResult = true, Transferred = 0 };
        using var channel = Create(native);
        Assert.False(channel.GetFeature(new byte[9]));
        Assert.Equal(996, channel.LastError);
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
        channel.Dispose();
        Assert.Single(native.FreedOverlaps);
        Assert.Single(native.FreedBuffers);
        Assert.Single(native.ClosedEvents);
    }

    [Fact]
    public void GetFeature_WhenDriverReturnsMoreThanBuffer_FailsAndKeepsResourcesForReuse()
    {
        var native = new FakeHidNative { IoctlResult = true, Transferred = 10 };
        using var channel = Create(native);
        Assert.False(channel.GetFeature(new byte[9]));
        Assert.Empty(native.FreedOverlaps);
        Assert.Empty(native.FreedBuffers);
        Assert.Empty(native.ClosedEvents);
        channel.Dispose();
        Assert.Single(native.FreedOverlaps);
        Assert.Single(native.FreedBuffers);
        Assert.Single(native.ClosedEvents);
    }
}
