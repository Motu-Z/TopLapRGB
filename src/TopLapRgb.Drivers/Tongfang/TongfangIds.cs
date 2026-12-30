using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

public static class TongfangIds
{
    public const ushort VendorId = 0x048D;
    public const ushort PerKeyKeyboardFirst = 0x6000;
    public const ushort PerKeyKeyboardLast = 0x600B;
    public const ushort FourZoneProductId = 0xCE00;
    public const ushort FourZoneCompanionProductId = 0x6005;
    public const ushort LampArrayProductId = 0xC193;
    public const ushort SpectrumProductId = 0xC197;
    public const ushort LightbarProductId = 0x7001;
    public const ushort HingeProductId = 0x7000;
    public const ushort AuxiliaryFirst = 0x7000;
    public const ushort AuxiliaryLast = 0x7002;
    public const ushort PerKeyUsagePage = 0xFF03;
    public const ushort FourZoneUsagePage = 0xFF12;
    public const ushort LightbarUsage = 2;
    public const int FrameSize = 512;
    public const int OutputReportLength = 65;
    public const int MinOutputReportLength = 2;
    public const int FeatureReportLength = 9;
    public const int MinFeatureReportLength = 8;
    public const int MaxFeatureReportLength = 64;
    public const int KeyCount = 103;

    public static bool IsSupportedFeatureReportLength(int length) =>
        length >= MinFeatureReportLength && length <= MaxFeatureReportLength;

    public static bool IsSupportedOutputReportLength(int length) =>
        length >= MinOutputReportLength;
}

public static class HidKeyboardScoring
{
    public const int PriorityPerKey = 300;
    public const int PriorityFourZone = 200;
    public const int PriorityAuxiliary = 100;
    public const int PriorityLampArray = 80;
    public const int PrioritySpectrum = 60;

    public static bool IsLightingAuxiliary(ushort productId) =>
        productId is TongfangIds.AuxiliaryFirst or 0x7001 or TongfangIds.AuxiliaryLast;

    public static bool IsNonKeyboardInterface(ushort productId) =>
        productId is TongfangIds.FourZoneProductId or TongfangIds.LampArrayProductId or TongfangIds.SpectrumProductId;

    public static bool IsExcludedPerKeyProductId(ushort productId) =>
        productId is TongfangIds.FourZoneCompanionProductId or 0x6008 or 0x6010;

    public static bool IsPerKeyKeyboard(ushort productId) =>
        productId >= TongfangIds.PerKeyKeyboardFirst
        && productId <= TongfangIds.PerKeyKeyboardLast
        && !IsExcludedPerKeyProductId(productId);

    public static bool IsFourZoneDevice(HidDeviceDescriptor d) =>
        d.VendorId == TongfangIds.VendorId && d.ProductId == TongfangIds.FourZoneProductId && d.UsagePage == TongfangIds.FourZoneUsagePage;

    public static bool IsPerKeyCandidate(HidDeviceDescriptor d) =>
        d.VendorId == TongfangIds.VendorId && d.Usage == 1 && IsPerKeyKeyboard(d.ProductId) && Score(d) > 0;

    public static int InterfacePriority(HidDeviceDescriptor d)
    {
        if (d.VendorId != TongfangIds.VendorId) return 0;
        if (IsFourZoneDevice(d)) return PriorityFourZone;
        if (IsLightingAuxiliary(d.ProductId)) return PriorityAuxiliary;
        if (d.ProductId == TongfangIds.LampArrayProductId) return PriorityLampArray;
        if (d.ProductId == TongfangIds.SpectrumProductId) return PrioritySpectrum;
        if (IsPerKeyCandidate(d)) return PriorityPerKey + Score(d);
        return 0;
    }

    public static int Score(HidDeviceDescriptor d) =>
        Score(d.ProductId, d.UsagePage, d.InterfaceNumber, d.OutputReportLength, d.FeatureReportLength);

    public static int Score(ushort productId, ushort usagePage, int interfaceNumber, ushort outputReportLength, ushort featureReportLength)
    {
        if (!IsPerKeyKeyboard(productId)) return 0;
        if (!TongfangIds.IsSupportedFeatureReportLength(featureReportLength)) return 0;
        int score = usagePage == TongfangIds.PerKeyUsagePage ? 30 : interfaceNumber == 1 ? 20 : 0;
        if (score == 0) return 0;
        score += 10;
        if (outputReportLength == TongfangIds.OutputReportLength) score += 2;
        if (featureReportLength == TongfangIds.FeatureReportLength) score += 2;
        return score;
    }

    public static string? ExclusionReason(ushort vendorId, ushort productId, ushort usagePage, ushort usage, ushort featureReportLength)
    {
        if (vendorId != TongfangIds.VendorId) return "厂商不匹配";
        if (IsLightingAuxiliary(productId)) return "灯带或其他灯光接口";
        if (productId == TongfangIds.LampArrayProductId) return "HID LampArray 其他灯光设备";
        if (productId == TongfangIds.SpectrumProductId) return "Spectrum 其他灯光设备";
        if (productId == TongfangIds.FourZoneProductId) return "四分区或灯带通道";
        if (IsExcludedPerKeyProductId(productId)) return "其他灯光通道 PID";
        if (!IsPerKeyKeyboard(productId)) return "非逐键键盘 PID";
        if (usagePage != TongfangIds.PerKeyUsagePage) return "需要单键 RGB 用途页 FF03";
        if (usage != 1) return "需要用途 0001";
        if (!TongfangIds.IsSupportedFeatureReportLength(featureReportLength))
            return $"需要 {TongfangIds.MinFeatureReportLength}–{TongfangIds.MaxFeatureReportLength} 字节 Feature 报告";
        return null;
    }
}

public sealed record TongfangChannels(
    IReadOnlyList<HidDeviceDescriptor> PerKeyCandidates,
    bool FourZone,
    bool LightbarAux,
    bool HingeAux,
    bool LogoAux,
    IReadOnlyList<HidDeviceDescriptor> AuxiliaryDevices)
{
    public bool HasAuxiliary => LightbarAux || HingeAux || LogoAux;
}

public static class TongfangChannelInspector
{
    public static TongfangChannels Inspect(IReadOnlyList<HidDeviceDescriptor> devices)
    {
        bool fourZone = false;
        foreach (var d in devices)
        {
            if (d.VendorId == TongfangIds.VendorId && HidKeyboardScoring.IsFourZoneDevice(d))
            {
                fourZone = true;
                break;
            }
        }
        var perKey = new List<HidDeviceDescriptor>();
        var auxiliary = new List<HidDeviceDescriptor>();
        bool lightbar = false, hinge = false, logo = false;
        foreach (var d in devices)
        {
            if (d.VendorId != TongfangIds.VendorId) continue;
            if (HidKeyboardScoring.IsFourZoneDevice(d)) continue;
            if (HidKeyboardScoring.IsNonKeyboardInterface(d.ProductId)) continue;
            if (d.ProductId == TongfangIds.LightbarProductId)
            {
                lightbar = true;
                auxiliary.Add(d);
                continue;
            }
            if (d.ProductId == TongfangIds.HingeProductId)
            {
                hinge = true;
                logo = true;
                auxiliary.Add(d);
                continue;
            }
            if (HidKeyboardScoring.IsLightingAuxiliary(d.ProductId)) continue;
            if (HidKeyboardScoring.IsExcludedPerKeyProductId(d.ProductId)) continue;
            if (HidKeyboardScoring.IsPerKeyCandidate(d)) perKey.Add(d);
        }
        perKey.Sort((a, b) =>
        {
            int sa = HidKeyboardScoring.InterfacePriority(a);
            int sb = HidKeyboardScoring.InterfacePriority(b);
            return sa != sb ? sb.CompareTo(sa) : string.CompareOrdinal(a.Path, b.Path);
        });
        return new TongfangChannels(perKey, fourZone, lightbar, hinge, logo, auxiliary);
    }
}

public readonly record struct IteLightingCapability(byte Raw, bool IsIdxFamily)
{
    public bool Lightbar => IsIdxFamily ? Raw is 4 or 6 : Raw is 1 or 3 or 4 or 5 or 7 or 9 or 11;
    public bool Hinge => IsIdxFamily ? Raw is 0 or 1 or 4 or 5 or 6 : Raw is 0 or 2 or 3 or 4 or 6 or 7 or 10 or 11;
    public bool Logo => IsIdxFamily ? Raw is 1 or 4 : Raw is 4 or 6 or 7;
    public bool LetteringLogo => !IsIdxFamily && Raw is 5 or 8 or 9 or 10 or 11;
    public bool AnyLogo => Logo || LetteringLogo;

    public static string? NormalizeFamily(string? biosProject)
    {
        if (string.IsNullOrWhiteSpace(biosProject)) return null;
        string s = biosProject.Trim().ToUpperInvariant();
        return s is "IDA" or "IDB" or "IDX" or "IDZ" ? s : null;
    }

    public static bool TryDecode(byte raw, string? biosProject, out IteLightingCapability capability)
    {
        capability = default;
        string? family = NormalizeFamily(biosProject);
        if (family != null)
        {
            capability = new IteLightingCapability(raw, family is "IDX" or "IDZ");
            return true;
        }
        if (raw is 2 or 3 or 7 or 8 or 9 or 10 or 11)
        {
            capability = new IteLightingCapability(raw, false);
            return true;
        }
        return false;
    }
}
