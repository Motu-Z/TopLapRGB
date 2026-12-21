namespace TopLapRgb.Core.Effects;

public sealed class RainEffect : LightEffect
{
    public const string EffectId = "rain";
    private const int MaxDrops = 24;

    private static readonly string[] Styles = ["vertical", "digital", "slant"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "vertical"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#4aa8ff"),
        S.Color("color2", "次色", "#9fe8ff"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Direction("60", S.When("style", "slant")),
        S.Bool("reverse", "反向", "false"),
        S.Slider("density", "密度", "0.45", 0, 1, 0.05),
        S.Slider("trail", "尾迹长度", "0.18", 0.05, 0.5, 0.01),
        S.Speed("速度", "0.45"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private readonly float[] _dropX = new float[MaxDrops];
    private readonly float[] _dropY = new float[MaxDrops];
    private readonly float[] _dropRate = new float[MaxDrops];
    private float[]? _level;
    private RgbColor[]? _color;
    private int[]? _rowStart;
    private int[]? _rowLen;
    private int _rows;
    private float _medianW = 0.045f;
    private int _style;
    private float _dir = 60f;
    private bool _reverse;
    private float _density = 0.45f;
    private float _trail = 0.18f;
    private float _speed = 0.45f;
    private int _active = 2;
    private bool _poolInit;
    private double _lastTime = double.NaN;

    public override string Id => EffectId;
    public override string Name => "雨滴";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _dir = p.GetFloat("direction");
        _reverse = p.GetBool("reverse");
        _density = Math.Clamp(p.GetFloat("density"), 0f, 1f);
        _trail = MathF.Max(0.02f, p.GetFloat("trail"));
        _speed = p.GetFloat("speed");
        _active = Math.Clamp(2 + (int)MathF.Round(_density * 14f), 2, MaxDrops);
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        if (_level == null || _level.Length != leds.Length)
        {
            _level = new float[leds.Length];
            _color = new RgbColor[leds.Length];
        }
        if (leds.Length == 0) return;
        int rows = leds[0].Rows;
        if (_rowStart == null || _rowStart.Length != rows)
        {
            _rowStart = new int[rows];
            _rowLen = new int[rows];
        }
        for (int i = 0; i < leds.Length; i++)
        {
            int r = leds[i].Row;
            if ((uint)r >= (uint)rows) continue;
            _rowStart![r] = leds[i].RowStart;
            _rowLen![r] = leds[i].RowLen;
        }
        _rows = rows;
        var widths = new float[leds.Length];
        for (int i = 0; i < leds.Length; i++) widths[i] = leds[i].Width;
        Array.Sort(widths);
        _medianW = MathF.Max(0.045f, widths[widths.Length / 2]);
    }

    private void InitPool(float t, float rate, float speedMul)
    {
        float span = 1f + _trail;
        for (int k = 0; k < MaxDrops; k++)
        {
            float h1 = Fx.Hash(k * 131 + 17);
            float h2 = Fx.Hash(k * 733 + 29);
            _dropX[k] = h1;
            _dropRate[k] = 0.55f + 0.9f * Fx.Hash(k * 977 + 7);
            _dropY[k] = Fx.Frac(t * rate * speedMul * _dropRate[k] + h2) * span;
        }
        _poolInit = true;
    }

    private void Advance(double time, float dt, float rate, float speedMul)
    {
        float span = 1f + _trail;
        if (!_poolInit || double.IsNaN(_lastTime) || time < _lastTime)
        {
            InitPool((float)time, rate, speedMul);
        }
        else if (time > _lastTime)
        {
            float step = dt > 0f ? dt : (float)(time - _lastTime);
            for (int k = 0; k < MaxDrops; k++)
            {
                float y = _dropY[k] + step * rate * speedMul * _dropRate[k];
                _dropY[k] = y - span * MathF.Floor(y / span);
            }
        }
        _lastTime = time;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        var leds = ctx.Leds;
        var bg = _c.Bg;
        float speedMul = _style == 1 ? 1.7f : _style == 2 ? 1.25f : 1f;
        Advance(ctx.Time, ctx.Dt, Fx.Rate(_speed), speedMul);
        if (_level == null || _level.Length != leds.Length || _color == null) return;
        Array.Clear(_level);
        if (leds.Length == 0 || _rowStart == null || _rowLen == null) return;

        float trail = _trail;
        float hitLimit = _medianW * 0.65f;
        int active = Math.Min(_active, MaxDrops);
        for (int k = 0; k < active; k++)
        {
            float dropX = _dropX[k];
            float head = _dropY[k];
            float h1 = Fx.Hash(k * 131 + 13), h2 = Fx.Hash(k * 733 + 7);
            for (int r = 0; r < _rows; r++)
            {
                int rs = _rowStart[r], rl = _rowLen[r];
                if (rl <= 0) continue;
                int best = -1;
                float bestDist = float.MaxValue, bestAlongDist = float.MaxValue;
                for (int j = rs; j < rs + rl; j++)
                {
                    var cand = leds[j];
                    float across = _style == 2 ? Fx.AngleV(_dir, cand.X, cand.Y) : cand.X;
                    float dist = MathF.Abs(across - dropX);
                    if (dist > bestDist + 1e-4f) continue;
                    float alongRaw = _style == 2 ? Fx.AngleU(_dir, cand.X, cand.Y) : cand.Y;
                    if (_reverse) alongRaw = 1f - alongRaw;
                    float ad = MathF.Abs(alongRaw - head);
                    if (dist < bestDist - 1e-4f || ad < bestAlongDist)
                    {
                        best = j;
                        bestDist = dist;
                        bestAlongDist = ad;
                    }
                }
                if (best < 0 || bestDist > hitLimit) continue;
                var l = leds[best];
                float along = _style == 2 ? Fx.AngleU(_dir, l.X, l.Y) : l.Y;
                if (_reverse) along = 1f - along;
                float d = head - along;
                if (d < 0f || d >= trail) continue;
                float f;
                if (_style == 0)
                {
                    f = (1f - d / trail) * (0.55f + 0.45f * h2);
                }
                else if (_style == 1)
                {
                    float fade = MathF.Pow(1f - d / trail, 1.8f);
                    float headBoost = d < 0.035f ? 1f : 0.7f;
                    int seg = (int)(d * 14f);
                    float flick = 0.7f + 0.3f * Fx.Hash(k * 37 + seg * 101 + (int)MathF.Floor(t * 14f) * 13);
                    f = fade * headBoost * flick;
                }
                else
                {
                    f = (1f - d / trail) * (0.6f + 0.4f * h2);
                }
                if (f <= _level[best]) continue;
                _level[best] = f;
                _color![best] = _c.Mode == 0 ? _c.C1
                    : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, h2)
                    : Fx.PaletteAt(_c.Pal, _c.PalCount, k * 0.27f + h1, _c.Bounce);
            }
        }

        for (int i = 0; i < leds.Length; i++)
        {
            float f = _level[i];
            frame[i] = f > 0.01f ? Fx.Lit(_c, _color![i], MathF.Min(1f, f)) : bg;
        }
    }
}
