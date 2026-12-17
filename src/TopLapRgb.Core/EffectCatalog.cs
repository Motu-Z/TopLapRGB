using TopLapRgb.Core.Effects;

namespace TopLapRgb.Core;

public static class EffectCatalog
{
    public static LightEffect Create(string? id) => id switch
    {
        BreathingEffect.EffectId => new BreathingEffect(),
        StrobeEffect.EffectId => new StrobeEffect(),
        ColorCycleEffect.EffectId => new ColorCycleEffect(),
        AuroraEffect.EffectId => new AuroraEffect(),
        WaveEffect.EffectId => new WaveEffect(),
        VortexEffect.EffectId => new VortexEffect(),
        MarqueeEffect.EffectId => new MarqueeEffect(),
        ScanEffect.EffectId => new ScanEffect(),
        MeteorEffect.EffectId => new MeteorEffect(),
        RainEffect.EffectId => new RainEffect(),
        SparkleEffect.EffectId => new SparkleEffect(),
        FireEffect.EffectId => new FireEffect(),
        LightningEffect.EffectId => new LightningEffect(),
        RippleEffect.EffectId => new RippleEffect(),
        ReactiveEffect.EffectId => new ReactiveEffect(),
        HeatmapEffect.EffectId => new HeatmapEffect(),
        ScreenAmbientEffect.EffectId => new ScreenAmbientEffect(),
        AudioVizEffect.EffectId => new AudioVizEffect(),
        SysTelemetryEffect.EffectId => new SysTelemetryEffect(),
        _ => new StaticEffect(),
    };

    public static IReadOnlyList<LightEffect> CreateAll() =>
    [
        new StaticEffect(),
        new BreathingEffect(),
        new StrobeEffect(),
        new ColorCycleEffect(),
        new AuroraEffect(),
        new WaveEffect(),
        new VortexEffect(),
        new MarqueeEffect(),
        new ScanEffect(),
        new MeteorEffect(),
        new RainEffect(),
        new SparkleEffect(),
        new FireEffect(),
        new LightningEffect(),
        new RippleEffect(),
        new ReactiveEffect(),
        new HeatmapEffect(),
        new ScreenAmbientEffect(),
        new AudioVizEffect(),
        new SysTelemetryEffect(),
    ];
}
