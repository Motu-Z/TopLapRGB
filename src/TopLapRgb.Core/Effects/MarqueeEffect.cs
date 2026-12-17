namespace TopLapRgb.Core.Effects;

public sealed class MarqueeEffect : LightEffect
{
    public const string EffectId = "marquee";

    private static readonly string[] Styles = ["行序推进", "蛇形折返", "并行交错", "外框环绕"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "行序推进"),
        S.Mode(Opts.Color3, "单色"),
        S.Color("color", "主色", "#ffd23f"),
        S.Color("color2", "次色", "#ff7a1a"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Loop(),
        S.Slider("tail", "拖尾长度", "0.12", 0.02, 0.5, 0.01),
        S.Bool("reverse", "反向", "false"),
        S.Slider("speed", "速度", "5", 1, 10, 1),
        S.Bg(),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _tail = 0.12f;
    private bool _reverse;
    private float _speed = 5f;
    private float[]? _ring;
    private int _ringN;

    public override string Id => EffectId;
    public override string Name => "跑马";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _tail = MathF.Max(0.01f, p.GetFloat("tail"));
        _reverse = p.GetBool("reverse");
        _speed = p.GetFloat("speed");
    }

    private void EnsureRing(ReadOnlySpan<LedPoint> leds)
    {
        if (_ring != null && _ringN == leds.Length) return;
        _ringN = leds.Length;
        _ring = new float[leds.Length];
        Array.Fill(_ring, -1f);
        if (leds.Length == 0) return;
        int rows = leds[0].Rows;
        var order = new List<int>(leds.Length);
        foreach (var l in leds) // span can't be captured in iterator? plain loops
        {
            if (l.Row == 0) order.Add(l.Index);
        }
        if (rows >= 2)
        {
            for (int i = 0; i < leds.Length; i++)
            {
                var l = leds[i];
                if (l.Row > 0 && l.Row < rows - 1 && l.Col == l.RowLen - 1) order.Add(l.Index);
            }
            for (int i = leds.Length - 1; i >= 0; i--)
            {
                if (leds[i].Row == rows - 1) order.Add(leds[i].Index);
            }
            for (int i = leds.Length - 1; i >= 0; i--)
            {
                var l = leds[i];
                if (l.Row > 0 && l.Row < rows - 1 && l.Col == 0) order.Add(l.Index);
            }
        }
        int n = order.Count;
        for (int k = 0; k < n; k++) _ring[order[k]] = (k + 0.5f) / n;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        var bg = _c.BgOrTransparent();
        float t = (float)(ctx.Time * Fx.Rate(_speed)) * (_reverse ? -1f : 1f);
        int n = leds.Length;
        if (_style == 3) EnsureRing(leds);
        float rowsF = n > 0 ? MathF.Max(1, leds[0].Rows) : 1f;
        float headMain = Fx.Frac(t);
        for (int i = 0; i < n; i++)
        {
            var l = leds[i];
            float u;
            float head = headMain;
            if (_style == 0)
            {
                u = (i + 0.5f) / n;
            }
            else if (_style == 1)
            {
                int seq = l.RowStart + (((l.Row & 1) != 0) ? (l.RowLen - 1 - l.Col) : l.Col);
                u = (seq + 0.5f) / n;
            }
            else if (_style == 2)
            {
                u = ((l.Row & 1) != 0) ? 1f - l.X : l.X;
                head = Fx.Frac(t + l.Row / rowsF);
            }
            else
            {
                u = _ring != null ? _ring[i] : -1f;
                if (u < 0f)
                {
                    frame[i] = bg;
                    continue;
                }
            }
            float d = Fx.Frac(head - u);
            if (d >= _tail)
            {
                frame[i] = bg;
                continue;
            }
            float f = 1f - d / _tail;
            var col = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C2, _c.C1, f)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, u * 0.9f + 0.05f * head, _c.Bounce);
            frame[i] = Fx.Lit(_c, col, f);
        }
    }
}
