using System.Diagnostics;
using TopLapRgb.Core.Effects;

namespace TopLapRgb.Core;

public static class EffectCatalog
{
    private static readonly object Gate = new();
    private static readonly List<(string Id, Func<LightEffect> Factory)> Entries = [];
    private static readonly Dictionary<string, Func<LightEffect>> Map = new(StringComparer.Ordinal);

    /// <summary>可选告警回调：宿主可将未知灯效 ID 接入正式日志系统。</summary>
    public static Action<string>? OnUnknownEffect { get; set; }

    static EffectCatalog()
    {
        // 静态类 (3)
        Add(StaticSolidEffect.EffectId, () => new StaticSolidEffect());
        Add(StaticGradientEffect.EffectId, () => new StaticGradientEffect());
        Add(StaticZoneEffect.EffectId, () => new StaticZoneEffect());

        // 动态类 (11)
        Add(BreathingEffect.EffectId, () => new BreathingEffect());
        Add(RainbowEffect.EffectId, () => new RainbowEffect());
        Add(FlowEffect.EffectId, () => new FlowEffect());
        Add(WaveEffect.EffectId, () => new WaveEffect());
        Add(VortexEffect.EffectId, () => new VortexEffect());
        Add(ScanEffect.EffectId, () => new ScanEffect());
        Add(MarqueeEffect.EffectId, () => new MarqueeEffect());
        Add(RainEffect.EffectId, () => new RainEffect());
        Add(SparkleEffect.EffectId, () => new SparkleEffect());
        Add(FireEffect.EffectId, () => new FireEffect());
        Add(LightningEffect.EffectId, () => new LightningEffect());

        // 交互类 (5)
        Add(ReactiveKeyEffect.EffectId, () => new ReactiveKeyEffect());
        Add(ReactiveZoneEffect.EffectId, () => new ReactiveZoneEffect());
        Add(RippleEffect.EffectId, () => new RippleEffect());
        Add(BeamEffect.EffectId, () => new BeamEffect());
        Add(HeatmapEffect.EffectId, () => new HeatmapEffect());

        // 联动类 (3)
        Add(AudioVizEffect.EffectId, () => new AudioVizEffect());
        Add(ScreenAmbientEffect.EffectId, () => new ScreenAmbientEffect());
        Add(SystemStatusEffect.EffectId, () => new SystemStatusEffect());

        // 自定义类 (按需选用，无内置默认值)
        Add(CustomPaintEffect.EffectId, () => new CustomPaintEffect());
    }

    private static void Add(string id, Func<LightEffect> factory)
    {
        Entries.Add((id, factory));
        Map[id] = factory;
    }

    public static LightEffect Create(string? id)
    {
        if (!string.IsNullOrEmpty(id))
        {
            Func<LightEffect>? factory;
            lock (Gate) Map.TryGetValue(id, out factory);
            if (factory != null) return factory();
        }

        string msg = $"Unknown effect id '{id ?? "<null>"}', falling back to '{StaticSolidEffect.EffectId}'.";
        Trace.TraceWarning($"[TopLapRgb] {msg}");
        var hook = OnUnknownEffect;
        hook?.Invoke(msg);
        return new StaticSolidEffect();
    }

    /// <summary>双色模式下次色是否仅作暗部修饰（未知效果按否处理）。</summary>
    public static bool IsDualSecondaryShading(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        Func<LightEffect>? factory;
        lock (Gate) Map.TryGetValue(id, out factory);
        return factory != null && factory().DualSecondaryIsShading;
    }

    public static bool Contains(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        lock (Gate) return Map.ContainsKey(id);
    }

    public static IReadOnlyList<LightEffect> CreateAll()
    {
        Func<LightEffect>[] factories;
        lock (Gate) factories = Entries.Select(e => e.Factory).ToArray();
        var result = new LightEffect[factories.Length];
        for (int i = 0; i < factories.Length; i++) result[i] = factories[i]();
        return result;
    }

    public static void Register(string id, Func<LightEffect> factory)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Effect id is required.", nameof(id));
        ArgumentNullException.ThrowIfNull(factory);
        lock (Gate)
        {
            if (Map.ContainsKey(id)) throw new InvalidOperationException($"Effect '{id}' is already registered.");
            Add(id, factory);
        }
    }
}
