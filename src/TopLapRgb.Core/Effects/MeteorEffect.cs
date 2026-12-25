namespace TopLapRgb.Core.Effects;

public sealed class MeteorEffect : LightEffect
{
    public const string EffectId = "meteor";
    private const int MaxCols = 24;
    private const float KeyUnitNorm = 1f / 22f;

    private static readonly string[] Styles = ["random", "volley"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "random"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#9fe8ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#3b6bff", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Direction(),
        S.Slider("density", "轨道密度", "0.5", 0, 1, 0.05),
        S.Slider("trail", "拖尾长度", "3.0", 0.5, 8.0, 0.1),
        S.Speed("速率", "1.0"),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private readonly float[] _dropRow = new float[MaxCols];
    private readonly float[] _dropSpeed = new float[MaxCols];
    private readonly float[] _colHue = new float[MaxCols];
    private readonly int[] _colOrder = new int[MaxCols];
    private readonly bool[] _volleyMask = new bool[MaxCols];
    private int[]? _keyCol;
    private int[]? _rowBuf;
    private int _colCount;
    private int _rows = 6;
    private float _spanXNorm = 1f;
    private float _spanYNorm = 0.8f;
    private int _style;
    private float _dir;
    private float _density = 0.5f;
    private float _trailKeyUnits = 3.0f;
    private float _speed = Fx.SpeedDefault;
    private float _volleyHead;
    private int _volleyWave;
    private uint _rng = 0x85EBCA6Bu;
    private bool _poolInit;
    private double _lastTime = double.NaN;

    public override string Id => EffectId;
    public override string Name => "流星";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        int style = p.GetEnum("style");
        if (style != _style) _poolInit = false;
        _style = style;
        _dir = p.GetFloat("direction");
        _density = Math.Clamp(p.GetFloat("density"), 0f, 1f);
        _trailKeyUnits = Math.Clamp(p.GetFloat("trail"), 0.5f, 8.0f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        if (_keyCol == null || _keyCol.Length != leds.Length)
            _keyCol = new int[leds.Length];
        if (leds.Length == 0)
        {
            _colCount = 0;
            _rows = 0;
            return;
        }

        int rows = 1;
        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < leds.Length; i++)
        {
            var l = leds[i];
            if (l.Row + 1 > rows) rows = l.Row + 1;
            if (l.X < minX) minX = l.X;
            if (l.X > maxX) maxX = l.X;
            if (l.Y < minY) minY = l.Y;
            if (l.Y > maxY) maxY = l.Y;
        }
        _rows = rows;
        _spanXNorm = Math.Max(1e-4f, maxX - minX);
        _spanYNorm = Math.Max(1e-4f, maxY - minY);
        float span = _spanXNorm;

        if (_rowBuf == null || _rowBuf.Length < leds.Length)
            _rowBuf = new int[leds.Length];

        // 每行按 X 升序分配唯一物理列索引（最多 24 列），确保同行最多命中 1 键。
        int maxUsedCol = 0;
        for (int r = 0; r < rows; r++)
        {
            int count = 0;
            for (int i = 0; i < leds.Length; i++)
            {
                if (leds[i].Row == r) _rowBuf[count++] = i;
            }
            if (count == 0) continue;

            for (int a = 1; a < count; a++)
            {
                int keyIdx = _rowBuf[a];
                float keyX = leds[keyIdx].X;
                int b = a - 1;
                while (b >= 0 && leds[_rowBuf[b]].X > keyX)
                {
                    _rowBuf[b + 1] = _rowBuf[b];
                    b--;
                }
                _rowBuf[b + 1] = keyIdx;
            }

            int prevCol = -1;
            for (int a = 0; a < count; a++)
            {
                int idx = _rowBuf[a];
                int desired = Math.Clamp((int)MathF.Round((leds[idx].X - minX) / span * (MaxCols - 1)), 0, MaxCols - 1);
                int col = desired;
                if (count <= MaxCols)
                {
                    int minCol = prevCol + 1;
                    int maxCol = MaxCols - (count - a);
                    col = Math.Clamp(desired, minCol, maxCol);
                }
                _keyCol[idx] = col;
                prevCol = col;
                if (col + 1 > maxUsedCol) maxUsedCol = col + 1;
            }
        }
        _colCount = Math.Clamp(maxUsedCol, 1, MaxCols);

        // 全槽位打乱顺序，供齐射波次轮换选中轨道。
        for (int c = 0; c < MaxCols; c++) _colOrder[c] = c;
        for (int a = 1; a < MaxCols; a++)
        {
            int cur = _colOrder[a];
            float curH = Fx.Hash(cur * 733 + 31);
            int b = a - 1;
            while (b >= 0 && Fx.Hash(_colOrder[b] * 733 + 31) > curH)
            {
                _colOrder[b + 1] = _colOrder[b];
                b--;
            }
            _colOrder[b + 1] = cur;
        }
    }

    private float NextRand()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x == 0 ? 0x85EBCA6Bu : x;
        return (x & 0xFFFFFFu) / 16777216f;
    }

    private void InitPool(float cycleKeyUnits)
    {
        for (int c = 0; c < MaxCols; c++)
        {
            _dropRow[c] = -Fx.Hash(c * 733 + 53) * cycleKeyUnits;
            _dropSpeed[c] = 0.24f + Fx.Hash(c * 977 + 19) * 0.24f;
            _colHue[c] = Fx.Hash(c * 131 + 3);
        }
        _volleyHead = 0f;
        _volleyWave = 0;
        _poolInit = true;
    }

    private void Advance(double time, float dt, float cycleKeyUnits)
    {
        if (!_poolInit || double.IsNaN(_lastTime) || time < _lastTime)
        {
            InitPool(cycleKeyUnits);
        }
        else if (time > _lastTime)
        {
            float step = dt > 0f ? dt : (float)(time - _lastTime);
            float frameUnits = Math.Clamp(step * 60f, 0f, 8f);
            float rate = Fx.Rate(_speed, 1.4f);
            float limit = cycleKeyUnits + 1f;
            if (_style == 1)
            {
                _volleyHead += 0.42f * frameUnits * rate;
                if (_volleyHead > limit)
                {
                    _volleyHead = -0.35f * cycleKeyUnits * (1.05f - _density * 0.7f);
                    _volleyWave++;
                }
            }
            else
            {
                for (int c = 0; c < MaxCols; c++)
                {
                    _dropRow[c] += _dropSpeed[c] * frameUnits * rate;
                    if (_dropRow[c] > limit)
                    {
                        // 密度决定相邻流星间隔而非永久封死轨道：每条轨道都会周期性出流星。
                        float gap = (1.05f - _density * 0.85f) * cycleKeyUnits;
                        _dropRow[c] = -NextRand() * Math.Max(0.5f, gap);
                        _dropSpeed[c] = 0.24f + NextRand() * 0.24f;
                    }
                }
            }
        }
        _lastTime = time;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        var bg = _c.Bg;
        if (leds.Length == 0 || _keyCol == null || _keyCol.Length != leds.Length)
        {
            frame.Fill(bg);
            return;
        }

        float aspect = ctx.Aspect > 0.05f ? ctx.Aspect : 1f;
        float rad = _dir * (MathF.PI / 180f);
        float dirCos = MathF.Cos(rad);
        float dirSin = MathF.Sin(rad);
        bool verticalAxis = MathF.Abs(dirSin) >= MathF.Abs(dirCos);
        float tail = MathF.Max(0.5f, _trailKeyUnits);
        // 物理键距尺度：横向 1 键距 = 1/22 宽；键盘物理高 = 宽/aspect，故纵向 1 键距对应 (1/22)/aspect 归一化 Y 单位。
        float spanKeyUnits = _spanXNorm * (1f / KeyUnitNorm) * MathF.Abs(dirCos)
                           + _spanYNorm * (1f / KeyUnitNorm) / aspect * MathF.Abs(dirSin);
        if (spanKeyUnits < 1f) spanKeyUnits = 1f;

        Advance(ctx.Time, ctx.Dt, spanKeyUnits + tail);

        int laneCount = verticalAxis ? Math.Max(1, _colCount) : Math.Max(1, Math.Min(MaxCols, _rows));
        if (_style == 1)
        {
            int activeCount = _density <= 0.001f ? 0
                : Math.Clamp((int)MathF.Round(1 + _density * (laneCount - 1)), 1, laneCount);
            Array.Clear(_volleyMask);
            int marked = 0;
            int start = (_volleyWave * Math.Max(1, activeCount)) % MaxCols;
            for (int k = 0; k < MaxCols && marked < activeCount; k++)
            {
                int cand = _colOrder[(start + k) % MaxCols];
                if (cand < laneCount && !_volleyMask[cand])
                {
                    _volleyMask[cand] = true;
                    marked++;
                }
            }
        }

        float t = (float)(ctx.Time * Fx.Rate(_speed));
        int ledCount = Math.Min(frame.Length, leds.Length);
        for (int i = 0; i < ledCount; i++)
        {
            int lane = verticalAxis ? _keyCol[i] : Math.Clamp(leds[i].Row, 0, MaxCols - 1);
            if ((uint)lane >= MaxCols || (_style == 0 ? _density <= 0.001f : !_volleyMask[lane]))
            {
                frame[i] = bg;
                continue;
            }

            float posKey = Fx.AngleU(_dir, leds[i].X, leds[i].Y) * spanKeyUnits;
            float head = _style == 1 ? _volleyHead : _dropRow[lane];
            float d = head - posKey;
            if (d < 0f || d >= tail)
            {
                frame[i] = bg;
                continue;
            }

            float norm = 1f - d / tail;
            float inten = norm * norm;
            RgbColor colRgb = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C2, _c.C1, norm)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, lane * 0.23f + _colHue[lane] + t * 0.1f, _c.Bounce);

            frame[i] = Fx.Lit(_c, colRgb, inten);
        }
    }
}
