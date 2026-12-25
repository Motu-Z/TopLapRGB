namespace TopLapRgb.Core.Effects;

/// <summary>流光（原 AuroraEffect）：云雾漫染、光斑游走与矩阵。</summary>
public sealed class FlowEffect : LightEffect
{
    public const string EffectId = "flow";

    private static readonly string[] Styles = ["cloud", "drift", "matrix"];
    private static readonly string[] MatrixStyles = ["diagonal", "column", "laser", "diffuse"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "cloud"),
        S.Enum("matrixStyle", "矩阵样式", MatrixStyles, "diagonal", v: S.When("style", "matrix")),
        S.Mode(Opts.Color3, "multi"),
        S.Color("color", "主色", "#22ffb0", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#b14dff", S.When("colorMode", "dual")),
        S.Palette("#22ffb0,#2f7bff,#b14dff,#ff5fa2", ["multi"]),
        S.Speed("速度", "1.0"),
        S.Slider("scale", "纹理密度", "1.0", 0.2, 3.0, 0.05, S.When("style", "cloud", "drift")),
        S.Slider("matrixDensity", "密度", "2", 1, 5, 1, S.When("style", "matrix")),
        S.Slider("minBright", "暗部亮度", "0", 0, 1, 0.01),
        S.BgColor(),
    ];

    private const int MaxStreaks = 5;
    private const int MatrixCols = 24;
    private const int MaxLasers = 3;
    private const int MaxRipples = 3;

    private readonly ColorSet _c = new();
    private int _style;
    private int _matrixStyle;
    private float _scale = 1.0f;
    private float _matrixDensity = 2f;
    private float _speed = Fx.SpeedDefault;
    private float _minBright;

    private readonly double[] _streakAngle = new double[MaxStreaks];
    private readonly double[] _streakPos = new double[MaxStreaks];
    private readonly double[] _streakSpeed = new double[MaxStreaks];
    private readonly int[] _streakColor = new int[MaxStreaks];
    private readonly double[] _colPos = new double[MatrixCols];
    private readonly double[] _colSpeed = new double[MatrixCols];
    private readonly int[] _colColor = new int[MatrixCols];
    private readonly double[] _laserAngle = new double[MaxLasers];
    private readonly double[] _laserPos = new double[MaxLasers];
    private readonly double[] _laserSpeed = new double[MaxLasers];
    private readonly int[] _laserColor = new int[MaxLasers];
    private readonly double[] _rippleX = new double[MaxRipples];
    private readonly double[] _rippleY = new double[MaxRipples];
    private readonly double[] _rippleR = new double[MaxRipples];
    private readonly int[] _rippleColor = new int[MaxRipples];
    private int _activeStreaks = MaxStreaks;
    private double _rerollCounter;
    private bool _matrixInit;
    private uint _rng = 0x9E3779B9u;

    public override string Id => EffectId;
    public override string Name => "流光";
    public override string MinCap => "1zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.AuroraPal);
        _style = p.GetEnum("style");
        _matrixStyle = p.GetEnum("matrixStyle");
        _scale = Math.Clamp(p.GetFloat("scale"), 0.2f, 3.0f);
        _matrixDensity = Math.Clamp(p.GetFloat("matrixDensity"), 1f, 5f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 1f);
        _matrixInit = false;
    }

    private static float WrapTau(double v) => (float)(v - Math.Floor(v / Math.Tau) * Math.Tau);

    private RgbColor SlotColor(int slot) => _c.Mode switch
    {
        0 => _c.C1,
        1 => RgbColor.Lerp(_c.C1, _c.C2, (slot & 1) == 0 ? 0f : 1f),
        _ => _c.Pal[_c.PalCount > 0 ? slot % _c.PalCount : 0],
    };

    private int ColorSlots => _c.Mode switch
    {
        0 => 1,
        1 => 2,
        _ => Math.Max(1, _c.PalCount),
    };

    private float NextRand()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x == 0 ? 0x9E3779B9u : x;
        return (x & 0xFFFFFFu) / 16777216f;
    }

    private int NextInt(int max) => Math.Max(0, max) <= 1 ? 0 : Math.Min(max - 1, (int)(NextRand() * max));

    // 移植自 MROToolkit KeyboardRgb.Effects.Dynamic.cs EffectMatrix。
    private void InitMatrix()
    {
        int slots = ColorSlots;
        for (int i = 0; i < MaxStreaks; i++)
        {
            _streakAngle[i] = NextInt(360) * Math.PI / 180.0;
            _streakPos[i] = -30.0;
            _streakSpeed[i] = 0.2 + NextInt(100) / 100.0;
            _streakColor[i] = NextInt(slots);
        }
        for (int j = 0; j < MatrixCols; j++)
        {
            _colPos[j] = -NextInt(8);
            _colSpeed[j] = 0.05 + NextInt(100) / 300.0;
            _colColor[j] = NextInt(slots);
        }
        for (int k = 0; k < MaxLasers; k++)
        {
            _laserAngle[k] = NextInt(4) * (Math.PI / 2.0);
            _laserPos[k] = -30.0 - k * 8.0;
            _laserSpeed[k] = 0.6 + NextInt(100) / 100.0;
            _laserColor[k] = NextInt(slots);
        }
        for (int l = 0; l < MaxRipples; l++)
        {
            _rippleX[l] = NextInt(20);
            _rippleY[l] = NextInt(7);
            _rippleR[l] = l * 8.0;
            _rippleColor[l] = NextInt(slots);
        }
        _activeStreaks = Math.Clamp((int)MathF.Round(_matrixDensity), 1, MaxStreaks);
        _rerollCounter = 0.0;
        _matrixInit = true;
    }

    private int ComputeProbCount(int target, int minCount, int maxCount)
    {
        if (target >= maxCount) return maxCount;
        int r = NextInt(100);
        if (r < 25) return Math.Max(minCount, target - 1);
        if (r < 75) return target;
        return Math.Min(maxCount, target + 1);
    }

    private void RenderMatrix(Span<RgbColor> frame, EffectContext ctx, ReadOnlySpan<LedPoint> leds, int count)
    {
        if (!_matrixInit) InitMatrix();

        int slots = ColorSlots;
        int rows = Math.Max(1, leds[0].Rows);
        double widthUnits = ctx.Aspect * rows;
        float frameStep = (float)Math.Clamp(ctx.Dt * 30.0, 0.0, 3.0);
        double num3 = (0.3 + 0.75 * _speed) * frameStep;

        if (_matrixStyle == 0) // diagonal：斜向光丝
        {
            _rerollCounter += frameStep;
            if (_rerollCounter >= 60.0)
            {
                _activeStreaks = ComputeProbCount((int)MathF.Round(_matrixDensity), 1, MaxStreaks);
                _rerollCounter -= 60.0;
            }
            for (int i = 0; i < count; i++)
            {
                var l = leds[i];
                double kx = l.X * widthUnits;
                double ky = l.Row;
                double best = 0.0;
                int ci = 0;
                for (int s = 0; s < _activeStreaks; s++)
                {
                    double dist = Math.Abs(kx * Math.Cos(_streakAngle[s]) + ky * Math.Sin(_streakAngle[s]) - _streakPos[s]);
                    if (dist < 1.5)
                    {
                        double v = 1.0 - dist / 1.5;
                        if (v > best) { best = v; ci = _streakColor[s] % slots; }
                    }
                }
                frame[i] = LitMatrix(MatrixColor(ci), (float)Math.Min(1.0, best));
            }
            for (int s = 0; s < _activeStreaks; s++)
            {
                _streakPos[s] += _streakSpeed[s] * num3;
                if (_streakPos[s] > 30.0)
                {
                    _streakPos[s] = -30.0;
                    _streakAngle[s] = NextInt(360) * Math.PI / 180.0;
                    _streakSpeed[s] = 0.2 + NextInt(100) / 100.0;
                    _streakColor[s] = NextInt(slots);
                }
            }
            return;
        }

        if (_matrixStyle == 1) // column：列雨
        {
            for (int i = 0; i < count; i++)
            {
                var l = leds[i];
                int col = Math.Clamp((int)(l.X * widthUnits + 0.5), 0, MatrixCols - 1);
                double d = _colPos[col] - l.Row;
                double inten = 0.0;
                if (d >= -0.3 && d < 4.0) inten = d < 0.0 ? 1.0 : 1.0 - d / 4.0;
                frame[i] = LitMatrix(MatrixColor(_colColor[col] % slots), (float)inten);
            }
            for (int j = 0; j < MatrixCols; j++)
            {
                _colPos[j] += _colSpeed[j] * num3;
                if (_colPos[j] > 10.0)
                {
                    _colPos[j] = -NextInt(6);
                    _colSpeed[j] = 0.05 + NextInt(100) / 300.0;
                    _colColor[j] = NextInt(slots);
                }
            }
            return;
        }

        if (_matrixStyle == 2) // laser：十字激光
        {
            int lasers = _matrixDensity >= 4f ? 3 : 2;
            for (int i = 0; i < count; i++)
            {
                var l = leds[i];
                double kx = l.X * widthUnits;
                double ky = l.Row;
                double best = 0.0;
                int ci = 0;
                for (int s = 0; s < lasers; s++)
                {
                    double dist = Math.Abs(kx * Math.Cos(_laserAngle[s]) + ky * Math.Sin(_laserAngle[s]) - _laserPos[s]);
                    if (dist < 0.6)
                    {
                        double v = 1.0 - dist / 0.6;
                        if (v > best) { best = v; ci = _laserColor[s] % slots; }
                    }
                }
                frame[i] = LitMatrix(MatrixColor(ci), (float)Math.Min(1.0, best));
            }
            for (int s = 0; s < lasers; s++)
            {
                _laserPos[s] += _laserSpeed[s] * num3 * 1.5;
                if (_laserPos[s] > 30.0)
                {
                    _laserPos[s] = -30.0 - NextInt(20);
                    _laserAngle[s] = NextInt(4) * (Math.PI / 2.0);
                    _laserSpeed[s] = 0.6 + NextInt(100) / 100.0;
                    _laserColor[s] = NextInt(slots);
                }
            }
            return;
        }

        // diffuse：扩散涟漪
        for (int i = 0; i < count; i++)
        {
            var l = leds[i];
            double kx = l.X * widthUnits;
            double ky = l.Row;
            double best = 0.0;
            int ci = 0;
            for (int s = 0; s < MaxRipples; s++)
            {
                double dx = kx - _rippleX[s];
                double dy = ky - _rippleY[s];
                double dist = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - _rippleR[s]);
                if (dist < 1.2)
                {
                    double v = 1.0 - dist / 1.2;
                    if (v > best) { best = v; ci = _rippleColor[s] % slots; }
                }
            }
            frame[i] = LitMatrix(MatrixColor(ci), (float)Math.Min(1.0, best));
        }
        for (int s = 0; s < MaxRipples; s++)
        {
            _rippleR[s] += num3 * 0.25;
            if (_rippleR[s] > 24.0)
            {
                _rippleX[s] = NextInt(20);
                _rippleY[s] = NextInt(7);
                _rippleR[s] = 0.0;
                _rippleColor[s] = NextInt(slots);
            }
        }
    }

    private RgbColor MatrixColor(int slot) => SlotColor(slot);

    private RgbColor LitMatrix(RgbColor col, float inten) =>
        Fx.Lit(_c, col, _minBright + (1f - _minBright) * inten);

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        double td = ctx.Time * Fx.Rate(_speed, 0.35f);

        if (_style == 0) // cloud：柔边二维云雾漫染
        {
            float p07 = WrapTau(td * 0.7);
            float p05 = WrapTau(td * 0.5);
            float p06 = WrapTau(td * 0.6);
            for (int i = 0; i < count; i++)
            {
                var l = leds[i];
                float n = MathF.Sin(l.X * 3.1f * _scale + p07) * MathF.Cos(l.Y * 2.7f * _scale - p05)
                    + 0.5f * MathF.Sin((l.X + l.Y) * 4.3f * _scale - p06);
                float v = 0.5f + 0.5f * Math.Clamp(n * 0.68f, -1f, 1f);
                frame[i] = Fx.Lit(_c, _c.At(v), _minBright + (1f - _minBright) * v);
            }
            return;
        }

        if (_style == 1) // drift：带拖尾的多色光斑沿 Lissajous 轨迹缓慢游走
        {
            // 拖尾重叠用线性光相加；先铺暗部基色再叠加光斑。
            var baseCol = _minBright > 0f ? Fx.Lit(_c, _c.C1, _minBright) : _c.Bg;
            for (int i = 0; i < count; i++) frame[i] = baseCol;

            int orbs = 3;
            const int samples = 7;
            float sigma = 0.075f + 0.03f * _scale;
            float inv = 1f / (2f * sigma * sigma);
            float aspect = ctx.Aspect;
            float time = (float)td;
            const float tau = MathF.PI * 2f;
            for (int k = 0; k < orbs; k++)
            {
                float h1 = Fx.Hash(k * 131 + 7), h2 = Fx.Hash(k * 733 + 17);
                float fx1 = 0.55f + 0.22f * h1, fy1 = 0.45f + 0.20f * h2;
                float p1 = (h2 + k * 0.31f) * tau, p2 = (h1 + k * 0.47f) * tau;
                var col = SlotColor(k);
                for (int s = 0; s < samples; s++)
                {
                    float tt = time - s * 0.035f;
                    float cx = 0.5f + 0.35f * MathF.Sin(tt * fx1 * tau + p1) + 0.08f * MathF.Sin(tt * 0.23f * tau + k);
                    float cy = 0.5f + 0.29f * MathF.Cos(tt * fy1 * tau + p2) + 0.07f * MathF.Cos(tt * 0.19f * tau + k * 1.7f);
                    float amp = 1f - s / (float)samples;
                    amp *= amp;
                    for (int i = 0; i < count; i++)
                    {
                        float dx = (leds[i].X - cx) * aspect, dy = leds[i].Y - cy;
                        float g = MathF.Exp(-(dx * dx + dy * dy) * inv) * amp;
                        if (g > 0.012f) Fx.Glow(ref frame[i], col, MathF.Min(1f, g));
                    }
                }
            }
            return;
        }

        RenderMatrix(frame, ctx, leds, count);
    }
}
