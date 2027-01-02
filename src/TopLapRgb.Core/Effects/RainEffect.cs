namespace TopLapRgb.Core.Effects;

public sealed class RainEffect : LightEffect
{
    public const string EffectId = "rain";
    private const int MaxCols = 24;
    private const float SplashSpan = 2.6f;

    private static readonly string[] Styles = ["drop", "splash"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "drop"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "主色", "#4aa8ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#9fe8ff", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Slider("angle", "倾角", "0", -30, 30, 1),
        S.Bool("reverse", "反向", "false"),
        S.Slider("density", "密度", "0.5", 0, 1, 0.05),
        S.Slider("trail", "尾迹长度", "3.0", 0.5, 8.0, 0.1),
        S.Speed("速率", "1.0"),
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
    private float _angle;
    private float _dir = 90f;
    private bool _reverse;
    private float _density = 0.5f;
    private float _trailKeyUnits = 3.0f;
    private float _speed = Fx.SpeedDefault;
    private uint _rng = 0x9E3779B9u;
    private bool _poolInit;
    private double _lastTime = double.NaN;

    public override string Id => EffectId;
    public override string Name => "滴雨";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _angle = Math.Clamp(p.GetFloat("angle"), -30f, 30f);
        _dir = 90f + _angle;
        _reverse = p.GetBool("reverse");
        _density = Math.Clamp(p.GetFloat("density"), 0f, 1f);
        _trailKeyUnits = Math.Clamp(p.GetFloat("trail"), 0.5f, 8.0f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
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

        // 每行按 X 升序分配唯一物理列索引（最多 24 列），确保同行无重列、错位行不歪斜。
        int maxUsedCol = 0;
        for (int r = 0; r < rows; r++)
        {
            int count = 0;
            for (int i = 0; i < leds.Length; i++)
            {
                if (leds[i].Row == r) _rowBuf[count++] = i;
            }
            if (count == 0) continue;

            // 插入排序按 X 升序（仅在 AttachLayout 执行一次）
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

        // 生成确定性均匀分布的列激活顺序
        for (int c = 0; c < MaxCols; c++) _colOrder[c] = c;
        for (int a = 1; a < _colCount; a++)
        {
            int cur = _colOrder[a];
            float curH = Fx.Hash(cur * 733 + 17);
            int b = a - 1;
            while (b >= 0 && Fx.Hash(_colOrder[b] * 733 + 17) > curH)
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
        _rng = x == 0 ? 0x9E3779B9u : x;
        return (x & 0xFFFFFFu) / 16777216f;
    }

    private void InitPool()
    {
        for (int c = 0; c < MaxCols; c++)
        {
            _dropRow[c] = -Fx.Hash(c * 733 + 29) * 8f;
            _dropSpeed[c] = 0.05f + Fx.Hash(c * 977 + 7) * 0.09f;
            _colHue[c] = Fx.Hash(c * 131 + 13);
        }
        _poolInit = true;
    }

    private void Advance(double time, float dt, float speedMul)
    {
        if (!_poolInit || double.IsNaN(_lastTime) || time < _lastTime)
        {
            InitPool();
        }
        else if (time > _lastTime)
        {
            float step = dt > 0f ? dt : (float)(time - _lastTime);
            float frameUnits = Math.Clamp(step * 60f, 0f, 8f);
            float rate = Fx.Rate(_speed, 1.3f);
            // 重置阈值必须盖过末行键位加整条尾迹，否则底部长尾迹的余晖会被硬切。
            float limit = MathF.Max(MathF.Max(10f, _rows + 4f),
                (_rows - 1) + MathF.Max(0.5f, _trailKeyUnits) + 0.5f);
            for (int c = 0; c < MaxCols; c++)
            {
                _dropRow[c] += _dropSpeed[c] * frameUnits * rate * speedMul;
                if (_dropRow[c] > limit)
                {
                    _dropRow[c] = -NextRand() * 7f;
                    _dropSpeed[c] = 0.05f + NextRand() * 0.09f;
                }
            }
        }
        _lastTime = time;
    }

    private RgbColor ColorForCol(int col, float t)
    {
        return _c.Mode == 0 ? _c.C1
            : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, _colHue[col])
            : Fx.PaletteAt(_c.Pal, _c.PalCount, col * 0.17f + t * 0.15f, _c.Bounce);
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

        float speedMul = _style == 1 ? 1.25f : 1f;
        Advance(ctx.Time, ctx.Dt, speedMul);

        float tail = MathF.Max(0.5f, _trailKeyUnits);
        float t = (float)(ctx.Time * Fx.Rate(_speed));
        int maxRow = Math.Max(0, _rows - 1);
        float rowScale = Math.Max(1, _rows - 1);
        bool hasTilt = MathF.Abs(_angle) > 0.01f;
        int count = Math.Min(frame.Length, leds.Length);

        for (int i = 0; i < count; i++)
        {
            int col = _keyCol[i];
            if ((uint)col >= MaxCols)
            {
                frame[i] = bg;
                continue;
            }

            var l = leds[i];
            float rowPos = _reverse ? maxRow - l.Row : l.Row;
            if (hasTilt)
            {
                float skew = (Fx.AngleU(_dir, l.X, l.Y) - l.Y) * rowScale;
                rowPos += skew * 0.5f;
            }

            float dropInten = 0f;
            if (_colActive[col])
            {
                float d = _dropRow[col] - rowPos;
                if (d >= 0f && d < tail)
                {
                    float norm = 1f - d / tail;
                    dropInten = norm;
                }
            }

            // splash（样式 1）：雨滴落至底行时向上下左右 2 键宽激起明显水花并消散。
            float splashInten = 0f;
            int splashCol = col;
            if (_style == 1)
            {
                int rowFromBottom = _reverse ? l.Row : (maxRow - l.Row);
                if (rowFromBottom <= 2)
                {
                    int minSrc = Math.Max(0, col - 2);
                    int maxSrc = Math.Min(MaxCols - 1, col + 2);
                    for (int src = minSrc; src <= maxSrc; src++)
                    {
                        if (!_colActive[src]) continue;
                        float age = _dropRow[src] - maxRow;
                        if (age < 0f || age >= SplashSpan) continue;
                        float s = age / SplashSpan;
                        int dist = Math.Abs(col - src);
                        float rowFade = rowFromBottom == 0 ? 1f : rowFromBottom == 1 ? 0.62f : 0.32f;
                        float cand = 0f;
                        if (dist == 0)
                        {
                            float fade = 1f - s;
                            cand = fade * fade * rowFade;
                        }
                        else if (dist == 1)
                        {
                            float env = MathF.Sin(s * MathF.PI);
                            cand = env * 0.95f * rowFade;
                        }
                        else if (s > 0.15f)
                        {
                            float env = MathF.Sin((s - 0.15f) / 0.85f * MathF.PI);
                            cand = env * 0.62f * rowFade;
                        }
                        if (cand > splashInten)
                        {
                            splashInten = cand;
                            splashCol = src;
                        }
                    }
                }
            }

            if (dropInten <= 0f && splashInten <= 0f)
            {
                frame[i] = bg;
                continue;
            }

            bool useSplash = splashInten >= dropInten;
            float f = MathF.Min(1f, useSplash ? splashInten : dropInten);
            RgbColor colRgb = ColorForCol(useSplash ? splashCol : col, t);
            frame[i] = Fx.Lit(_c, colRgb, f);
        }
    }
}
