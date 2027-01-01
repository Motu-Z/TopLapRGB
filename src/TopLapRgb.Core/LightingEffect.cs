using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

public readonly ref struct EffectContext
{
    public EffectContext(double time, float dt, ReadOnlySpan<LedPoint> leds,
        IAudioSpectrumSource? audio = null, IScreenSampleSource? screen = null, ITelemetryProvider? telemetry = null,
        float aspect = 1f, ISignalReader? signals = null, float elapsed = 0f)
    {
        Time = time;
        Dt = dt;
        Leds = leds;
        Audio = audio;
        Screen = screen;
        Telemetry = telemetry;
        Aspect = aspect > 0f ? aspect : 1f;
        Signals = signals;
        Elapsed = elapsed;
    }

    public double Time { get; }
    /// <summary>限幅后的动画步进（秒），防止恢复帧快进积分型动画。</summary>
    public float Dt { get; }
    /// <summary>距上次渲染的真实间隔（秒），收敛型插值（如屏同步跟随）应使用它而非 Dt。</summary>
    public float Elapsed { get; }
    public ReadOnlySpan<LedPoint> Leds { get; }
    public IAudioSpectrumSource? Audio { get; }
    public IScreenSampleSource? Screen { get; }
    public ITelemetryProvider? Telemetry { get; }
    /// <summary>物理宽高比（宽/高），用于把归一化坐标换算成等比例距离。</summary>
    public float Aspect { get; }
    public ISignalReader? Signals { get; }
}

public abstract class LightEffect
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual string MinCap => "perkey";
    public virtual bool RequiresAudio => false;
    public virtual bool RequiresScreen => false;
    public virtual bool RequiresTelemetry => false;
    public virtual bool RequiresSignals => false;
    public virtual bool IsStatic => false;
    /// <summary>灯效是否仍需逐帧推进；数据源无新帧且平滑已收敛时可返回 false 以配合静态保持跳过重算。</summary>
    public virtual bool NeedsContinuousFrameUpdate(IAudioSpectrumSource? audio, IScreenSampleSource? screen) => !IsStatic;
    public virtual bool SupportsKeyColors => false;
    /// <summary>双色模式下次色仅作暗部/谷底修饰，不视为独立可见色。</summary>
    public virtual bool DualSecondaryIsShading => false;
    public abstract IReadOnlyList<ParamDef> Schema { get; }

    public abstract void Configure(ParamReader p);

    public virtual void Attach(int ledCount) { }

    public virtual void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey) => Attach(leds.Length);

    /// <summary>附加当前布局解析后的键组，供特效按命名键组渲染或触发。</summary>
    public virtual void AttachKeyGroups(KeyGroupSet? groups) { }

    public virtual void SetKeyColors(IReadOnlyDictionary<int, string>? keyColors) { }

    public abstract void Render(Span<RgbColor> frame, EffectContext ctx);

    public virtual void Trigger(int ledIndex, int zone, float x, float y, double time) { }

    public virtual void Release(int ledIndex, double time) { }

    public virtual void ReleaseAll() { }

    public virtual void Reset() { }
}

[JsonConverter(typeof(JsonStringEnumConverter<HwCapability>))]
public enum HwCapability
{
    None,
    OneZone,
    FourZone,
    PerKey,
}

[JsonConverter(typeof(JsonStringEnumConverter<AppLifecycle>))]
public enum AppLifecycle
{
    Active,
    Idle,
}

/// <summary>单设备控制源：Software 逐帧软件输出，Firmware 固件预设，Native 原厂效果直控。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DeviceControlSource>))]
public enum DeviceControlSource
{
    Software,
    Firmware,
    Native,
}

[JsonConverter(typeof(JsonStringEnumConverter<RunMode>))]
public enum RunMode
{
    ActiveSoftware,
    FirmwareNative,
    Idle,
}

[JsonConverter(typeof(JsonStringEnumConverter<PowerEnv>))]
public enum PowerEnv
{
    AC,
    DC,
    None,
}

[JsonConverter(typeof(JsonStringEnumConverter<DcPolicy>))]
public enum DcPolicy
{
    Normal,
    PowerSave,
    Off,
}

internal static class Fx
{
    /// <summary>全局唯一调色盘颜色数上限（契约 §1.3）。</summary>
    public const int MinPaletteColors = 3;
    public const int MaxPaletteColors = 7;

    /// <summary>static-zone 自定义分区数量上限（契约 §3.1）。</summary>
    public const int MaxCustomZones = 9;

    /// <summary>前端统一速率倍率契约范围与默认值（契约 §1.6）。</summary>
    public const float SpeedMin = 0.1f;
    public const float SpeedMax = 2.0f;
    public const float DecaySpeedMax = 5.0f;
    public const float SpeedStep = 0.1f;
    public const float SpeedDefault = 1.0f;

    /// <summary>默认基础周期频率（cycles/sec），乘以 speed 倍率得到实际速率。</summary>
    public const float DefaultBaseHz = 0.45f;

    public const string GroupColor = "色彩";
    public const string GroupMotion = "动态";

    public static readonly RgbColor[] Rainbow =
    [
        RgbColor.FromHex("#FF0000"), RgbColor.FromHex("#FFA500"), RgbColor.FromHex("#FFFF00"),
        RgbColor.FromHex("#00FF00"), RgbColor.FromHex("#00FFFF"), RgbColor.FromHex("#0000FF"),
        RgbColor.FromHex("#8800FF"),
    ];

    public static readonly RgbColor[] AuroraPal =
    [
        RgbColor.FromHex("#22ffb0"), RgbColor.FromHex("#2f7bff"),
        RgbColor.FromHex("#b14dff"), RgbColor.FromHex("#ff5fa2"),
    ];

    public static readonly RgbColor[] FirePal =
    [
        RgbColor.FromHex("#240400"), RgbColor.FromHex("#7a1200"), RgbColor.FromHex("#ff4d00"),
        RgbColor.FromHex("#ffb300"), RgbColor.FromHex("#fff1a8"),
    ];

    public static readonly RgbColor[] HeatPal =
    [
        RgbColor.FromHex("#10204a"), RgbColor.FromHex("#1e78ff"),
        RgbColor.FromHex("#ffd23f"), RgbColor.FromHex("#ff3b1f"),
    ];

    public static readonly RgbColor[] ZonePal =
    [
        RgbColor.FromHex("#ff7a1a"), RgbColor.FromHex("#ffd23f"),
        RgbColor.FromHex("#38d996"), RgbColor.FromHex("#4aa8ff"),
    ];

    /// <summary>将前端倍率 speed（0.1~2.0x，默认 1.0x）转换为灯效实际周期频率（Hz）。</summary>
    public static float Rate(float speed, float baseHz = DefaultBaseHz) =>
        baseHz * Math.Clamp(float.IsFinite(speed) ? speed : SpeedDefault, SpeedMin, SpeedMax);

    public static float HueOf(RgbColor c)
    {
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float d = max - min;
        if (d < 1e-6f) return 0f;
        float h = max == r ? ((g - b) / d) % 6f : max == g ? (b - r) / d + 2f : (r - g) / d + 4f;
        h /= 6f;
        return h - MathF.Floor(h);
    }

    public static float Frac(float v) => v - MathF.Floor(v);

    public static float Fold01(float t)
    {
        t = Frac(t);
        return t < 0.5f ? t * 2f : 2f - t * 2f;
    }

    public static float Hash(int n)
    {
        uint x = (uint)n * 747796405u + 2891336453u;
        x = ((x >> (int)((x >> 28) + 4)) ^ x) * 277803737u;
        x = (x >> 22) ^ x;
        return (x & 0xFFFFFF) / 16777216f;
    }

    public static float AngleU(float deg, float x, float y)
    {
        float rad = deg * (MathF.PI / 180f);
        float c = MathF.Cos(rad), s = MathF.Sin(rad);
        float u = (x - 0.5f) * c + (y - 0.5f) * s;
        float ext = 0.5f * (MathF.Abs(c) + MathF.Abs(s));
        return Math.Clamp(u / (2f * ext) + 0.5f, 0f, 1f);
    }

    public static float AngleV(float deg, float x, float y)
    {
        float rad = (deg + 90f) * (MathF.PI / 180f);
        float c = MathF.Cos(rad), s = MathF.Sin(rad);
        float u = (x - 0.5f) * c + (y - 0.5f) * s;
        float ext = 0.5f * (MathF.Abs(c) + MathF.Abs(s));
        return Math.Clamp(u / (2f * ext) + 0.5f, 0f, 1f);
    }

    public static int ParsePalette(string? raw, Span<RgbColor> dest, ReadOnlySpan<RgbColor> fallback)
    {
        int cap = Math.Min(dest.Length, MaxPaletteColors);
        int n = 0;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            int start = 0;
            for (int i = 0; i <= raw.Length; i++)
            {
                if (i == raw.Length || raw[i] == ',' || raw[i] == ';')
                {
                    if (i > start)
                    {
                        var tok = raw.AsSpan(start, i - start).Trim();
                        if (tok.Length > 0 && n < cap)
                        {
                            string sTok = tok.ToString();
                            if (RgbColor.TryFromHex(sTok, out var parsed))
                                dest[n++] = parsed;
                            else
                                System.Diagnostics.Trace.TraceWarning($"[TopLapRgb] Ignored invalid palette color token '{sTok}'.");
                        }
                    }
                    start = i + 1;
                }
            }
        }
        if (n == 0)
        {
            for (int i = 0; i < fallback.Length && i < cap; i++) dest[n++] = fallback[i];
        }
        else
        {
            for (int i = 0; i < fallback.Length && n < MinPaletteColors; i++)
            {
                bool dup = false;
                for (int j = 0; j < n; j++)
                    if (dest[j] == fallback[i]) { dup = true; break; }
                if (!dup) dest[n++] = fallback[i];
            }
            for (int i = 0; i < fallback.Length && n < MinPaletteColors; i++) dest[n++] = fallback[i];
        }
        return Math.Clamp(n, 1, MaxPaletteColors);
    }

    public static RgbColor PaletteAt(ReadOnlySpan<RgbColor> pal, int count, float t, bool bounce)
    {
        if (count <= 0) return default;
        if (count == 1) return pal[0];
        if (bounce)
        {
            t = Fold01(t) * (count - 1);
            int i = Math.Min((int)t, count - 2);
            return RgbColor.Lerp(pal[i], pal[i + 1], t - i);
        }
        t = Frac(t) * count;
        int j = (int)t;
        return RgbColor.Lerp(pal[j], pal[(j + 1) % count], t - j);
    }

    public static RgbColor PaletteClamp(ReadOnlySpan<RgbColor> pal, int count, float t)
    {
        if (count <= 0) return default;
        if (count == 1) return pal[0];
        t = Math.Clamp(t, 0f, 1f) * (count - 1);
        int i = Math.Min((int)t, count - 2);
        return RgbColor.Lerp(pal[i], pal[i + 1], t - i);
    }

    /// <summary>前景叠在背景上（线性光预乘 source-over），返回直通 sRGB + Alpha。</summary>
    public static RgbColor Compose(RgbColor fg, RgbColor bg)
    {
        if (fg.A == 255) return new RgbColor(fg.R, fg.G, fg.B, 255);
        if (fg.A == 0) return bg;
        if (bg.A == 0) return fg;
        return LinearRgba.Compose(LinearRgba.FromRgb(fg), LinearRgba.FromRgb(bg)).ToSrgb();
    }

    public static RgbColor Lit(RgbColor bg, RgbColor col, float inten)
    {
        inten = Math.Clamp(inten, 0f, 1f);
        return Compose(new RgbColor(col.R, col.G, col.B, RgbColor.ToByte(inten * 255f)), bg);
    }

    public static RgbColor Lit(ColorSet c, RgbColor col, float inten) => Lit(c.Bg, col, inten);

    /// <summary>光能叠加：预乘线性光相加，重叠光点只增亮不互相压暗；结果 Alpha 同步承载总光量供引擎出口还原。</summary>
    public static void Glow(ref RgbColor dst, RgbColor col, float inten)
    {
        if (!(inten > 0f)) return;
        if (inten > 1f) inten = 1f;
        var dl = LinearRgba.FromRgb(dst);
        float aOut = MathF.Min(1f, dl.A + inten);
        float inv = 1f / aOut;
        float r = MathF.Min(dl.R + LinearRgba.SrgbToLinear(col.R) * inten, aOut) * inv;
        float g = MathF.Min(dl.G + LinearRgba.SrgbToLinear(col.G) * inten, aOut) * inv;
        float b = MathF.Min(dl.B + LinearRgba.SrgbToLinear(col.B) * inten, aOut) * inv;
        dst = new RgbColor(
            RgbColor.ToByte(LinearRgba.ToSrgb(r) * 255f),
            RgbColor.ToByte(LinearRgba.ToSrgb(g) * 255f),
            RgbColor.ToByte(LinearRgba.ToSrgb(b) * 255f),
            RgbColor.ToByte(aOut * 255f));
    }
}

internal sealed class ColorSet
{
    public RgbColor C1 = new(255, 255, 255);
    public RgbColor C2 = new(255, 255, 255);
    public RgbColor Bg = RgbColor.Transparent;
    public bool Bounce => true;
    public int Mode;
    public readonly RgbColor[] Pal = new RgbColor[Fx.MaxPaletteColors];
    public int PalCount = 2;

    public void Load(ParamReader p, ReadOnlySpan<RgbColor> fallbackPalette, bool hasBg = true)
    {
        if (p.Has("color")) C1 = p.GetColor("color");
        if (p.Has("color2")) C2 = p.GetColor("color2");
        string mode = p.GetString("colorMode");
        Mode = ParseColorMode(mode);
        if (Mode < 0) Mode = ParseColorMode(p.GetDefault("colorMode")) is int fallback and >= 0 ? fallback : 0;
        if (hasBg && p.Has("bgColor")) Bg = p.GetColor("bgColor");
        if (p.Has("palette"))
        {
            PalCount = Fx.ParsePalette(p.GetString("palette"), Pal, fallbackPalette);
        }
        else
        {
            PalCount = 0;
            for (int i = 0; i < fallbackPalette.Length && i < Fx.MaxPaletteColors; i++) Pal[PalCount++] = fallbackPalette[i];
        }
        if (PalCount < 1)
        {
            Pal[0] = C2;
            PalCount = 1;
        }
    }

    public RgbColor At(float t) => Mode switch
    {
        0 => C1,
        1 => RgbColor.Lerp(C1, C2, Fx.Fold01(t)),
        _ => Fx.PaletteAt(Pal, PalCount, t, Bounce),
    };

    private static int ParseColorMode(string mode) => mode switch
    {
        "single" => 0,
        "dual" => 1,
        "multi" => 2,
        _ => -1,
    };
}
