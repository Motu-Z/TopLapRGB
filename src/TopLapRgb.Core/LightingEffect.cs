using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

public readonly ref struct EffectContext
{
    public EffectContext(double time, float dt, ReadOnlySpan<LedPoint> leds,
        IAudioSpectrumSource? audio = null, IScreenSampleSource? screen = null, ITelemetryProvider? telemetry = null)
    {
        Time = time;
        Dt = dt;
        Leds = leds;
        Audio = audio;
        Screen = screen;
        Telemetry = telemetry;
    }

    public double Time { get; }
    public float Dt { get; }
    public ReadOnlySpan<LedPoint> Leds { get; }
    public IAudioSpectrumSource? Audio { get; }
    public IScreenSampleSource? Screen { get; }
    public ITelemetryProvider? Telemetry { get; }
}

public abstract class LightEffect
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual string MinCap => "perkey";
    public virtual bool RequiresAudio => false;
    public virtual bool IsStatic => false;
    public virtual bool SupportsKeyColors => false;
    public abstract IReadOnlyList<ParamDef> Schema { get; }

    public abstract void Configure(ParamReader p);

    public virtual void Attach(int ledCount) { }

    public virtual void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey) => Attach(leds.Length);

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
    OneZone,
    FourZone,
    PerKey,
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
    public const string GroupColor = "色彩";
    public const string GroupMotion = "动态";

    public static readonly RgbColor[] Rainbow =
    [
        RgbColor.FromHex("#ff3b30"), RgbColor.FromHex("#ffcc00"), RgbColor.FromHex("#34c759"),
        RgbColor.FromHex("#00b7ff"), RgbColor.FromHex("#5856d6"), RgbColor.FromHex("#ff2d92"),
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

    // cycles per second for normalized speed dial 0..1
    public static float Rate(float speed) => 0.12f + Math.Clamp(speed, 0f, 1f) * 0.72f;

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
                        if (tok.Length > 0 && n < dest.Length) dest[n++] = RgbColor.FromHex(tok.ToString());
                    }
                    start = i + 1;
                }
            }
        }
        if (n == 0)
        {
            for (int i = 0; i < fallback.Length && i < dest.Length; i++) dest[n++] = fallback[i];
        }
        return Math.Clamp(n, 1, 6);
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

    public static RgbColor Lit(ColorSet c, RgbColor col, float inten)
    {
        inten = Math.Clamp(inten, 0f, 1f);
        return c.BgEnabled
            ? RgbColor.Lerp(c.Bg, col, inten) with { A = 255 }
            : new RgbColor(col.R, col.G, col.B, RgbColor.ToByte(inten * 255f));
    }

    public static void Glow(ref RgbColor dst, RgbColor col, float inten, bool opaqueBg)
    {
        if (inten <= 0f) return;
        if (opaqueBg)
        {
            dst = new RgbColor(
                RgbColor.ToByte(dst.R + (col.R - dst.R) * inten),
                RgbColor.ToByte(dst.G + (col.G - dst.G) * inten),
                RgbColor.ToByte(dst.B + (col.B - dst.B) * inten), 255);
            return;
        }
        byte a = RgbColor.ToByte(MathF.Min(1f, inten) * 255f);
        if (a > dst.A) dst = new RgbColor(col.R, col.G, col.B, a);
    }
}

internal sealed class ColorSet
{
    public RgbColor C1 = new(255, 255, 255);
    public RgbColor C2 = new(255, 255, 255);
    public RgbColor Bg = new(0, 0, 0);
    public bool BgEnabled;
    public bool Bounce = true;
    public int Mode;
    public readonly RgbColor[] Pal = new RgbColor[6];
    public int PalCount = 2;

    public void Load(ParamReader p, ReadOnlySpan<RgbColor> fallbackPalette, bool hasBg = true, bool hasLoop = true)
    {
        if (p.Has("color")) C1 = p.GetColor("color");
        if (p.Has("color2")) C2 = p.GetColor("color2");
        string mode = p.GetString("colorMode");
        Mode = ParseColorMode(mode);
        if (Mode < 0) Mode = ParseColorMode(p.GetDefault("colorMode")) is int fallback and >= 0 ? fallback : 0;
        if (hasLoop && p.Has("paletteLoop")) Bounce = p.GetEnum("paletteLoop") == 1;
        if (hasBg && p.Has("bgEnabled"))
        {
            BgEnabled = p.GetBool("bgEnabled");
            Bg = p.GetColor("bgColor");
        }
        if (p.Has("palette"))
        {
            PalCount = Fx.ParsePalette(p.GetString("palette"), Pal, fallbackPalette);
        }
        else
        {
            PalCount = 0;
            for (int i = 0; i < fallbackPalette.Length && i < 6; i++) Pal[PalCount++] = fallbackPalette[i];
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

    public RgbColor BgOrTransparent() => BgEnabled ? new RgbColor(Bg.R, Bg.G, Bg.B, 255) : RgbColor.Transparent;

    private static int ParseColorMode(string mode) => mode switch
    {
        "single" => 0,
        "dual" => 1,
        "multi" => 2,
        _ => -1,
    };
}
