using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

public sealed record HidWrite(bool Output, byte[] Data);

public sealed record FirmwareEffectDefinition(
    int Code,
    string Name,
    string NameEn,
    FirmwareColorBehavior Color,
    bool EditableColor,
    bool HasSpeed,
    FirmwareDirectionKind Direction,
    bool RequiresPerKeyHid = false);

public readonly record struct FirmwareLightingReadback(
    bool Valid,
    int ModeKind,
    int EffectCode,
    int Speed,
    int Brightness,
    int DirectionByte,
    int RawSpeedByte = 0,
    int RawBrightnessByte = 0)
{
    public static readonly FirmwareLightingReadback Invalid = new(false, 0, 0, 0, 0, 0);
    public bool HasNativePreset => Valid && ModeKind == 2 && EffectCode > 0 && EffectCode != 255 && EffectCode != FirmwareCodec.CustomFrameCode;
}

public static class FirmwareCodec
{
    public const int FirmwareBase = 1000;
    public const int CustomFrameCode = 51;
    public const string PresetPrefix = "fw-";
    public const int CustomFrameMode = FirmwareBase + CustomFrameCode;

    public static readonly RgbColor[] DefaultColors =
    [
        new(255, 0, 0), new(255, 128, 0), new(255, 255, 0), new(0, 255, 0),
        new(0, 255, 255), new(0, 0, 255), new(255, 0, 255),
    ];

    public static readonly FirmwareEffectDefinition[] Catalog =
    [
        new(1, "单色", "Single", FirmwareColorBehavior.Single, true, false, FirmwareDirectionKind.None),
        new(2, "呼吸", "Breathing", FirmwareColorBehavior.Palette7, false, true, FirmwareDirectionKind.None),
        new(3, "波浪", "Wave", FirmwareColorBehavior.Palette7, true, true, FirmwareDirectionKind.Wave4),
        new(4, "单点", "Reactive", FirmwareColorBehavior.Palette7, false, false, FirmwareDirectionKind.Binary),
        new(5, "彩虹", "Rainbow", FirmwareColorBehavior.Palette7, false, true, FirmwareDirectionKind.None),
        new(6, "涟漪", "Ripple", FirmwareColorBehavior.Palette7, false, true, FirmwareDirectionKind.Binary),
        new(9, "跑马", "Marquee", FirmwareColorBehavior.Palette7, true, true, FirmwareDirectionKind.Wave4),
        new(10, "雨滴", "Raindrop", FirmwareColorBehavior.Palette7, false, true, FirmwareDirectionKind.None),
        new(14, "极光", "Aurora", FirmwareColorBehavior.Palette7, false, true, FirmwareDirectionKind.None),
        new(17, "烟火", "Spark", FirmwareColorBehavior.Palette7, false, true, FirmwareDirectionKind.Binary),
        new(21, "游戏", "Gaming", FirmwareColorBehavior.Palette7, false, false, FirmwareDirectionKind.None),
        new(CustomFrameCode, "自定义", "Custom", FirmwareColorBehavior.None, false, false, FirmwareDirectionKind.None, true),
    ];

    public static readonly byte[] SupportedFirmwareVersions = [0x12, 0x13, 0x14, 0x15, 0x16, 0x20, 0x22];

    private const byte HandshakeCommand = 0x80;
    private const byte ReadLightingCommand = 0x88;
    private const byte LightingConfigCommand = 0x12;
    private const byte ColorSlotCommand = 0x14;
    private const byte EffectFrameCommand = 0x08;
    private const int CommandSearchPrefixLength = 2;

    private static readonly byte[] InitFeatureTemplate = [0, LightingConfigCommand, 0, 3, 0, 0, 0, 0, 0];
    private static readonly byte[] FrameFeatureTemplate = [0, LightingConfigCommand, 0, 0, 8, 0, 0, 0, 0];
    // 关灯控制帧 control=0x01；0x88 回读语义（软件 0xF0 / 固件全 0）待真机验证。
    private static readonly byte[] TurnOffTemplate = [0, LightingConfigCommand, 0, 0x01, 0, 0, 0, 0, 0];

    public static byte[] FeatureRequest(byte command, int reportLength)
    {
        if (reportLength < 2) throw new ArgumentOutOfRangeException(nameof(reportLength));
        var request = new byte[reportLength];
        request[1] = command;
        return request;
    }

    public static byte[] HandshakeRequest() => HandshakeRequest(TongfangIds.FeatureReportLength);

    public static byte[] HandshakeRequest(int reportLength) => FeatureRequest(HandshakeCommand, reportLength);

    public static byte[] ReadLightingRequest() => ReadLightingRequest(TongfangIds.FeatureReportLength);

    public static byte[] ReadLightingRequest(int reportLength) => FeatureRequest(ReadLightingCommand, reportLength);

    public static byte[] InitFeature() => InitFeature(TongfangIds.FeatureReportLength);

    public static byte[] InitFeature(int featureReportLength) => FitFeatureReport(InitFeatureTemplate, featureReportLength);

    public static byte[] FrameFeature() => FrameFeature(TongfangIds.FeatureReportLength);

    public static byte[] FrameFeature(int featureReportLength) => FitFeatureReport(FrameFeatureTemplate, featureReportLength);

    public static byte[] TurnOffFeature(int featureReportLength) => FitFeatureReport(TurnOffTemplate, featureReportLength);

    public static byte[] ReadIteCapabilityRequest() => [0, 0xA2, 0, 0, 0, 0, 0, 0, 0];

    public static bool TryParseHandshake(ReadOnlySpan<byte> response, out byte firmwareVersion)
    {
        firmwareVersion = 0;
        int commandIndex = FindCommandIndex(response, HandshakeCommand);
        if (commandIndex < 0 || response.Length < commandIndex + 2) return false;
        byte version = response[commandIndex + 1];
        if (version is 0 or 255) return false;
        firmwareVersion = version;
        return true;
    }

    public static FirmwareLightingReadback ParseLighting(ReadOnlySpan<byte> response)
    {
        int commandIndex = FindCommandIndex(response, ReadLightingCommand);
        if (commandIndex < 0 || response.Length < commandIndex + 7) return FirmwareLightingReadback.Invalid;
        var payload = response[(commandIndex + 1)..];
        if (payload[0] == 1 && payload[1] == 0) return new FirmwareLightingReadback(true, 1, 0, 0, 0, 0);
        if (payload[0] != 2 || payload[1] is 0 or 255) return FirmwareLightingReadback.Invalid;
        if (payload[2] > 10 || payload[3] > 100 || payload[4] > 9) return FirmwareLightingReadback.Invalid;
        if (!IsWaveDirection(payload[1], payload[5])) return FirmwareLightingReadback.Invalid;
        return new FirmwareLightingReadback(true, 2, payload[1],
            SpeedFromByte(payload[2]), BrightnessFromByte(payload[3]), payload[5], payload[2], payload[3]);
    }

    /// <summary>解析 0x88 原始 6 字节载荷（含 0x33 + 0x00/0xF0 软件标记），不做模式白名单过滤。</summary>
    internal static bool TryParseEffectReadback(ReadOnlySpan<byte> response, out EffectReadback readback)
    {
        readback = default;
        int commandIndex = FindCommandIndex(response, ReadLightingCommand);
        if (commandIndex < 0 || response.Length < commandIndex + 8) return false;
        var payload = response[(commandIndex + 1)..];
        readback = new EffectReadback(payload[1], payload[2], payload[3], payload[4], payload[5], payload[6]);
        return true;
    }

    private static int FindCommandIndex(ReadOnlySpan<byte> response, byte command)
    {
        int limit = Math.Min(CommandSearchPrefixLength, response.Length);
        for (int index = 0; index < limit; index++)
            if (response[index] == command) return index;
        return -1;
    }

    private static bool IsWaveDirection(byte effect, byte direction) =>
        direction <= 4 || (effect == 3 && direction is 0x10 or 0x11 or 0x13 or 0x20 or 0x21);

    public static IEnumerable<FirmwareEffectDefinition> AllowedEffects(byte? firmwareVersion, bool hasPerKeyHid)
    {
        if (firmwareVersion is not byte version || !SupportedFirmwareVersions.Contains(version)) yield break;
        foreach (var def in Catalog)
            if (!def.RequiresPerKeyHid || hasPerKeyHid) yield return def;
    }

    public static bool IsAllowed(int code, byte? firmwareVersion, bool hasPerKeyHid) =>
        AllowedEffects(firmwareVersion, hasPerKeyHid).Any(e => e.Code == code);

    public static FirmwareEffectDefinition? Find(int code)
    {
        foreach (var def in Catalog)
            if (def.Code == code) return def;
        return null;
    }

    public static string PresetId(int code) => PresetPrefix + code;

    public static bool TryParsePresetId(string? presetId, out int code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(presetId)) return false;
        if (presetId.StartsWith(PresetPrefix, StringComparison.OrdinalIgnoreCase))
            return int.TryParse(presetId.AsSpan(PresetPrefix.Length), out code) && code > 0;
        return int.TryParse(presetId, out code) && code > 0;
    }

    public static int SpeedLevel(int speed) => Math.Clamp((Math.Clamp(speed, 1, 10) + 2) / 3, 1, 4);

    public static byte SpeedByte(int speed) => (byte)(9 - 2 * SpeedLevel(speed));

    public static int SpeedFromByte(int speedByte)
    {
        int level = Math.Clamp((9 - Math.Clamp(speedByte, 1, 10) + 1) / 2, 1, 4);
        return level == 4 ? 10 : level * 3 - 1;
    }

    public static byte BrightnessByte(int brightness) => (byte)((Math.Clamp(brightness, 0, 100) + 1) / 2);

    public static int BrightnessFromByte(int brightnessByte) => Math.Clamp(Math.Clamp(brightnessByte, 0, 50) * 2, 0, 100);

    public static int NormalizeDirection(FirmwareDirectionKind kind, int direction) => kind switch
    {
        FirmwareDirectionKind.Wave4 => direction is >= 1 and <= 4 ? direction : 1,
        FirmwareDirectionKind.Binary => direction is 0 or 1 ? direction : 1,
        _ => 0,
    };

    public static byte[] PreservedEffectFrame(FirmwareLightingReadback lighting, bool persist) =>
        PreservedEffectFrame(lighting, persist, TongfangIds.FeatureReportLength);

    public static byte[] PreservedEffectFrame(FirmwareLightingReadback lighting, bool persist, int featureReportLength)
    {
        if (!lighting.HasNativePreset) throw new ArgumentException("没有可保留的固件原生灯效", nameof(lighting));
        return FitFeatureReport([0, EffectFrameCommand, 2, (byte)lighting.EffectCode, (byte)lighting.RawSpeedByte,
            (byte)lighting.RawBrightnessByte, 8, (byte)lighting.DirectionByte, (byte)(persist ? 1 : 0)], featureReportLength);
    }

    public static List<HidWrite> BuildPreservedWrites(FirmwareLightingReadback lighting, IReadOnlyList<RgbColor>? colors, bool persist, byte? firmwareVersion) =>
        BuildPreservedWrites(lighting, colors, persist, firmwareVersion, TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength);

    public static List<HidWrite> BuildPreservedWrites(FirmwareLightingReadback lighting, IReadOnlyList<RgbColor>? colors, bool persist,
        byte? firmwareVersion, int featureReportLength, int outputReportLength)
    {
        EnsureSupportedOutputReportLength(outputReportLength);
        var def = Find(lighting.EffectCode) ?? throw new ArgumentException("未知固件效果码", nameof(lighting));
        var writes = new List<HidWrite>
        {
            new(false, InitFeature(featureReportLength)),
            new(true, new byte[outputReportLength]),
        };
        if (def.Color != FirmwareColorBehavior.None)
        {
            var palette = colors is { Count: > 0 } ? colors : DefaultColors;
            for (int slot = 7; slot >= 1; slot--)
            {
                var color = def.Color == FirmwareColorBehavior.Single ? palette[0] : palette[Math.Min(slot - 1, palette.Count - 1)];
                color = DeviceColor(color, firmwareVersion);
                writes.Add(new HidWrite(false, ColorSlotFrame(slot, color, persist, featureReportLength)));
            }
        }
        writes.Add(new HidWrite(false, PreservedEffectFrame(lighting, persist, featureReportLength)));
        return writes;
    }

    public static byte[] EffectFrame(int code, int brightness, int speed, int direction, bool persist) =>
        EffectFrame(code, brightness, speed, direction, persist, TongfangIds.FeatureReportLength);

    public static byte[] EffectFrame(int code, int brightness, int speed, int direction, bool persist, int featureReportLength)
    {
        var def = Find(code) ?? throw new ArgumentOutOfRangeException(nameof(code));
        byte[] frame = code == CustomFrameCode
            ? [0, EffectFrameCommand, 2, (byte)code, 0, BrightnessByte(brightness), 0, 0, (byte)(persist ? 1 : 0)]
            : [0, EffectFrameCommand, 2, (byte)code, SpeedByte(speed), BrightnessByte(brightness), 8,
                (byte)NormalizeDirection(def.Direction, direction), (byte)(persist ? 1 : 0)];
        return FitFeatureReport(frame, featureReportLength);
    }

    public static RgbColor DeviceColor(RgbColor color, byte? firmwareVersion)
    {
        if (firmwareVersion != 0x20) return color;
        return (color.R, color.G, color.B) switch
        {
            (255, 255, 255) => new RgbColor(125, 255, 185),
            (255, 165, 0) => new RgbColor(255, 125, 0),
            (255, 255, 0) => new RgbColor(210, 255, 0),
            (0, 0, 255) => new RgbColor(0, 20, 255),
            (139, 0, 255) => new RgbColor(110, 0, 255),
            _ => color,
        };
    }

    public static List<HidWrite> BuildEffectWrites(int code, int brightness, int speed, int direction,
        IReadOnlyList<RgbColor>? colors, bool persist, byte? firmwareVersion) =>
        BuildEffectWrites(code, brightness, speed, direction, colors, persist, firmwareVersion,
            TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength);

    public static List<HidWrite> BuildEffectWrites(int code, int brightness, int speed, int direction,
        IReadOnlyList<RgbColor>? colors, bool persist, byte? firmwareVersion, int featureReportLength, int outputReportLength)
    {
        EnsureSupportedOutputReportLength(outputReportLength);
        var def = Find(code) ?? throw new ArgumentOutOfRangeException(nameof(code));
        if (code == CustomFrameCode) throw new ArgumentException("自定义画面请使用 BuildCustomFrameWrites", nameof(code));
        var writes = new List<HidWrite>
        {
            new(false, InitFeature(featureReportLength)),
            new(true, new byte[outputReportLength]),
        };
        if (def.Color != FirmwareColorBehavior.None)
        {
            var palette = colors is { Count: > 0 } ? colors : DefaultColors;
            for (int slot = 7; slot >= 1; slot--)
            {
                var color = def.Color == FirmwareColorBehavior.Single ? palette[0] : palette[Math.Min(slot - 1, palette.Count - 1)];
                color = DeviceColor(color, firmwareVersion);
                writes.Add(new HidWrite(false, ColorSlotFrame(slot, color, persist, featureReportLength)));
            }
        }
        writes.Add(new HidWrite(false, EffectFrame(code, brightness, speed, direction, persist, featureReportLength)));
        return writes;
    }

    public static List<HidWrite> BuildCustomFrameWrites(ReadOnlySpan<byte> frame512, int brightness, bool persist) =>
        BuildCustomFrameWrites(frame512, brightness, persist, TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength);

    public static List<HidWrite> BuildCustomFrameWrites(ReadOnlySpan<byte> frame512, int brightness, bool persist,
        int featureReportLength, int outputReportLength)
    {
        if (frame512.Length != TongfangIds.FrameSize) throw new ArgumentException("自定义画面帧长度必须为 512", nameof(frame512));
        EnsureSupportedOutputReportLength(outputReportLength);
        int chunkCount = TongfangFrameTransmit.GetChunkCount(outputReportLength);
        var writes = new List<HidWrite>(4 + chunkCount)
        {
            new(false, InitFeature(featureReportLength)),
            new(true, new byte[outputReportLength]),
            new(false, EffectFrame(CustomFrameCode, brightness, 0, 0, persist, featureReportLength)),
            new(false, FrameFeature(featureReportLength)),
        };
        for (int i = 0; i < chunkCount; i++)
        {
            var chunk = new byte[outputReportLength];
            TongfangFrameTransmit.SplitChunk(frame512, i, chunk, outputReportLength);
            writes.Add(new HidWrite(true, chunk));
        }
        return writes;
    }

    public static List<HidWrite> BuildEnterSoftwareModeWrites() =>
        BuildEnterSoftwareModeWrites(TongfangIds.FeatureReportLength, TongfangIds.OutputReportLength);

    public static List<HidWrite> BuildEnterSoftwareModeWrites(int featureReportLength, int outputReportLength)
    {
        EnsureSupportedOutputReportLength(outputReportLength);
        return
        [
            new(false, InitFeature(featureReportLength)),
            new(true, new byte[outputReportLength]),
            new(false, EffectFrame(CustomFrameCode, 100, 0, 0, false, featureReportLength)),
        ];
    }

    private static byte[] ColorSlotFrame(int slot, RgbColor color, bool persist, int featureReportLength) =>
        FitFeatureReport([0, ColorSlotCommand, 0, (byte)slot, color.R, color.G, color.B, 0, (byte)(persist ? 1 : 0)], featureReportLength);

    private static byte[] FitFeatureReport(ReadOnlySpan<byte> template, int featureReportLength)
    {
        if (!TongfangIds.IsSupportedFeatureReportLength(featureReportLength))
            throw new ArgumentOutOfRangeException(nameof(featureReportLength));
        var report = new byte[featureReportLength];
        template[..Math.Min(template.Length, featureReportLength)].CopyTo(report);
        return report;
    }

    private static void EnsureSupportedOutputReportLength(int outputReportLength)
    {
        if (!TongfangIds.IsSupportedOutputReportLength(outputReportLength))
            throw new ArgumentOutOfRangeException(nameof(outputReportLength));
    }
}

public static class TongfangFrameTransmit
{
    public static byte[] FrameFeature() => FirmwareCodec.FrameFeature();

    public static byte[] FrameFeature(int featureReportLength) => FirmwareCodec.FrameFeature(featureReportLength);

    public static int GetChunkCount(int outputReportLength)
    {
        if (!TongfangIds.IsSupportedOutputReportLength(outputReportLength))
            throw new ArgumentOutOfRangeException(nameof(outputReportLength));
        int payloadLength = outputReportLength - 1;
        return (TongfangIds.FrameSize + payloadLength - 1) / payloadLength;
    }

    public static void SplitChunk(ReadOnlySpan<byte> frame512, int chunkIndex, Span<byte> report65) =>
        SplitChunk(frame512, chunkIndex, report65, TongfangIds.OutputReportLength);

    public static void SplitChunk(ReadOnlySpan<byte> frame512, int chunkIndex, Span<byte> report, int outputReportLength)
    {
        if (!TongfangIds.IsSupportedOutputReportLength(outputReportLength))
            throw new ArgumentOutOfRangeException(nameof(outputReportLength));
        if (report.Length < outputReportLength)
            throw new ArgumentException("Output 报告缓冲区小于报告长度", nameof(report));
        if (frame512.Length != TongfangIds.FrameSize)
            throw new ArgumentException("自定义画面帧长度必须为 512", nameof(frame512));
        if (chunkIndex < 0 || chunkIndex >= GetChunkCount(outputReportLength))
            throw new ArgumentOutOfRangeException(nameof(chunkIndex));
        int payloadLength = outputReportLength - 1;
        int offset = chunkIndex * payloadLength;
        int available = Math.Min(payloadLength, TongfangIds.FrameSize - offset);
        report.Clear();
        frame512.Slice(offset, available).CopyTo(report[1..(1 + available)]);
    }
}
