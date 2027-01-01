namespace TopLapRgb.Core.Effects;

public sealed class ScreenAmbientEffect : LightEffect
{
    public const string EffectId = "screen-ambient";

    private static readonly string[] Styles = ["edge", "average", "focus"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "edge"),
        S.Slider("smoothing", "平滑", "0.5", 0, 0.95, 0.05),
        S.Slider("brightness", "亮度", "1", 0, 1, 0.05),
        S.Bool("ignoreBlackBars", "忽略黑边", "true"),
        S.BgColor(),
    ];

    private RgbColor[]? _grid;
    private RgbColor[]? _lastFrame;
    private float[]? _smoothR;
    private float[]? _smoothG;
    private float[]? _smoothB;
    private RgbColor _bg = RgbColor.Transparent;
    private int _style;
    private float _smoothing = 0.5f;
    private float _brightness = 1f;
    private bool _ignoreBlack;
    private long _consumedVersion = -1;
    private bool _settled;
    private bool _hasLastFrame;

    public override bool RequiresScreen => true;

    public override string Id => EffectId;
    public override string Name => "屏幕同步";
    public override string MinCap => "4zone";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Attach(int ledCount)
    {
        if (ledCount <= 0) return;
        if (_smoothR == null || _smoothR.Length != ledCount)
        {
            _smoothR = new float[ledCount];
            _smoothG = new float[ledCount];
            _smoothB = new float[ledCount];
            _lastFrame = null;
            _hasLastFrame = false;
        }
        _settled = false;
    }

    public override void Configure(ParamReader p)
    {
        _style = p.GetEnum("style");
        _smoothing = Math.Clamp(p.GetFloat("smoothing"), 0f, 0.95f);
        _brightness = Math.Clamp(p.GetFloat("brightness"), 0f, 1f);
        _ignoreBlack = p.GetBool("ignoreBlackBars");
        _bg = p.GetColor("bgColor");
        _settled = false;
    }

    public override bool NeedsContinuousFrameUpdate(IAudioSpectrumSource? audio, IScreenSampleSource? screen)
    {
        if (screen is IFramePollSource poll) poll.Poll();
        if (screen is not IFrameVersionSource { HasVersion: true } versioned) return true;
        return !_settled || versioned.Version != _consumedVersion;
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

        var leds = ctx.Leds;
        if (_smoothR == null || _smoothR.Length != leds.Length)
        {
            _smoothR = new float[leds.Length];
            _smoothG = new float[leds.Length];
            _smoothB = new float[leds.Length];
            _lastFrame = null;
            _hasLastFrame = false;
        }
        var versionedSource = src as IFrameVersionSource;
        bool versioned = versionedSource is { HasVersion: true };
        long version = versioned ? versionedSource!.Version : 0;
        if (versioned && _settled && _hasLastFrame && version == _consumedVersion && _lastFrame != null && _lastFrame.Length == leds.Length)
        {
            _lastFrame.AsSpan(0, leds.Length).CopyTo(frame);
            return;
        }
        int cells = cols * rows;
        if (_grid == null || _grid.Length != cells) _grid = new RgbColor[cells];
        src.Sample(_grid);
        var sr = _smoothR;
        var sg = _smoothG!;
        var sb = _smoothB!;
        var grid = _grid.AsSpan();
        float elapsed = ctx.Elapsed > 0f ? ctx.Elapsed : ctx.Dt;
        float a = elapsed > 0f ? 1f - MathF.Exp(-elapsed * (2f + (1f - _smoothing) * 18f)) : 1f;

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
                RgbColor mixed;
                if (_ignoreBlack)
                {
                    // edge 同样忽略近黑像素，避免黑边拉暗边缘采样。
                    float r = 0f, g = 0f, b = 0f, wsum = 0f;
                    if (w00 > 0f && (c00.R >= 10 || c00.G >= 10 || c00.B >= 10)) { r += c00.R * w00; g += c00.G * w00; b += c00.B * w00; wsum += w00; }
                    if (w10 > 0f && (c10.R >= 10 || c10.G >= 10 || c10.B >= 10)) { r += c10.R * w10; g += c10.G * w10; b += c10.B * w10; wsum += w10; }
                    if (w01 > 0f && (c01.R >= 10 || c01.G >= 10 || c01.B >= 10)) { r += c01.R * w01; g += c01.G * w01; b += c01.B * w01; wsum += w01; }
                    if (w11 > 0f && (c11.R >= 10 || c11.G >= 10 || c11.B >= 10)) { r += c11.R * w11; g += c11.G * w11; b += c11.B * w11; wsum += w11; }
                    mixed = wsum > 0f
                        ? new RgbColor(RgbColor.ToByte(r / wsum), RgbColor.ToByte(g / wsum), RgbColor.ToByte(b / wsum), 255)
                        : new RgbColor(
                            RgbColor.ToByte(c00.R * w00 + c10.R * w10 + c01.R * w01 + c11.R * w11),
                            RgbColor.ToByte(c00.G * w00 + c10.G * w10 + c01.G * w01 + c11.G * w11),
                            RgbColor.ToByte(c00.B * w00 + c10.B * w10 + c01.B * w01 + c11.B * w11), 255);
                }
                else
                {
                    mixed = new RgbColor(
                        RgbColor.ToByte(c00.R * w00 + c10.R * w10 + c01.R * w01 + c11.R * w11),
                        RgbColor.ToByte(c00.G * w00 + c10.G * w10 + c01.G * w01 + c11.G * w11),
                        RgbColor.ToByte(c00.B * w00 + c10.B * w10 + c01.B * w01 + c11.B * w11), 255);
                }
                frame[i] = Smooth(i, Fx.Lit(_bg, mixed, _brightness), a, sr, sg, sb);
            }
        }
        else if (_style == 1)
        {
            var target = Fx.Lit(_bg, Average(grid, cols, rows, 0, 0, cols - 1, rows - 1), _brightness);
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
                float level = (0.25f + 0.75f * (1f - dist)) * _brightness;
                frame[i] = Smooth(i, Fx.Lit(_bg, center, level), a, sr, sg, sb);
            }
        }

        if (versioned) version = versionedSource!.Version;
        _consumedVersion = version;
        bool same = _hasLastFrame && _lastFrame != null && _lastFrame.Length == leds.Length
            && frame[..leds.Length].SequenceEqual(_lastFrame.AsSpan());
        if (same)
        {
            _settled = true;
        }
        else
        {
            if (_lastFrame == null || _lastFrame.Length != leds.Length) _lastFrame = new RgbColor[leds.Length];
            frame[..leds.Length].CopyTo(_lastFrame);
            _hasLastFrame = true;
            _settled = false;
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
