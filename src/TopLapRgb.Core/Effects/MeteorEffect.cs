namespace TopLapRgb.Core.Effects;

public sealed class MeteorEffect : LightEffect
{
    public const string EffectId = "meteor";
    private const int MaxCols = 24;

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
    private readonly float[] _dropRow = new float[MaxCols];
    private readonly float[] _dropSpeed = new float[MaxCols];
    private readonly float[] _colHue = new float[MaxCols];
    private readonly int[] _colOrder = new int[MaxCols];
    private readonly bool[] _colActive = new bool[MaxCols];
    private int[]? _keyCol;
    private int[]? _rowBuf;
    private int _colCount;
    private int _rows = 6;
    private int _style;
    private float _dir;
    private float _density = 0.5f;
    private float _tail = 0.2f;
    private float _speed = 0.45f;
    private uint _rng = 0x85EBCA6Bu;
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
        _tail = MathF.Max(0.05f, p.GetFloat("tail"));
        _speed = p.GetFloat("speed");
        UpdateActiveCols();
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
        float minX = float.MaxValue;
        float maxX = float.MinValue;
        for (int i = 0; i < leds.Length; i++)
        {
            var l = leds[i];
            if (l.Row + 1 > rows) rows = l.Row + 1;
            if (l.X < minX) minX = l.X;
            if (l.X > maxX) maxX = l.X;
        }
        _rows = rows;
        float span = maxX - minX;
        if (span < 1e-4f) span = 1f;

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

        for (int c = 0; c < MaxCols; c++) _colOrder[c] = c;
        for (int a = 1; a < _colCount; a++)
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
        UpdateActiveCols();
    }

    private void UpdateActiveCols()
    {
        int total = _colCount > 0 ? _colCount : MaxCols;
        int active = Math.Clamp((int)MathF.Round(2 + _density * (total - 2)), 1, total);
        if (_density <= 0f) active = 0;
        for (int c = 0; c < MaxCols; c++) _colActive[c] = false;
        for (int i = 0; i < active; i++)
        {
            int col = _colOrder[i];
            if ((uint)col < MaxCols) _colActive[col] = true;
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

    private void InitPool()
    {
        for (int c = 0; c < MaxCols; c++)
        {
            _dropRow[c] = -Fx.Hash(c * 733 + 53) * 8f;
            _dropSpeed[c] = _style == 0 ? 0.06f + Fx.Hash(c * 977 + 19) * 0.09f : 0.1f;
            _colHue[c] = Fx.Hash(c * 131 + 3);
        }
        _poolInit = true;
    }

    private void Advance(double time, float dt)
    {
        if (!_poolInit || double.IsNaN(_lastTime) || time < _lastTime)
        {
            InitPool();
        }
        else if (time > _lastTime)
        {
            float step = dt > 0f ? dt : (float)(time - _lastTime);
            float frameUnits = Math.Clamp(step * 60f, 0f, 8f);
            float rate = 0.4f + Math.Clamp(_speed, 0f, 1f) * 2.2f;
            float limit = Math.Max(10f, _rows + 5f);
            for (int c = 0; c < MaxCols; c++)
            {
                float spd = _style == 0 ? _dropSpeed[c] : 0.1f;
                _dropRow[c] += spd * frameUnits * rate;
                if (_dropRow[c] > limit)
                {
                    _dropRow[c] = -NextRand() * 7f;
                    _dropSpeed[c] = 0.06f + NextRand() * 0.09f;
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

        Advance(ctx.Time, ctx.Dt);

        float tail = Math.Clamp(_tail * 15f, 2f, 6.5f);
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        float rad = _dir * (MathF.PI / 180f);
        float dirCos = MathF.Cos(rad);
        float dirSin = MathF.Sin(rad);
        bool verticalAxis = MathF.Abs(dirSin) >= MathF.Abs(dirCos);
        bool reverseVert = dirSin < 0f;
        bool tiltedVert = verticalAxis && MathF.Abs(dirCos) > 1e-2f;
        int maxRow = Math.Max(0, _rows - 1);
        float spanScale = Math.Max(1, _rows - 1);

        for (int i = 0; i < leds.Length; i++)
        {
            var l = leds[i];
            int lane = verticalAxis ? _keyCol[i] : Math.Clamp(l.Row, 0, MaxCols - 1);
            if ((uint)lane >= MaxCols || !_colActive[lane])
            {
                frame[i] = bg;
                continue;
            }

            float pos;
            if (verticalAxis)
            {
                pos = reverseVert ? maxRow - l.Row : l.Row;
                if (tiltedVert)
                {
                    float baseY = reverseVert ? 1f - l.Y : l.Y;
                    float skew = (Fx.AngleU(_dir, l.X, l.Y) - baseY) * spanScale;
                    pos += skew * 0.5f;
                }
            }
            else
            {
                pos = Fx.AngleU(_dir, l.X, l.Y) * spanScale;
            }

            float d = _dropRow[lane] - pos;
            if (d < 0f || d >= tail)
            {
                frame[i] = bg;
                continue;
            }

            float norm = 1f - d / tail;
            float inten = 0.2f + norm * 0.8f;
            RgbColor colRgb = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C2, _c.C1, norm)
                : Fx.PaletteAt(_c.Pal, _c.PalCount, lane * 0.23f + _colHue[lane] + t * 0.1f, _c.Bounce);

            frame[i] = Fx.Lit(_c, colRgb, MathF.Min(1f, inten));
        }
    }
}
