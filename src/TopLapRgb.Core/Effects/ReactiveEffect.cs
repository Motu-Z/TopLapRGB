namespace TopLapRgb.Core.Effects;

public sealed class ReactiveEffect : LightEffect
{
    public const string EffectId = "reactive";

    private static readonly string[] Styles = ["单键消退", "邻近扩散", "所属区域"];

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "单键消退"),
        S.Mode(Opts.Color3, "单色"),
        S.Color("color", "触发色", "#33c8ff"),
        S.Color("color2", "次色", "#ff2d92"),
        S.Palette(S.Rainbow, ["多彩"]),
        S.Slider("radius", "扩散半径", "0.07", 0, 0.25, 0.01, S.When("style", "邻近扩散")),
        S.Enum("shape", "扩散形状", Shape.Options, "圆形", v: S.When("style", "邻近扩散")),
        S.Enum("falloff", "衰减曲线", Falloff.Options, "指数"),
        S.Bool("holdWhilePressed", "按住保持常亮", "false"),
        S.Enum("retriggerMode", "重触发", Opts.Retrigger, "叠加", Fx.GroupColor),
        S.Slider("speed", "消退速度", "5", 1, 10, 1),
        S.Bg(),
        S.BgColor(),
    ];

    private const int Capacity = 48;
    private struct Pulse
    {
        public int Led;
        public int Zone;
        public float X, Y;
        public double PressTime;
        public double ReleaseTime;
        public bool Pressed;
        public bool Released;
        public bool Dead;
        public bool Active;
        public float Slot;
    }

    private readonly Pulse[] _pulses = new Pulse[Capacity];
    private int _next;
    private int _count;
    private int _seq;
    private double _now;
    private readonly ColorSet _c = new();
    private int _style;
    private ShapeKind _shape;
    private FalloffKind _falloff;
    private float _radius = 0.07f;
    private bool _hold;
    private int _retrigger;
    private float _speed = 5f;

    public override string Id => EffectId;
    public override string Name => "单键触发";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _shape = Shape.Parse(p.GetString("shape"));
        _falloff = Falloff.Parse(p.GetString("falloff"));
        _radius = MathF.Max(0f, p.GetFloat("radius"));
        _hold = p.GetBool("holdWhilePressed");
        _retrigger = p.GetEnum("retriggerMode");
        _speed = p.GetFloat("speed");
    }

    public override void Trigger(int ledIndex, int zone, float x, float y, double time)
    {
        if (_hold)
        {
            for (int i = 0; i < Capacity; i++)
            {
                ref var held = ref _pulses[i];
                if (held.Active && !held.Dead && held.Pressed && held.Led == ledIndex) return;
            }
        }
        if (_retrigger == 1)
        {
            for (int i = 0; i < Capacity; i++)
            {
                ref var pulse = ref _pulses[i];
                if (!pulse.Active || pulse.Dead) continue;
                if (pulse.Led == ledIndex || (_style == 2 && pulse.Zone == zone))
                    pulse.Dead = true;
            }
        }
        if (_hold)
        {
            int slot = FreeHoldSlot(time);
            if (slot < 0) return;
            if (!_pulses[slot].Active) _count++;
            _pulses[slot] = new Pulse { Led = ledIndex, Zone = zone, X = x, Y = y, PressTime = time, Pressed = true, Active = true, Slot = _seq++ };
            _next = (slot + 1) % Capacity;
            return;
        }
        if (!_pulses[_next].Active) _count++;
        _pulses[_next] = new Pulse { Led = ledIndex, Zone = zone, X = x, Y = y, PressTime = time, Pressed = true, Active = true, Slot = _seq++ };
        _next = (_next + 1) % Capacity;
    }

    /// <summary>按住态优先：先取空/过期槽，其次复用已松手消退中的槽；全部仍按住时返回 -1。</summary>
    private int FreeHoldSlot(double time)
    {
        float rate = DecayRate();
        for (int i = 0; i < Capacity; i++)
        {
            ref var pulse = ref _pulses[i];
            if (!pulse.Active || pulse.Dead || !IsAlive(pulse, time, rate)) return i;
        }
        for (int i = 0; i < Capacity; i++)
        {
            if (!_pulses[i].Pressed) return i;
        }
        return -1;
    }

    private float DecayRate() => 0.6f + Math.Clamp(_speed, 1f, 10f) * 0.45f;

    public override void Release(int ledIndex, double time)
    {
        for (int i = 0; i < Capacity; i++)
        {
            ref var p = ref _pulses[i];
            if (!p.Active || p.Dead || !p.Pressed || p.Led != ledIndex) continue;
            p.Pressed = false;
            if (!p.Released)
            {
                p.Released = true;
                p.ReleaseTime = time;
            }
        }
    }

    public override void ReleaseAll()
    {
        for (int i = 0; i < Capacity; i++)
        {
            ref var p = ref _pulses[i];
            if (!p.Active || p.Dead || !p.Pressed) continue;
            p.Pressed = false;
            if (!p.Released)
            {
                p.Released = true;
                p.ReleaseTime = _now;
            }
        }
    }

    public override void Reset()
    {
        _count = 0;
        _next = 0;
        Array.Clear(_pulses);
    }

    private void Prune(double now, float rate)
    {
        for (int i = 0; i < Capacity; i++)
        {
            ref var pulse = ref _pulses[i];
            if (!pulse.Active || IsAlive(pulse, now, rate)) continue;
            pulse.Active = false;
            pulse.Dead = true;
            _count--;
        }
    }

    private bool IsAlive(in Pulse pulse, double now, float rate)
    {
        if (pulse.Dead) return false;
        if (_hold && pulse.Pressed) return true;
        double start = _hold && pulse.Released ? pulse.ReleaseTime : pulse.PressTime;
        double age = now - start;
        if (age < -0.001) return true;
        if (age < 0) age = 0;
        if (age > 8) return false;
        return PulseFx.DecayLevel(age, rate, _falloff) >= 0.01f;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        _now = ctx.Time;
        var leds = ctx.Leds;
        if (_c.BgEnabled) frame.Fill(new RgbColor(_c.Bg.R, _c.Bg.G, _c.Bg.B, 255));
        else frame.Clear();
        float rate = DecayRate();
        Prune(_now, rate);
        if (_count == 0) return;

        for (int p = 0; p < Capacity; p++)
        {
            var pulse = _pulses[p];
            if (!pulse.Active || pulse.Dead) continue;
            float level;
            if (_hold && pulse.Pressed)
            {
                level = 1f;
            }
            else
            {
                double start = _hold && pulse.Released ? pulse.ReleaseTime : pulse.PressTime;
                double age = ctx.Time - start;
                if (age < -0.001) continue;
                if (age < 0) age = 0;
                level = PulseFx.DecayLevel(age, rate, _falloff);
            }
            if (level < 0.01f) continue;
            var col = PulseFx.ColorAt(_c, pulse.Slot);
            int pRow = (uint)pulse.Led < (uint)leds.Length ? leds[pulse.Led].Row : -1;
            for (int i = 0; i < leds.Length; i++)
            {
                float fall;
                if (_style == 0)
                {
                    if (i != pulse.Led) continue;
                    fall = 1f;
                }
                else if (_style == 1)
                {
                    if (i == pulse.Led) fall = 1f;
                    else if (_radius > 0f)
                    {
                        float dx = leds[i].X - pulse.X, dy = leds[i].Y - pulse.Y;
                        float dist = Shape.EvalDistance(_shape, dx, dy, leds[i].Row == pRow);
                        if (!(dist < _radius)) continue;
                        fall = 1f - dist / _radius;
                    }
                    else continue;
                }
                else
                {
                    if (leds[i].Zone != pulse.Zone) continue;
                    fall = 1f;
                }
                Fx.Glow(ref frame[i], col, level * fall, _c.BgEnabled);
            }
        }
    }
}
