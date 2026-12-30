using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Rk;

/// <summary>
/// RK R98 RGB 2.0 固件内置灯效。模式码与设备固件灯效列表顺序一致
/// （已在真机逐项核对 1~10 与 18），选择时写入 0x80 配置块偏移 9=0、偏移 10=模式码。
/// </summary>
public static class RkBuiltInEffects
{
    // 可调项开关取自设备配置块 LedOptN：animation,speed,light,direct,random,colornum。
    private static readonly (string Id, string Name, string NameEn, byte Mode, bool Speed, bool Light, bool Color, bool Mix)[] Entries =
    [
        ("rk-1", "常亮模式", "Always On", 1, false, true, true, true),
        ("rk-2", "呼吸模式", "Breathing", 2, true, true, true, true),
        ("rk-3", "梦幻彩虹", "Dream Rainbow", 3, true, true, false, false),
        ("rk-4", "一触即发", "Trigger", 4, true, true, true, true),
        ("rk-5", "雨中漫步", "Rain Stroll", 5, true, true, true, true),
        ("rk-6", "彩虹轮盘", "Rainbow Wheel", 6, true, true, true, true),
        ("rk-7", "涟漪扩散", "Ripple", 7, true, true, true, true),
        ("rk-8", "繁星点点", "Starry", 8, true, true, true, true),
        ("rk-9", "踏雪无痕", "Snow Trace", 9, true, true, true, true),
        ("rk-10", "川流不息", "Endless Flow", 10, true, true, true, true),
        ("rk-11", "随波逐流", "Drift", 11, true, true, true, true),
        ("rk-12", "如影随形", "Follow", 12, true, true, true, true),
        ("rk-13", "正弦光波", "Sine Wave", 13, true, true, true, true),
        ("rk-14", "旋转风车", "Windmill", 14, true, true, true, true),
        ("rk-15", "七彩瀑布", "Rainbow Falls", 15, true, true, false, false),
        ("rk-16", "花开富贵", "Blossom", 16, true, true, false, false),
        ("rk-18", "关闭", "Off", 18, false, false, false, false),
    ];

    private static readonly Dictionary<string, byte> ModeById = Entries.ToDictionary(e => e.Id, e => e.Mode, StringComparer.Ordinal);
    private static readonly Dictionary<byte, string> IdByMode = Entries.ToDictionary(e => e.Mode, e => e.Id);
    private static readonly Dictionary<byte, (bool Speed, bool Light, bool Color, bool Mix)> FlagsByMode =
        Entries.ToDictionary(e => e.Mode, e => (e.Speed, e.Light, e.Color, e.Mix));

    public static IReadOnlyList<FirmwarePreset> Presets { get; } =
        Entries.Select(e => new FirmwarePreset(
            e.Id,
            e.Name,
            IsCustom: false,
            ColorBehavior: e.Color ? FirmwareColorBehavior.Palette7 : FirmwareColorBehavior.None,
            EditableColor: e.Color,
            HasSpeed: e.Speed,
            DirectionKind: FirmwareDirectionKind.None,
            NameEn: e.NameEn)).ToArray();

    public static bool TryGetMode(string? presetId, out byte mode)
    {
        mode = 0;
        if (string.IsNullOrWhiteSpace(presetId)) return false;
        return ModeById.TryGetValue(presetId.Trim(), out mode);
    }

    public static string? PresetIdForMode(byte mode) =>
        IdByMode.TryGetValue(mode, out string? id) ? id : null;

    public static bool SupportsBrightness(byte mode) =>
        FlagsByMode.TryGetValue(mode, out var flags) && flags.Light;

    public static bool SupportsSpeed(byte mode) =>
        FlagsByMode.TryGetValue(mode, out var flags) && flags.Speed;

    public static bool SupportsColor(byte mode) =>
        FlagsByMode.TryGetValue(mode, out var flags) && flags.Color;

    public static bool SupportsMix(byte mode) =>
        FlagsByMode.TryGetValue(mode, out var flags) && flags.Mix;
}
