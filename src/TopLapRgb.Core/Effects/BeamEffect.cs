namespace TopLapRgb.Core.Effects;

public sealed class BeamEffect : LightEffect
{
    public const string EffectId = "beam";

    private static readonly string[] Styles = ["cross", "row", "col"];
    private const float KeyUnitNorm = 1f / 22f;

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "cross"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "光束色", "#00e5ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#ff2d92", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.Speed("速度", "1.0"),
        S.Slider("trail", "拖尾长度", "3.0", 0.5, 8.0, 0.1),
        S.Slider("width", "光束宽度", "1.0", 0.5, 4.0, 0.1),
        S.BgColor(),
    ];

    private const int Capacity = 48;
    private struct Beam
    {
        public int Led;
        public int Row;
        public float X, Y;
        public double Start;
        public float Slot;
        public bool Active;
    }

    private readonly Beam[] _beams = new Beam[Capacity];
    private readonly ColorSet _c = new();
    private int _next;
    private int _count;
    private int _seq;
    private int _style;
    private float _speed = Fx.SpeedDefault;
    private float _trailKeyUnits = 3.0f;
    private float _widthKeyUnits = 1.0f;

    public override string Id => EffectId;
    public override string Name => "射线";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
        _trailKeyUnits = Math.Clamp(p.GetFloat("trail"), 0.5f, 8.0f);
        _widthKeyUnits = Math.Clamp(p.GetFloat("width"), 0.5f, 4.0f);
    }

    public override void Trigger(int ledIndex, int zone, float x, float y, double time)
    {
        if (!_beams[_next].Active) _count++;
        _beams[_next] = new Beam { Led = ledIndex, Row = -1, X = x, Y = y, Start = time, Slot = _seq++, Active = true };
        _next = (_next + 1) % Capacity;
    }

    public override void Reset()
    {
        _count = 0;
        _next = 0;
        Array.Clear(_beams);
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        int ledCount = Math.Min(frame.Length, leds.Length);
        frame[..ledCount].Fill(_c.Bg);
        if (_count == 0) return;

        float aspect = ctx.Aspect;
        float speedNorm = Fx.Rate(_speed, 0.9f) * aspect;
        float maxDist = 1.15f * aspect;
        float trail = _trailKeyUnits * KeyUnitNorm * aspect;
        // dx（已乘 aspect）与 dy 同为“键盘高度”物理尺度，不再重复乘 aspect。
        float halfW = MathF.Max(1e-4f, _widthKeyUnits * KeyUnitNorm * 0.5f * aspect);

        for (int b = 0; b < Capacity; b++)
        {
            ref var beam = ref _beams[b];
            if (!beam.Active) continue;
            double age = ctx.Time - beam.Start;
            if (age < 0) continue;
            float head = (float)age * speedNorm;
            if (head - trail > maxDist)
            {
                beam.Active = false;
                _count--;
                continue;
            }
            if (beam.Row < 0 && (uint)beam.Led < (uint)leds.Length)
                beam.Row = leds[beam.Led].Row;

            var col = PulseFx.ColorAt(_c, beam.Slot);
            bool doRow = _style is 0 or 1;
            bool doCol = _style is 0 or 2;

            for (int i = 0; i < ledCount; i++)
            {
                var l = leds[i];
                float dx = MathF.Abs(l.X - beam.X) * aspect;
                float dy = MathF.Abs(l.Y - beam.Y);
                float best = 0f;

                if (doRow && dy < halfW)
                {
                    float behind = head - dx;
                    if (behind >= 0f && behind < trail)
                    {
                        float headFall = 1f - behind / trail;
                        float crossFall = 1f - (dy / halfW) * (dy / halfW);
                        best = MathF.Max(best, headFall * crossFall);
                    }
                }
                if (doCol && dx < halfW)
                {
                    float behind = head - dy;
                    if (behind >= 0f && behind < trail)
                    {
                        float headFall = 1f - behind / trail;
                        float crossFall = 1f - (dx / halfW) * (dx / halfW);
                        best = MathF.Max(best, headFall * crossFall);
                    }
                }
                if (best > 0.005f)
                    Fx.Glow(ref frame[i], col, best);
            }
        }
    }
}
