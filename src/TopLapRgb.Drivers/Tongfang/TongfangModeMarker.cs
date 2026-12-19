using System.Text.Json;
using System.Text.Json.Serialization;
using TopLapRgb.Drivers.Tongfang.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>
/// 持久化“设备已进入软件灯效流”的标记。强杀后新进程在取得单写者租约后，可凭此标记
/// 做一次 best-effort 固件交还。所有磁盘操作吞掉异常，绝不进入正常渲染路径。
/// </summary>
public static class TongfangModeMarker
{
    public const string FileName = "tongfang-software-mode.json";

    private static readonly AsyncLocal<string?> TestDirectory = new();

    /// <summary>仅供测试重定向存储目录（AsyncLocal 隔离并行测试）；生产环境为 null。</summary>
    public static string? DirectoryOverride
    {
        get => TestDirectory.Value;
        set => TestDirectory.Value = value;
    }

    // 与 TongfangDeviceLease.TryAcquireFile 使用同一个共享目录。
    private static string StoreDirectory => DirectoryOverride
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TopLapRgb");
    private static string MarkerPath => Path.Combine(StoreDirectory, FileName);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static bool Exists => File.Exists(MarkerPath);

    /// <summary>进入软件流前原子写入脏标记；返回 false 时调用方应放弃进入软件流。</summary>
    internal static bool MarkEnteringSoftware(IHidChannel channel, byte firmwareVersion, FirmwareLightingReadback initialLighting)
    {
        try
        {
            var d = channel.Descriptor;
            var snapshot = new MarkerSnapshot
            {
                Version = MarkerSnapshot.CurrentVersion,
                Dirty = true,
                DevicePath = d.Path,
                VendorId = d.VendorId,
                ProductId = d.ProductId,
                UsagePage = d.UsagePage,
                Usage = d.Usage,
                InterfaceNumber = d.InterfaceNumber,
                FirmwareVersion = firmwareVersion,
                LightingValid = initialLighting.Valid,
                ModeKind = initialLighting.ModeKind,
                EffectCode = initialLighting.EffectCode,
                Speed = initialLighting.Speed,
                Brightness = initialLighting.Brightness,
                DirectionByte = initialLighting.DirectionByte,
                RawSpeedByte = initialLighting.RawSpeedByte,
                RawBrightnessByte = initialLighting.RawBrightnessByte,
            };
            return WriteAtomic(snapshot);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>干净交还或切出软件模式后调用：先把 dirty 置 false，成功才删除标记；返回是否已清除。</summary>
    internal static bool Clear()
    {
        try
        {
            var snapshot = ReadSnapshot();
            if (snapshot == null)
            {
                if (File.Exists(MarkerPath)) return false;
                return true;
            }
            if (snapshot.Dirty && !WriteAtomic(snapshot with { Dirty = false })) return false;
            File.Delete(MarkerPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 强杀自愈入口。调用方必须先取得单写者租约（TongfangDeviceLease）。
    /// 仅当标记存在、dirty 且枚举到的设备身份匹配时写一次 HandBackBestEffort；
    /// 写失败即停，不无限补写；枚举失败/身份不匹配只保留标记。
    /// </summary>
    public static void TrySelfHeal(Action<string>? log = null,
        Func<HidDeviceDescriptor, IHidChannel>? openChannel = null,
        Func<IReadOnlyList<HidDeviceDescriptor>>? enumerate = null)
    {
        try
        {
            var marker = ReadSnapshot();
            if (marker == null)
            {
                if (Exists) log?.Invoke("自愈：标记文件无法解析，保留标记");
                return;
            }
            if (marker.Version != MarkerSnapshot.CurrentVersion)
            {
                log?.Invoke("自愈：标记版本不兼容，保留标记");
                return;
            }
            if (!marker.Dirty)
            {
                try { File.Delete(MarkerPath); } catch { }
                return;
            }

            IReadOnlyList<HidDeviceDescriptor> devices;
            try
            {
                devices = enumerate != null ? enumerate() : HidEnumerator.Enumerate(TongfangIds.VendorId);
            }
            catch (Exception ex)
            {
                log?.Invoke("自愈：设备枚举失败，保留标记：" + ex.Message);
                return;
            }
            if (devices == null || devices.Count == 0)
            {
                log?.Invoke("自愈：未枚举到 HID 设备（描述符请求失败），保留标记");
                return;
            }

            var matches = devices
                .Where(d => d.VendorId == marker.VendorId && d.ProductId == marker.ProductId
                            && d.UsagePage == marker.UsagePage && d.Usage == marker.Usage)
                .OrderByDescending(d => string.Equals(d.Path, marker.DevicePath, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => HidKeyboardScoring.Score(d.ProductId, d.UsagePage, d.InterfaceNumber,
                    d.OutputReportLength, d.FeatureReportLength))
                .ToArray();
            if (matches.Length == 0)
            {
                log?.Invoke("自愈：缓存设备身份与枚举结果不匹配，保留标记");
                return;
            }

            foreach (var descriptor in matches)
            {
                IHidChannel? channel = null;
                TongfangKeyboard? recovery = null;
                try
                {
                    channel = openChannel != null ? openChannel(descriptor) : new HidChannel(descriptor);
                    if (!channel.IsOpen && !channel.Open()) continue;
                    recovery = TongfangKeyboard.CreateForRecovery(channel,
                        TongfangChannelInspector.Inspect(devices), marker.FirmwareVersion, marker.Lighting, log);
                    if (!recovery.HandBackBestEffort())
                    {
                        log?.Invoke("自愈：交还写入失败，停止补写并保留标记");
                        return;
                    }
                    if (Clear())
                        log?.Invoke("自愈：已按标记交还固件并清除标记");
                    else
                        log?.Invoke("自愈：已按标记交还固件，但标记清除失败，保留标记");
                    return;
                }
                catch (Exception ex)
                {
                    log?.Invoke("自愈：交还异常，保留标记：" + ex.Message);
                    return;
                }
                finally
                {
                    if (recovery != null) recovery.Dispose();
                    else channel?.Dispose();
                }
            }
            log?.Invoke("自愈：缓存设备无法打开，保留标记");
        }
        catch (Exception ex)
        {
            log?.Invoke("自愈：标记处理异常，保留标记：" + ex.Message);
        }
    }

    internal static MarkerSnapshot? ReadSnapshot()
    {
        try
        {
            string path = MarkerPath;
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<MarkerSnapshot>(File.ReadAllText(path), JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private static bool WriteAtomic(MarkerSnapshot snapshot)
    {
        try
        {
            if (!TongfangSharedDirectory.TryEnsureExists(StoreDirectory, out _)) return false;
            string path = MarkerPath;
            string temp = path + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, JsonOpts));
                File.Move(temp, path, overwrite: true);
                return true;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
        catch
        {
            return false;
        }
    }
}

internal sealed record MarkerSnapshot
{
    internal const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public bool Dirty { get; init; }
    public string DevicePath { get; init; } = "";
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public ushort UsagePage { get; init; }
    public ushort Usage { get; init; }
    public int InterfaceNumber { get; init; }
    public byte FirmwareVersion { get; init; }
    public bool LightingValid { get; init; }
    public int ModeKind { get; init; }
    public int EffectCode { get; init; }
    public int Speed { get; init; }
    public int Brightness { get; init; }
    public int DirectionByte { get; init; }
    public int RawSpeedByte { get; init; }
    public int RawBrightnessByte { get; init; }

    [JsonIgnore]
    public FirmwareLightingReadback Lighting => LightingValid
        ? new FirmwareLightingReadback(true, ModeKind, EffectCode, Speed, Brightness, DirectionByte, RawSpeedByte, RawBrightnessByte)
        : FirmwareLightingReadback.Invalid;
}
