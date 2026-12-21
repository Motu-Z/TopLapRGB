namespace TopLapRgb.Core.Effects;

public sealed class MeteorEffect : LightEffect
{
    public const string EffectId = "meteor";
    private const int MaxDrops = 24;

    private static readonly string[] Styles = ["random", "volley"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "random"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#9fe8ff"),
        S.Color("color2", "次色", "#3b6bff"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Direction(),
        S.Slider("density", "轨道密度", "0.5", 0, 1, 0.05),
        S.Slider("tail", "拖尾长度", "0.2", 0.05, 0.5, 0.01),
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
    private float _dir;
    private float _density = 0.5f;
    private float _tail = 0.2f;
    private float _speed = 0.45f;
    private int _active = 2;
    private bool _poolInit;
    private double _lastTime = double.NaN;

    public override string Id => EffectId;
    public override string Name => "流星";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _dir = p.GetFloat("direction");
        _density = Math.Clamp(p.GetFloat("density"), 0f, 1f);
        _tail = MathF.Max(0.02f, p.GetFloat("tail"));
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

    private void InitPool(float t, float rate)
    {
        float span = 1f + _tail;
        for (int k = 0; k < MaxDrops; k++)
        {
            float h1 = Fx.Hash(k * 131 + 17);
            float h2 = Fx.Hash(k * 733 + 29);
            _dropX[k] = h1;
            _dropRate[k] = _style == 0 ? 0.55f + 0.65f * h2 : 1f;
            _dropY[k] = Fx.Frac(t * rate * _dropRate[k] + Fx.Hash(k * 977 + 3)) * span;
        }
        _poolInit = true;
    }

    private void Advance(double time, float dt, float rate)
    {
        float span = 1f + _tail;
        if (!_poolInit || double.IsNaN(_lastTime) || time < _lastTime)
        {
            InitPool((float)time, rate);
        }
        else if (time > _lastTime)
        {
            float step = dt > 0f ? dt : (float)(time - _lastTime);
            for (int k = 0; k < MaxDrops; k++)
            {
                float y = _dropY[k] + step * rate * _dropRate[k];
                _dropY[k] = y - span * MathF.Floor(y / span);
            }
        }
        _lastTime = time;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        float rate = Fx.Rate(_speed);
        var leds = ctx.Leds;
        var bg = _c.Bg;
        Advance(ctx.Time, ctx.Dt, rate);
        if (_level == null || _level.Length != leds.Length || _color == null) return;
        Array.Clear(_level);
        if (leds.Length == 0 || _rowStart == null || _rowLen == null) return;

        float tail = _tail;
        float hitLimit = _medianW * 0.65f;
        int active = Math.Min(_active, MaxDrops);
        for (int k = 0; k < active; k++)
        {
            float dropX = _dropX[k];
            float head = _dropY[k];
            float h1 = Fx.Hash(k * 131 + 3);
            for (int r = 0; r < _rows; r++)
            {
                int rs = _rowStart[r], rl = _rowLen[r];
                if (rl <= 0) continue;
                int best = -1;
                float bestDist = float.MaxValue, bestAlongDist = float.MaxValue;
                for (int j = rs; j < rs + rl; j++)
                {
                    var l = leds[j];
                    float across = Fx.AngleV(_dir, l.X, l.Y);
                    float dist = MathF.Abs(across - dropX);
                    if (dist > bestDist + 1e-4f) continue;
                    float along = Fx.AngleU(_dir, l.X, l.Y);
                    float ad = MathF.Abs(along - head);
                    if (dist < bestDist - 1e-4f || ad < bestAlongDist)
                    {
                        best = j;
                        bestDist = dist;
                        bestAlongDist = ad;
                    }
                }
                if (best < 0 || bestDist > hitLimit) continue;
                var led = leds[best];
                float keyAlong = Fx.AngleU(_dir, led.X, led.Y);
                float d = head - keyAlong;
                if (d < 0f || d >= tail) continue;
                float f = 1f - d / tail;
                float inten = f * MathF.Sqrt(f);
                if (inten <= _level[best]) continue;
                _level[best] = inten;
                _color![best] = _c.Mode == 0 ? _c.C1
                    : _c.Mode == 1 ? RgbColor.Lerp(_c.C2, _c.C1, f)
                    : Fx.PaletteAt(_c.Pal, _c.PalCount, k * 0.31f + h1, _c.Bounce);
            }
        }

        for (int i = 0; i < leds.Length; i++)
        {
            float f = _level[i];
            frame[i] = f > 0.01f ? Fx.Lit(_c, _color![i], MathF.Min(1f, f)) : bg;
        }
    }
}
