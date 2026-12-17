using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang.Hid;

namespace TopLapRgb.Drivers.Tongfang;

public interface IEcByteReader
{
    bool TryReadByte(int address, out byte value);
}

public sealed class AcpiDriverEcReader : IEcByteReader
{
    private const uint GenericReadWrite = 0xC0000000;
    private const uint FileShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint IoctlEcRead = 0x9C40A488;

    public bool TryReadByte(int address, out byte value)
    {
        value = 0;
        if (address < 0 || address > ushort.MaxValue) return false;
        try
        {
            using var handle = CreateFileW("\\\\.\\ACPIDriver", GenericReadWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid) return false;
            byte[] input = BitConverter.GetBytes((uint)address);
            byte[] output = new byte[4];
            if (!DeviceIoControl(handle, IoctlEcRead, input, 4, output, 4, out _, IntPtr.Zero)) return false;
            value = (byte)BitConverter.ToUInt32(output, 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}

public sealed class TongfangProbeResult : IDisposable
{
    public bool Found { get; init; }
    public HwCapability LedCapability { get; init; }
    public HardwareCapabilityReport Capabilities { get; init; } = new(HwCapability.PerKey, false, false, false, false);
    public FirmwareState Firmware { get; init; } = new(false, false, false, null, Array.Empty<FirmwarePreset>());
    public TongfangChannels Channels { get; init; } = new(Array.Empty<HidDeviceDescriptor>(), false, false, false, false, Array.Empty<HidDeviceDescriptor>());
    public byte? IteCapabilityByte { get; init; }
    public TongfangKeyboard? Keyboard { get; init; }
    public string Detail { get; init; } = "";
    public string? Failure { get; init; }

    public void Dispose() => Keyboard?.Dispose();
}

public static class TongfangProbe
{
    private const int EcSupportByte2 = 1894;

    public static TongfangProbeResult Probe(TongfangChannels? channels = null, IEcByteReader? ec = null, string? biosProject = null,
        Func<HidDeviceDescriptor, IHidChannel>? openChannel = null)
    {
        channels ??= TongfangChannelInspector.Inspect(HidEnumerator.Enumerate(TongfangIds.VendorId));
        byte? iteByte = TryReadIteCapabilityByte(channels);
        if (channels.PerKeyCandidates.Count > 0)
        {
            var descriptor = channels.PerKeyCandidates[0];
            var channel = openChannel != null ? openChannel(descriptor) : new HidChannel(descriptor);
            if (TongfangKeyboard.TryCreate(channel, channels, out var keyboard, out string failure) && keyboard != null)
            {
                string detail = $"逐键 HID {descriptor} · 固件版本 0x{keyboard.FirmwareVersion:X2}";
                if (iteByte is byte raw)
                {
                    detail += IteLightingCapability.TryDecode(raw, biosProject, out var cap)
                        ? $" · ITE 0xA2=0x{raw:X2} 灯带={cap.Lightbar} 铰链={cap.Hinge} Logo={cap.AnyLogo}"
                        : $" · ITE 0xA2=0x{raw:X2}";
                    if (IteLightingCapability.NormalizeFamily(biosProject) == null && raw > 0) detail += "（项目码未知，仅原始能力字节）";
                }
                return new TongfangProbeResult
                {
                    Found = true,
                    LedCapability = HwCapability.PerKey,
                    Capabilities = keyboard.Capabilities,
                    Firmware = keyboard.State,
                    Channels = channels,
                    IteCapabilityByte = iteByte,
                    Keyboard = keyboard,
                    Detail = detail,
                };
            }
            channel.Dispose();
            return new TongfangProbeResult
            {
                Found = true,
                LedCapability = HwCapability.PerKey,
                Capabilities = new HardwareCapabilityReport(HwCapability.PerKey, false, false, false, false),
                Firmware = new FirmwareState(false, false, false, null, Array.Empty<FirmwarePreset>()),
                Channels = channels,
                IteCapabilityByte = iteByte,
                Detail = $"逐键 HID {descriptor} 打开/握手失败",
                Failure = failure,
            };
        }

        if (channels.FourZone)
        {
            return new TongfangProbeResult
            {
                Found = true,
                LedCapability = HwCapability.FourZone,
                Capabilities = new HardwareCapabilityReport(HwCapability.FourZone, false, false, false, false),
                Channels = channels,
                IteCapabilityByte = iteByte,
                Detail = "未发现逐键 HID，检测到四分区 HID 通道（PID CE00 / UsagePage FF12）",
            };
        }

        if (ec != null && ec.TryReadByte(EcSupportByte2, out byte support) && (support & 0x04) != 0)
        {
            return new TongfangProbeResult
            {
                Found = true,
                LedCapability = HwCapability.OneZone,
                Capabilities = new HardwareCapabilityReport(HwCapability.OneZone, false, false, false, false),
                Channels = channels,
                IteCapabilityByte = iteByte,
                Detail = "未发现逐键 HID，EC 0x766 bit2=1 判定为单分区灯控",
            };
        }

        return new TongfangProbeResult
        {
            Found = false,
            LedCapability = HwCapability.PerKey,
            Channels = channels,
            IteCapabilityByte = iteByte,
            Detail = channels.HasAuxiliary ? "仅检测到 ITE 灯带/辅助通道，无键盘灯控通道" : "未检测到同方 ITE 键盘灯控通道",
        };
    }

    public static byte? TryReadIteCapabilityByte(TongfangChannels channels)
    {
        foreach (var desc in channels.AuxiliaryDevices)
        {
            if (desc.ProductId != TongfangIds.LightbarProductId || desc.Usage != TongfangIds.LightbarUsage) continue;
            using var channel = new HidChannel(desc);
            if (!channel.Open()) continue;
            if (!channel.SetFeature(FirmwareCodec.ReadIteCapabilityRequest())) continue;
            Thread.Sleep(1);
            var response = new byte[TongfangIds.FeatureReportLength];
            if (channel.GetFeature(response)) return response[2];
        }
        return null;
    }
}

public sealed class TongfangDeviceLease : IDisposable
{
    private Mutex? _mutex;

    private TongfangDeviceLease(Mutex mutex) => _mutex = mutex;

    public static bool TryAcquire(string name, TimeSpan wait, out TongfangDeviceLease? lease, out string message)
    {
        lease = null;
        message = "";
        Mutex? mutex = null;
        try
        {
            try
            {
                mutex = new Mutex(false, "Global\\" + name);
            }
            catch (UnauthorizedAccessException)
            {
                mutex = new Mutex(false, "Local\\" + name);
            }
            bool acquired;
            try
            {
                acquired = mutex.WaitOne(wait);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            if (!acquired)
            {
                mutex.Dispose();
                message = "另一个 TopLapRGB 实例正在使用同方 RGB 键盘，已退避为虚拟预览模式";
                return false;
            }
            lease = new TongfangDeviceLease(mutex);
            return true;
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or IOException or UnauthorizedAccessException)
        {
            mutex?.Dispose();
            message = "无法建立设备互斥锁：" + ex.Message;
            return false;
        }
    }

    public void Dispose()
    {
        var mutex = Interlocked.Exchange(ref _mutex, null);
        if (mutex == null) return;
        try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
        mutex.Dispose();
    }
}
