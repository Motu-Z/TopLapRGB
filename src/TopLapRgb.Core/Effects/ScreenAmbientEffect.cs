namespace TopLapRgb.Core.Effects;

public sealed class ScreenAmbientEffect : LightEffect
{
    public const string EffectId = "screen-ambient";

    private static readonly string[] Styles = ["edge", "average", "focus"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "edge"),
        S.Slider("smoothing", "平滑", "0.5", 0, 0.95, 0.05),
        S.Slider("saturation", "饱和度", "1.5", 0.1, 2.5, 0.05),
        S.Slider("brightness", "亮度", "1", 0.1, 1, 0.05),
        S.Slider("minBrightness", "最低亮度", "0.08", 0, 0.5, 0.01),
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

    public override bool RequiresScreen => true;

    public override string Id => EffectId;
    public override string Name => "屏幕同步";
    public override string MinCap => "4zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _smoothing = Math.Clamp(p.GetFloat("smoothing"), 0f, 0.95f);
        _saturation = Math.Clamp(p.GetFloat("saturation"), 0.1f, 2.5f);
        _brightness = Math.Clamp(p.GetFloat("brightness"), 0.05f, 1f);
        _minBrightness = Math.Clamp(p.GetFloat("minBrightness"), 0f, 0.5f);
        _ignoreBlack = p.GetBool("ignoreBlackBars");
        _bg = p.GetColor("bgColor");
    }

    private RgbColor Adjust(RgbColor c)
    {
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;
        float v = max;
        float s = max > 0f ? delta / max : 0f;
        float h = 0f;
        if (delta > 0f)
        {
            if (max == r) h = ((g - b) / delta + (g < b ? 6f : 0f)) / 6f;
            else if (max == g) h = ((b - r) / delta + 2f) / 6f;
            else h = ((r - g) / delta + 4f) / 6f;
        }
        if (s >= 0.05f)
        {
            float exp = 1f / (_saturation * _saturation);
            s = Math.Clamp(MathF.Pow(s, exp), 0f, 1f);
        }
        var boosted = RgbColor.FromHsv(h, s, v);
        r = boosted.R; g = boosted.G; b = boosted.B;
        float m = MathF.Max(r, MathF.Max(g, b));
        float f = _brightness;
        float floor = _minBrightness * 255f;
        if (m > 0.01f && m * f < floor) f = floor / m;
        return new RgbColor(RgbColor.ToByte(r * f), RgbColor.ToByte(g * f), RgbColor.ToByte(b * f), 255);
    }

    private RgbColor Average(ReadOnlySpan<RgbColor> grid, int cols, int rows, int x0, int y0, int x1, int y1)
    {
        float r = 0, g = 0, b = 0, wsum = 0f;
        for (int y = y0; y <= y1; y++)
        {
            int row = y * cols;
            for (int x = x0; x <= x1; x++)
            {
                var p = grid[row + x];
                if (_ignoreBlack && p.R < 10 && p.G < 10 && p.B < 10) continue;
                int mx = Math.Max(p.R, Math.Max(p.G, p.B));
                int mn = Math.Min(p.R, Math.Min(p.G, p.B));
                float w = 0.15f + (mx - mn) / 255f;
                r += p.R * w; g += p.G * w; b += p.B * w; wsum += w;
            }
        }
        if (wsum <= 0f)
        {
            for (int y = y0; y <= y1; y++)
            {
                int row = y * cols;
                for (int x = x0; x <= x1; x++)
                {
                    var p = grid[row + x];
                    int mx = Math.Max(p.R, Math.Max(p.G, p.B));
                    int mn = Math.Min(p.R, Math.Min(p.G, p.B));
                    float w = 0.15f + (mx - mn) / 255f;
                    r += p.R * w; g += p.G * w; b += p.B * w; wsum += w;
                }
            }
        }
        float inv = wsum > 0f ? 1f / wsum : 0f;
        return new RgbColor(RgbColor.ToByte(r * inv), RgbColor.ToByte(g * inv), RgbColor.ToByte(b * inv), 255);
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
                float fx = Math.Clamp(leds[i].X * (cols - 1), 0f, cols - 1);
                float fy = Math.Clamp(leds[i].Y * (rows - 1), 0f, rows - 1);
                int x0 = (int)fx, y0 = (int)fy;
                int x1 = Math.Min(x0 + 1, cols - 1), y1 = Math.Min(y0 + 1, rows - 1);
                float tx = fx - x0, ty = fy - y0;
                var c00 = grid[y0 * cols + x0];
                var c10 = grid[y0 * cols + x1];
                var c01 = grid[y1 * cols + x0];
                var c11 = grid[y1 * cols + x1];
                float w00 = (1f - tx) * (1f - ty), w10 = tx * (1f - ty);
                float w01 = (1f - tx) * ty, w11 = tx * ty;
                var mixed = new RgbColor(
                    RgbColor.ToByte(c00.R * w00 + c10.R * w10 + c01.R * w01 + c11.R * w11),
                    RgbColor.ToByte(c00.G * w00 + c10.G * w10 + c01.G * w01 + c11.G * w11),
                    RgbColor.ToByte(c00.B * w00 + c10.B * w10 + c01.B * w01 + c11.B * w11), 255);
                frame[i] = Smooth(i, Fx.Compose(Adjust(mixed), _bg), a, sr, sg, sb);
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
