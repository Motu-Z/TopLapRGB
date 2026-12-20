namespace TopLapRgb.Core.Effects;

public sealed class ScreenAmbientEffect : LightEffect
{
    public const string EffectId = "screen-ambient";

    private static readonly string[] Styles = ["edge", "average", "focus"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "edge"),
        S.Slider("smoothing", "平滑", "0.5", 0, 0.95, 0.05),
        S.Slider("saturation", "饱和度", "1", 0.1, 1, 0.05),
        S.Slider("brightness", "亮度", "1", 0.1, 1, 0.05),
        S.Slider("minBrightness", "最低亮度", "0", 0, 0.5, 0.01),
        S.Bool("ignoreBlackBars", "忽略黑边", "true"),
        S.BgColor(),
    ];

    private RgbColor[]? _grid;
    private float[]? _smoothR;
    private float[]? _smoothG;
    private float[]? _smoothB;
    private RgbColor _bg = RgbColor.Transparent;
    private int _style;
    private float _smoothing = 0.5f;
    private float _saturation = 1f;
    private float _brightness = 1f;
    private float _minBrightness;
    private bool _ignoreBlack;

    public override string Id => EffectId;
    public override string Name => "屏幕同步";
    public override string MinCap => "4zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _smoothing = Math.Clamp(p.GetFloat("smoothing"), 0f, 0.95f);
        _saturation = Math.Clamp(p.GetFloat("saturation"), 0.1f, 1f);
        _brightness = Math.Clamp(p.GetFloat("brightness"), 0.05f, 1f);
        _minBrightness = Math.Clamp(p.GetFloat("minBrightness"), 0f, 0.5f);
        _ignoreBlack = p.GetBool("ignoreBlackBars");
        _bg = p.GetColor("bgColor");
    }

    private RgbColor Adjust(RgbColor c)
    {
        float r = c.R, g = c.G, b = c.B;
        float luma = 0.299f * r + 0.587f * g + 0.114f * b;
        r = luma + (r - luma) * _saturation;
        g = luma + (g - luma) * _saturation;
        b = luma + (b - luma) * _saturation;
        float m = MathF.Max(r, MathF.Max(g, b));
        float f = _brightness;
        float floor = _minBrightness * 255f;
        if (m > 0.01f && m * f < floor) f = floor / m;
        return new RgbColor(RgbColor.ToByte(r * f), RgbColor.ToByte(g * f), RgbColor.ToByte(b * f), 255);
    }

    private RgbColor Average(ReadOnlySpan<RgbColor> grid, int cols, int rows, int x0, int y0, int x1, int y1)
    {
        float r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = y0; y <= y1; y++)
        {
            int row = y * cols;
            for (int x = x0; x <= x1; x++)
            {
                var p = grid[row + x];
                if (_ignoreBlack && p.R < 10 && p.G < 10 && p.B < 10) continue;
                r += p.R; g += p.G; b += p.B;
                n++;
            }
        }
        if (n == 0)
        {
            for (int y = y0; y <= y1; y++)
            {
                int row = y * cols;
                for (int x = x0; x <= x1; x++)
                {
                    var p = grid[row + x];
                    r += p.R; g += p.G; b += p.B;
                }
            }
            n = Math.Max(1, (x1 - x0 + 1) * (y1 - y0 + 1));
        }
        return new RgbColor(RgbColor.ToByte(r / n), RgbColor.ToByte(g / n), RgbColor.ToByte(b / n), 255);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var src = ctx.Screen;
        if (src == null)
        {
            frame.Fill(_bg);
            return;
        }
        int cols = src.Columns, rows = src.Rows;
        if (cols <= 0 || rows <= 0)
        {
            frame.Fill(_bg);
            return;
        }
        int cells = cols * rows;
        if (_grid == null || _grid.Length != cells) _grid = new RgbColor[cells];
        src.Sample(_grid);

        var leds = ctx.Leds;
        if (_smoothR == null || _smoothR.Length != leds.Length)
        {
            _smoothR = new float[leds.Length];
            _smoothG = new float[leds.Length];
            _smoothB = new float[leds.Length];
        }
        var sr = _smoothR;
        var sg = _smoothG!;
        var sb = _smoothB!;
        var grid = _grid.AsSpan();
        float a = ctx.Dt > 0f ? 1f - MathF.Exp(-ctx.Dt * (2f + (1f - _smoothing) * 18f)) : 1f;

        if (_style == 0)
        {
            for (int i = 0; i < leds.Length; i++)
            {
                int gx = Math.Clamp((int)(leds[i].X * cols), 0, cols - 1);
                int gy = Math.Clamp((int)(leds[i].Y * rows), 0, rows - 1);
                frame[i] = Smooth(i, Fx.Compose(Adjust(grid[gy * cols + gx]), _bg), a, sr, sg, sb);
            }
        }
        else if (_style == 1)
        {
            var target = Fx.Compose(Adjust(Average(grid, cols, rows, 0, 0, cols - 1, rows - 1)), _bg);
            for (int i = 0; i < leds.Length; i++)
                frame[i] = Smooth(i, target, a, sr, sg, sb);
        }
        else
        {
            int cx0 = cols / 2 - Math.Max(0, cols / 5), cx1 = Math.Min(cols - 1, cols / 2 + Math.Max(0, cols / 5));
            int cy0 = rows / 2 - Math.Max(0, rows / 5), cy1 = Math.Min(rows - 1, rows / 2 + Math.Max(0, rows / 5));
            var center = Average(grid, cols, rows, cx0, cy0, cx1, cy1);
            for (int i = 0; i < leds.Length; i++)
            {
                float dx = leds[i].X - 0.5f, dy = leds[i].Y - 0.5f;
                float dist = MathF.Min(1f, MathF.Sqrt(dx * dx + dy * dy) * 1.7f);
                float level = 0.25f + 0.75f * (1f - dist);
                frame[i] = Smooth(i, Fx.Lit(_bg, Adjust(center), level), a, sr, sg, sb);
            }
        }
    }

    private static RgbColor Smooth(int index, RgbColor target, float a, float[] sr, float[] sg, float[] sb)
    {
        float r = sr[index] + (target.R - sr[index]) * a;
        float g = sg[index] + (target.G - sg[index]) * a;
        float b = sb[index] + (target.B - sb[index]) * a;
        sr[index] = r;
        sg[index] = g;
        sb[index] = b;
        return new RgbColor(RgbColor.ToByte(r), RgbColor.ToByte(g), RgbColor.ToByte(b), target.A);
    }
}
