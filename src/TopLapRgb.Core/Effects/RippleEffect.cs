namespace TopLapRgb.Core.Effects;

public sealed class RippleEffect : LightEffect
{
    public const string EffectId = "ripple";

    private static readonly string[] Styles = ["圆形", "十字", "单行扩散", "单列扩散"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "圆形"),
        S.Mode(Opts.Color3, "单色"),
        S.Color("color", "涟漪色", "#00e5ff"),
        S.Color("color2", "次色", "#ff2d92"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Slider("width", "环宽", "0.05", 0.01, 0.2, 0.01),
        S.Enum("retriggerMode", "重触发", Opts.Retrigger, "叠加", Fx.GroupColor),
        S.Slider("speed", "扩散速度", "5", 1, 10, 1),
        S.Bg(),
        S.BgColor(),
    ];

    private const int Capacity = 32;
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
    private int _style;
    private float _width = 0.05f;
    private int _retrigger;
    private float _speed = 5f;

    public override string Id => EffectId;
    public override string Name => "按键涟漪";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _width = MathF.Max(0.005f, p.GetFloat("width"));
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
        if (_c.BgEnabled) frame.Fill(new RgbColor(_c.Bg.R, _c.Bg.G, _c.Bg.B, 255));
        else frame.Clear();

        float expand = 0.12f + Math.Clamp(_speed, 1f, 10f) * 0.075f;
        float maxR = _style == 0 ? 0.85f : 1.05f;
        float width = _width;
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
            float fade = 1f - radius / maxR;
            int pRow = (uint)pulse.Led < (uint)leds.Length ? leds[pulse.Led].Row : -1;
            float px = pulse.X, py = pulse.Y;
            var col = _c.Mode == 0 ? _c.C1
                : _c.Mode == 1 ? RgbColor.Lerp(_c.C1, _c.C2, Fx.Fold01(pulse.Slot * 0.37f))
                : Fx.PaletteAt(_c.Pal, _c.PalCount, pulse.Slot * 0.19f, _c.Bounce);
            for (int i = 0; i < leds.Length; i++)
            {
                var l = leds[i];
                float dist;
                if (_style == 0)
                {
                    float dx = l.X - px, dy = l.Y - py;
                    dist = MathF.Sqrt(dx * dx + dy * dy);
                }
                else if (_style == 1)
                {
                    if (l.Row == pRow) dist = MathF.Abs(l.X - px);
                    else if (MathF.Abs(l.X - px) < 0.045f) dist = MathF.Abs(l.Y - py);
                    else continue;
                }
                else if (_style == 2)
                {
                    if (l.Row != pRow) continue;
                    dist = MathF.Abs(l.X - px);
                }
                else
                {
                    if (MathF.Abs(l.X - px) >= 0.045f) continue;
                    dist = MathF.Abs(l.Y - py);
                }
                float d = MathF.Abs(dist - radius);
                if (d >= width) continue;
                float inten = (1f - d / width) * fade;
                Fx.Glow(ref frame[i], col, inten, _c.BgEnabled);
            }
        }
    }
}
