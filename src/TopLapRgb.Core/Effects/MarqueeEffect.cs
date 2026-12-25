namespace TopLapRgb.Core.Effects;

public sealed class MarqueeEffect : LightEffect
{
    public const string EffectId = "marquee";

    private static readonly string[] Styles = ["row", "snake", "interleave", "border"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "row"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#ffd23f", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#ff7a1a", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Slider("trail", "拖尾长度", "3", 1, 12, 1),
        S.Bool("reverse", "反向", "false"),
        S.Speed("速率", "1.0"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private float _trailKeys = 3f;
    private bool _reverse;
    private float _speed = Fx.SpeedDefault;
    private float[]? _ring;
    private ulong _ringSig;

    public override string Id => EffectId;
    public override string Name => "跑马";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _trailKeys = Math.Clamp(MathF.Round(p.GetFloat("trail")), 1f, 12f);
        _reverse = p.GetBool("reverse");
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        EnsureRing(leds);
    }

    private static ulong RingSignature(ReadOnlySpan<LedPoint> leds)
    {
        ulong h = 14695981039346656037UL;
        foreach (var l in leds)
        {
            h = (h ^ (uint)l.Index) * 1099511628211UL;
            h = (h ^ BitConverter.SingleToUInt32Bits(l.X)) * 1099511628211UL;
            h = (h ^ BitConverter.SingleToUInt32Bits(l.Y)) * 1099511628211UL;
            h = (h ^ BitConverter.SingleToUInt32Bits(l.Width)) * 1099511628211UL;
            h = (h ^ BitConverter.SingleToUInt32Bits(l.Height)) * 1099511628211UL;
        }
        return h;
    }

    private void EnsureRing(ReadOnlySpan<LedPoint> leds)
    {
        ulong sig = RingSignature(leds);
        if (_ring != null && _ring.Length == leds.Length && _ringSig == sig) return;
        _ringSig = sig;
        _ring = new float[leds.Length];
        Array.Fill(_ring, -1f);
        if (leds.Length == 0) return;

        const float tol = 0.005f;
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue;
        for (int i = 0; i < leds.Length; i++)
        {
            var l = leds[i];
            minX = MathF.Min(minX, l.X - l.Width * 0.5f);
            maxX = MathF.Max(maxX, l.X + l.Width * 0.5f);
            minY = MathF.Min(minY, l.Y - l.Height * 0.5f);
        }

        var order = new List<int>(leds.Length);
        var used = new bool[leds.Length];
        void Append(List<(int Index, float Key)> edge, bool asc)
        {
            edge.Sort((a, b) => asc ? a.Key.CompareTo(b.Key) : b.Key.CompareTo(a.Key));
            foreach (var e in edge)
            {
                if (used[e.Index]) continue;
                used[e.Index] = true;
                order.Add(e.Index);
            }
        }

        // 顶边：按几何外框，左→右
        var top = new List<(int, float)>();
        for (int i = 0; i < leds.Length; i++)
            if (leds[i].Y - leds[i].Height * 0.5f <= minY + tol) top.Add((i, leds[i].X));
        Append(top, true);

        // 右边：按几何外框，上→下
        var right = new List<(int, float)>();
        for (int i = 0; i < leds.Length; i++)
            if (leds[i].X + leds[i].Width * 0.5f >= maxX - tol) right.Add((i, leds[i].Y));
        Append(right, true);

        // 底边：下方无其他键遮挡（兼容方向键下凸），右→左
        var bottom = new List<(int, float)>();
        for (int i = 0; i < leds.Length; i++)
        {
            var a = leds[i];
            float aB = a.Y + a.Height * 0.5f;
            float aL = a.X - a.Width * 0.5f, aR = a.X + a.Width * 0.5f;
            bool blocked = false;
            for (int j = 0; j < leds.Length; j++)
            {
                if (j == i) continue;
                var b = leds[j];
                if (b.Y - b.Height * 0.5f < aB - tol) continue;
                float bL = b.X - b.Width * 0.5f, bR = b.X + b.Width * 0.5f;
                if (MathF.Min(aR, bR) - MathF.Max(aL, bL) > tol) { blocked = true; break; }
            }
            if (!blocked) bottom.Add((i, a.X));
        }
        Append(bottom, false);

        // 左边：按几何外框，下→上
        var left = new List<(int, float)>();
        for (int i = 0; i < leds.Length; i++)
            if (leds[i].X - leds[i].Width * 0.5f <= minX + tol) left.Add((i, leds[i].Y));
        Append(left, false);

        int n = order.Count;
        for (int k = 0; k < n; k++) _ring[order[k]] = (k + 0.5f) / n;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        var bg = _c.Bg;
        double td = ctx.Time * Fx.Rate(_speed) * (_reverse ? -1.0 : 1.0);
        float t = (float)(td - Math.Floor(td));
        int n = Math.Min(frame.Length, leds.Length);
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
                u = _ring != null && i < _ring.Length ? _ring[i] : -1f;
                if (u < 0f)
                {
                    frame[i] = bg;
                    continue;
                }
            }
            float spanKeys = _style == 2 ? (l.RowLen > 0 ? l.RowLen : 16f) : MathF.Max(1f, n);
            float trailNorm = Math.Clamp(_trailKeys / spanKeys, 0.01f, 0.99f);
            float d = Fx.Frac(head - u);
            if (d >= trailNorm)
            {
                frame[i] = bg;
                continue;
            }
            float f = 1f - d / trailNorm;
            var col = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C2, _c.C1, f)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, u * 0.9f + 0.05f * head, _c.Bounce);
            frame[i] = Fx.Lit(_c, col, f);
        }
    }
}
