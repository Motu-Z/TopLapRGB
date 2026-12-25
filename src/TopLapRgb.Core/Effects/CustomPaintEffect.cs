namespace TopLapRgb.Core.Effects;

public sealed class CustomPaintEffect : LightEffect
{
    public const string EffectId = "custom-paint";

    private static readonly ParamDef[] Defs = [];

    private int _ledCount;

    public Dictionary<int, RgbColor> KeyColors { get; } = new();

    public override string Id => EffectId;
    public override string Name => "逐键涂色";
    public override string MinCap => "perkey";
    public override bool IsStatic => true;
    public override bool SupportsKeyColors => true;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Attach(int ledCount) => _ledCount = ledCount;

    public override void SetKeyColors(IReadOnlyDictionary<int, string>? keyColors)
    {
        KeyColors.Clear();
        if (keyColors == null) return;
        foreach (var kv in keyColors)
        {
            if (kv.Key >= 0 && (_ledCount <= 0 || kv.Key < _ledCount) && RgbColor.TryFromHex(kv.Value, out var c))
                KeyColors[kv.Key] = c;
        }
    }

    public override void Configure(ParamReader p) { }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        int count = Math.Min(frame.Length, ctx.Leds.Length);
        frame[..count].Fill(RgbColor.Transparent);
        foreach (var kv in KeyColors)
        {
            if ((uint)kv.Key < (uint)count)
                frame[kv.Key] = kv.Value;
        }
    }

    public override void Reset() => KeyColors.Clear();
}
