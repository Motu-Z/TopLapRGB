namespace TopLapRgb.Core.Effects;

public sealed class RippleEffect : LightEffect
{
    public const string EffectId = "ripple";

    /// <summary>专注二维水波纹形状（cross/row/col 已拆出至 BeamEffect）。</summary>
    private static readonly string[] Shapes2D = ["circle", "square", "diamond"];

    private const float KeyUnitNorm = 1f / 22f;

    private static readonly ParamDef[] Defs =
    [
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "涟漪色", "#00e5ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#ff2d92", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Speed("扩散速度", "1.0"),
        S.Bool("interference", "水波干涉", "false"),
        S.Enum("shape", "扩散形状", Shapes2D, "circle"),
        S.Slider("width", "环宽", "1.0", 0.5, 8.0, 0.1),
        S.BgColor(),
    ];

    private const int Capacity = 64;
    private struct Pulse
    {
        public int Led;
        public float X, Y;
        public double Start;
        public float Slot;
        public bool Active;
    }

    private readonly Pulse[] _pulses = new Pulse[Capacity];
    private int _next;
    private int _count;
    private int _seq;
    private readonly ColorSet _c = new();
    private ShapeKind _shape = ShapeKind.Circle;
    private float _widthKeyUnits = 1.0f;
    private bool _interference;
    private float _speed = Fx.SpeedDefault;
    private float[] _ampR = [];
    private float[] _ampG = [];
    private float[] _ampB = [];
    private float[] _energy = [];

    public override string Id => EffectId;
    public override string Name => "涟漪";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Attach(int ledCount)
    {
        if (ledCount <= 0) return;
        if (_ampR.Length != ledCount)
        {
            _ampR = new float[ledCount];
            _ampG = new float[ledCount];
            _ampB = new float[ledCount];
            _energy = new float[ledCount];
        }
    }

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _shape = p.GetEnum("shape") switch
        {
            1 => ShapeKind.Square,
            2 => ShapeKind.Diamond,
            _ => ShapeKind.Circle,
        };
        _widthKeyUnits = Math.Clamp(p.GetFloat("width"), 0.5f, 8.0f);
        _interference = p.GetBool("interference");
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
    }

    public override void Trigger(int ledIndex, int zone, float x, float y, double time)
    {
        if (!_pulses[_next].Active) _count++;
        _pulses[_next] = new Pulse { Led = ledIndex, X = x, Y = y, Start = time, Slot = _seq++, Active = true };
        _next = (_next + 1) % Capacity;
    }

    public override void Reset()
    {
        _count = 0;
        _next = 0;
        Array.Clear(_pulses);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        int ledCount = Math.Min(frame.Length, leds.Length);
        frame[..ledCount].Fill(_c.Bg);
        if (_count == 0) return;

        float aspect = ctx.Aspect;
        float expand = Fx.Rate(_speed, 0.48f) * aspect;
        float maxR = 0.85f * aspect;
        float width = _widthKeyUnits * KeyUnitNorm * aspect;
        float tailWidth = width * 1.45f;

        for (int i = 0; i < Capacity; i++)
        {
            ref var slot = ref _pulses[i];
            if (!slot.Active) continue;
            double age = ctx.Time - slot.Start;
            if (age > 6 || age * expand > maxR)
            {
                slot.Active = false;
                _count--;
            }
        }
        if (_count == 0) return;

        if (_interference)
        {
            RenderInterference(frame, ctx, ledCount, expand, maxR, width, tailWidth);
            return;
        }

        if (_energy.Length < ledCount) return;
        Array.Clear(_energy, 0, ledCount);
        Array.Clear(_ampR, 0, ledCount);
        Array.Clear(_ampG, 0, ledCount);
        Array.Clear(_ampB, 0, ledCount);

        for (int p = 0; p < Capacity; p++)
        {
            var pulse = _pulses[p];
            if (!pulse.Active) continue;
            double age = ctx.Time - pulse.Start;
            if (age < 0) continue;
            float radius = (float)age * expand;
            if (radius > maxR) continue;
            float fade = Falloff.Eval(FalloffKind.Linear, radius / maxR);
            float originBoost = age < 0.16 ? 1f - (float)(age / 0.16) : 0f;
            var col = PulseFx.ColorAt(_c, pulse.Slot);

            for (int i = 0; i < ledCount; i++)
            {
                float inten = 0f;
                var l = leds[i];
                float dist = Shape.EvalDistance(_shape, (l.X - pulse.X) * aspect, l.Y - pulse.Y, false);
                if (!float.IsPositiveInfinity(dist))
                {
                    float signed = dist - radius;
                    float sigma = signed >= 0f ? width : tailWidth;
                    float norm = signed / sigma;
                    if (norm * norm <= 9f)
                        inten = MathF.Exp(-norm * norm * 2.2f) * fade;
                }
                if (i == pulse.Led && originBoost > inten) inten = originBoost;
                if (inten > 0.001f)
                {
                    _energy[i] += inten;
                    _ampR[i] += inten * col.R;
                    _ampG[i] += inten * col.G;
                    _ampB[i] += inten * col.B;
                }
            }
        }

        // 多波纹叠加按能量软饱和并保留色相，避免快速连按累积成白色。
        for (int i = 0; i < ledCount; i++)
        {
            float sum = _energy[i];
            if (sum <= 0.001f) continue;
            float inv = 1f / sum;
            var col = new RgbColor(
                RgbColor.ToByte(_ampR[i] * inv),
                RgbColor.ToByte(_ampG[i] * inv),
                RgbColor.ToByte(_ampB[i] * inv));
            frame[i] = Fx.Lit(_c, col, 1f - MathF.Exp(-sum));
        }
    }

    // 缓冲已在 Attach 预分配，Render 热路径零堆分配；输出经 Fx.Lit 保留背景 Alpha 合成。
    private void RenderInterference(Span<RgbColor> frame, EffectContext ctx, int ledCount, float expand, float maxR, float width, float tailWidth)
    {
        if (_ampR.Length < ledCount) return;
        const float twoPi = 2f * MathF.PI;
        Array.Clear(_ampR, 0, ledCount);
        Array.Clear(_ampG, 0, ledCount);
        Array.Clear(_ampB, 0, ledCount);

        var leds = ctx.Leds;
        float aspect = ctx.Aspect;
        float wavelength = MathF.Max(width * 1.2f, KeyUnitNorm * aspect);

        for (int p = 0; p < Capacity; p++)
        {
            var pulse = _pulses[p];
            if (!pulse.Active) continue;
            double age = ctx.Time - pulse.Start;
            if (age < 0) continue;
            float radius = (float)age * expand;
            if (radius > maxR) continue;
            float fade = Falloff.Eval(FalloffKind.Linear, radius / maxR);
            float originBoost = age < 0.16 ? 1f - (float)(age / 0.16) : 0f;
            var col = PulseFx.ColorAt(_c, pulse.Slot);
            float cr = col.R / 255f, cg = col.G / 255f, cb = col.B / 255f;

            for (int i = 0; i < ledCount; i++)
            {
                var l = leds[i];
                float dist = Shape.EvalDistance(_shape, (l.X - pulse.X) * aspect, l.Y - pulse.Y, false);
                float env = 0f;
                if (!float.IsPositiveInfinity(dist))
                {
                    float signed = dist - radius;
                    float sigma = signed >= 0f ? width : tailWidth;
                    float norm = signed / sigma;
                    if (norm * norm <= 9f)
                        env = MathF.Cos(signed / wavelength * twoPi) * MathF.Exp(-norm * norm * 2.2f) * fade;
                }
                if (i == pulse.Led && originBoost > MathF.Abs(env)) env = originBoost;
                _ampR[i] += env * cr;
                _ampG[i] += env * cg;
                _ampB[i] += env * cb;
            }
        }

        for (int i = 0; i < ledCount; i++)
        {
            float r = Math.Clamp(MathF.Abs(_ampR[i]), 0f, 1f);
            float g = Math.Clamp(MathF.Abs(_ampG[i]), 0f, 1f);
            float b = Math.Clamp(MathF.Abs(_ampB[i]), 0f, 1f);
            float inten = MathF.Max(r, MathF.Max(g, b));
            if (inten <= 0.005f) continue;
            var col = new RgbColor(
                RgbColor.ToByte(r / inten * 255f),
                RgbColor.ToByte(g / inten * 255f),
                RgbColor.ToByte(b / inten * 255f));
            frame[i] = Fx.Lit(_c, col, inten);
        }
    }
}
