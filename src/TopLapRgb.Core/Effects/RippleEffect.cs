namespace TopLapRgb.Core.Effects;

public sealed class RippleEffect : LightEffect
{
    public const string EffectId = "ripple";

    private static readonly ParamDef[] Defs =
    [
        S.Enum("shape", "扩散形状", Shape.Options, "circle"),
        S.Enum("falloff", "衰减曲线", Falloff.Options, "linear"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "涟漪色", "#00e5ff"),
        S.Color("color2", "次色", "#ff2d92"),
        S.Palette(S.Rainbow, ["multi"]),
        S.Slider("width", "环宽", "0.10", 0.01, 0.2, 0.01),
        S.Enum("retriggerMode", "重触发", Opts.Retrigger, "stack", Fx.GroupColor),
        S.Speed("扩散速度", "0.45"),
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
    private ShapeKind _shape;
    private FalloffKind _falloff;
    private float _width = 0.10f;
    private int _retrigger;
    private float _speed = 0.45f;

    public override string Id => EffectId;
    public override string Name => "按键涟漪";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _shape = (ShapeKind)p.GetEnum("shape");
        _falloff = (FalloffKind)p.GetEnum("falloff");
        _width = MathF.Max(0.02f, p.GetFloat("width"));
        _retrigger = p.GetEnum("retriggerMode");
        _speed = p.GetFloat("speed");
    }

    public override void Trigger(int ledIndex, int zone, float x, float y, double time)
    {
        if (_retrigger == 1)
        {
            for (int i = 0; i < Capacity; i++)
            {
                if (!_pulses[i].Active || _pulses[i].Led != ledIndex) continue;
                _pulses[i].Start = time;
                _pulses[i].X = x;
                _pulses[i].Y = y;
                return;
            }
        }
        if (!_pulses[_next].Active) _count++;
        _pulses[_next] = new Pulse { Led = ledIndex, X = x, Y = y, Start = time, Slot = _seq++, Active = true };
        _next = (_next + 1) % Capacity;
    }

    public override void Release(int ledIndex, double time) { }

    public override void ReleaseAll() { }

    public override void Reset()
    {
        _count = 0;
        _next = 0;
        Array.Clear(_pulses);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        frame.Fill(_c.Bg);

        float aspect = ctx.Aspect;
        float expand = (0.12f + Math.Clamp(_speed, 0f, 1f) * 0.75f) * aspect;
        bool compact = _shape is ShapeKind.Circle or ShapeKind.Diamond or ShapeKind.Square;
        float maxR = compact ? 0.85f * aspect
            : _shape == ShapeKind.Column ? 1.05f
            : 1.05f * aspect;
        float width = MathF.Max(_width, 0.02f);
        float tailWidth = width * 1.45f;
        int ledCount = Math.Min(frame.Length, leds.Length);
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
        for (int p = 0; p < Capacity; p++)
        {
            var pulse = _pulses[p];
            if (!pulse.Active) continue;
            double age = ctx.Time - pulse.Start;
            if (age < 0) continue;
            float radius = (float)age * expand;
            if (radius > maxR) continue;
            float fade = Falloff.Eval(_falloff, radius / maxR);
            int pRow = (uint)pulse.Led < (uint)leds.Length ? leds[pulse.Led].Row : -1;
            float px = pulse.X, py = pulse.Y;
            float originBoost = age < 0.16 ? (1f - (float)(age / 0.16)) : 0f;
            var col = PulseFx.ColorAt(_c, pulse.Slot);
            for (int i = 0; i < ledCount; i++)
            {
                float inten = 0f;
                var l = leds[i];
                float dist = Shape.EvalDistance(_shape, (l.X - px) * aspect, l.Y - py, l.Row == pRow, 0.045f * aspect);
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
                    Fx.Glow(ref frame[i], col, inten);
            }
        }
    }
}
