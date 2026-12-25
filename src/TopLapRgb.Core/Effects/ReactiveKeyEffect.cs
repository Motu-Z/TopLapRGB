namespace TopLapRgb.Core.Effects;

public sealed class ReactiveKeyEffect : LightEffect
{
    public const string EffectId = "reactive-key";

    private static readonly ParamDef[] Defs =
    [
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "触发色", "#33c8ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#ff2d92", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Loop(),
        S.DecaySpeed("消退速度", "1.0"),
        S.Bool("holdPressed", "按住常亮", "false"),
        S.BgColor(),
    ];

    private const int Capacity = 48;
    private struct Pulse
    {
        public int Led;
        public double PressTime;
        public double ReleaseTime;
        public bool Pressed;
        public bool Released;
        public bool Active;
        public float Slot;
    }

    private readonly Pulse[] _pulses = new Pulse[Capacity];
    private readonly ColorSet _c = new();
    private int _next;
    private int _count;
    private int _seq;
    private double _now;
    private bool _hold;
    private float _decaySpeed = Fx.SpeedDefault;

    public override string Id => EffectId;
    public override string Name => "单键";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _hold = p.GetBool("holdPressed");
        _decaySpeed = Math.Clamp(p.GetFloat("decaySpeed"), Fx.SpeedMin, Fx.DecaySpeedMax);
    }

    // 解耦 PulseFx 的 ExpDecayK=5f 限制：支持真正瞬时快消与长余晖。
    private float LifetimeSeconds() => 0.9f / _decaySpeed;

    public override void Trigger(int ledIndex, int zone, float x, float y, double time)
    {
        if (_hold)
        {
            for (int i = 0; i < Capacity; i++)
            {
                ref var held = ref _pulses[i];
                if (held.Active && held.Pressed && held.Led == ledIndex) return;
            }
            int slot = FreeHoldSlot(time);
            if (slot < 0) return;
            if (!_pulses[slot].Active) _count++;
            _pulses[slot] = new Pulse { Led = ledIndex, PressTime = time, Pressed = true, Active = true, Slot = _seq++ };
            _next = (slot + 1) % Capacity;
            return;
        }
        if (!_pulses[_next].Active) _count++;
        _pulses[_next] = new Pulse { Led = ledIndex, PressTime = time, Pressed = true, Active = true, Slot = _seq++ };
        _next = (_next + 1) % Capacity;
    }

    private int FreeHoldSlot(double time)
    {
        float life = LifetimeSeconds();
        for (int i = 0; i < Capacity; i++)
        {
            if (!_pulses[i].Active || !IsAlive(_pulses[i], time, life)) return i;
        }
        for (int i = 0; i < Capacity; i++)
        {
            if (!_pulses[i].Pressed) return i;
        }
        return -1;
    }

    public override void Release(int ledIndex, double time)
    {
        for (int i = 0; i < Capacity; i++)
        {
            ref var p = ref _pulses[i];
            if (!p.Active || !p.Pressed || p.Led != ledIndex) continue;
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
            if (!p.Active || !p.Pressed) continue;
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

    private bool IsAlive(in Pulse pulse, double now, float life)
    {
        if (_hold && pulse.Pressed) return true;
        double start = _hold && pulse.Released ? pulse.ReleaseTime : pulse.PressTime;
        double age = now - start;
        if (age < -0.001) return true;
        return age < life;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        _now = ctx.Time;
        int ledCount = Math.Min(frame.Length, ctx.Leds.Length);
        frame[..ledCount].Fill(_c.Bg);
        if (_count == 0) return;

        float life = LifetimeSeconds();
        for (int i = 0; i < Capacity; i++)
        {
            ref var pulse = ref _pulses[i];
            if (!pulse.Active) continue;
            if (!IsAlive(pulse, _now, life))
            {
                pulse.Active = false;
                _count--;
                continue;
            }
            if ((uint)pulse.Led >= (uint)ledCount) continue;

            float level;
            if (_hold && pulse.Pressed)
            {
                level = 1f;
            }
            else
            {
                double start = _hold && pulse.Released ? pulse.ReleaseTime : pulse.PressTime;
                float t = Math.Clamp((float)((_now - start) / life), 0f, 1f);
                level = (1f - t) * (1f - t);
            }
            if (level > 0.005f)
                Fx.Glow(ref frame[pulse.Led], PulseFx.ColorAt(_c, pulse.Slot), level);
        }
    }
}
