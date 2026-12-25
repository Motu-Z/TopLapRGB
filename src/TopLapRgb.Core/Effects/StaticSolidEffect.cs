namespace TopLapRgb.Core.Effects;

public sealed class StaticSolidEffect : LightEffect
{
    public const string EffectId = "static-solid";

    private static readonly ParamDef[] Defs =
    [
        S.Color("color", "主色", "#ffffff"),
    ];

    private RgbColor _color = new(255, 255, 255);

    public override string Id => EffectId;
    public override string Name => "单色";
    public override string MinCap => "1zone";
    public override bool IsStatic => true;
    public override bool SupportsKeyColors => false;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _color = p.GetColor("color");
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        int count = Math.Min(frame.Length, ctx.Leds.Length);
        frame[..count].Fill(_color);
    }
}
