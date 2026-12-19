using TopLapRgb.Core.Effects;

namespace TopLapRgb.Core;

public static class EffectCatalog
{
    private static readonly object Gate = new();
    private static readonly List<(string Id, Func<LightEffect> Factory)> Entries = [];
    private static readonly Dictionary<string, Func<LightEffect>> Map = new(StringComparer.Ordinal);

    static EffectCatalog()
    {
        Add(StaticEffect.EffectId, () => new StaticEffect());
        Add(BreathingEffect.EffectId, () => new BreathingEffect());
        Add(StrobeEffect.EffectId, () => new StrobeEffect());
        Add(ColorCycleEffect.EffectId, () => new ColorCycleEffect());
        Add(AuroraEffect.EffectId, () => new AuroraEffect());
        Add(WaveEffect.EffectId, () => new WaveEffect());
        Add(VortexEffect.EffectId, () => new VortexEffect());
        Add(MarqueeEffect.EffectId, () => new MarqueeEffect());
        Add(ScanEffect.EffectId, () => new ScanEffect());
        Add(MeteorEffect.EffectId, () => new MeteorEffect());
        Add(RainEffect.EffectId, () => new RainEffect());
        Add(SparkleEffect.EffectId, () => new SparkleEffect());
        Add(FireEffect.EffectId, () => new FireEffect());
        Add(LightningEffect.EffectId, () => new LightningEffect());
        Add(RippleEffect.EffectId, () => new RippleEffect());
        Add(ReactiveEffect.EffectId, () => new ReactiveEffect());
        Add(HeatmapEffect.EffectId, () => new HeatmapEffect());
        Add(ScreenAmbientEffect.EffectId, () => new ScreenAmbientEffect());
        Add(AudioVizEffect.EffectId, () => new AudioVizEffect());
        Add(SysTelemetryEffect.EffectId, () => new SysTelemetryEffect());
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
        return new StaticEffect();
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
