namespace TopLapRgb.Core.Effects;

public sealed class ReactiveZoneEffect : LightEffect
{
    public const string EffectId = "reactive-zone";

    private static readonly string[] Modes = ["neighbor", "zone"];
    private static readonly string[] Shapes = ["circle", "square", "diamond"];

    /// <summary>104 键宽度约 22 个 keyUnit。</summary>
    private const float KeyUnitNorm = 1f / 22f;

    private static readonly ParamDef[] Defs =
    [
        S.Enum("mode", "模式", Modes, "neighbor"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "触发色", "#33c8ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "次色", "#ff2d92", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.DecaySpeed("消退速度", "1.0"),
        S.Slider("radius", "扩散半径", "2.0", 1.0, 8.0, 0.1, S.When("mode", "neighbor")),
        S.Slider("spreadBright", "扩散亮度", "0.8", 0, 1, 0.05, S.When("mode", "neighbor")),
        S.Enum("shape", "扩散形状", Shapes, "circle", v: S.When("mode", "neighbor")),
        S.Bool("holdPressed", "按住常亮", "false"),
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
        public bool Active;
        public float Slot;
    }

    private readonly Pulse[] _pulses = new Pulse[Capacity];
    private readonly ColorSet _c = new();
    private int _next;
    private int _count;
    private int _seq;
    private double _now;
    private int _mode;
    private ShapeKind _shape = ShapeKind.Circle;
    private float _radiusKeyUnits = 2.0f;
    private float _spreadBright = 0.8f;
    private bool _hold;
    private float _decaySpeed = Fx.SpeedDefault;
    private KeyMask[] _customGroupMasks = [];
    private int[] _ledFirstGroup = [];

    public override string Id => EffectId;
    public override string Name => "区块";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void AttachKeyGroups(KeyGroupSet? groups)
    {
        var custom = new List<ResolvedKeyGroup>();
        int ledCount = 0;
        if (groups != null)
        {
            foreach (ResolvedKeyGroup group in groups.Groups)
            {
                if (group.IsBuiltIn) continue;
                custom.Add(group);
                if (group.Mask.LedCount > ledCount) ledCount = group.Mask.LedCount;
                foreach (int index in group.Indices)
                    if (index + 1 > ledCount) ledCount = index + 1;
            }
        }
        _customGroupMasks = new KeyMask[custom.Count];
        _ledFirstGroup = new int[ledCount];
        Array.Fill(_ledFirstGroup, -1);
        // 重叠键组按 KeyGroupSet 顺序先定义优先：一个按键只归属第一个包含它的自定义键组。
        for (int gi = 0; gi < custom.Count; gi++)
        {
            _customGroupMasks[gi] = custom[gi].Mask;
            foreach (int index in custom[gi].Indices)
                if ((uint)index < (uint)ledCount && _ledFirstGroup[index] < 0) _ledFirstGroup[index] = gi;
        }
    }

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _mode = p.GetEnum("mode");
        _shape = p.GetEnum("shape") switch
        {
            1 => ShapeKind.Square,
            2 => ShapeKind.Diamond,
            _ => ShapeKind.Circle,
        };
        _radiusKeyUnits = Math.Clamp(p.GetFloat("radius"), 1.0f, 8.0f);
        _spreadBright = Math.Clamp(p.GetFloat("spreadBright"), 0f, 1f);
        _hold = p.GetBool("holdPressed");
        _decaySpeed = Math.Clamp(p.GetFloat("decaySpeed"), Fx.SpeedMin, Fx.DecaySpeedMax);
    }

    private float LifetimeSeconds() => 1.0f / _decaySpeed;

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
            _pulses[slot] = new Pulse { Led = ledIndex, Zone = zone, X = x, Y = y, PressTime = time, Pressed = true, Active = true, Slot = _seq++ };
            _next = (slot + 1) % Capacity;
            return;
        }
        if (!_pulses[_next].Active) _count++;
        _pulses[_next] = new Pulse { Led = ledIndex, Zone = zone, X = x, Y = y, PressTime = time, Pressed = true, Active = true, Slot = _seq++ };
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
        var leds = ctx.Leds;
        int ledCount = Math.Min(frame.Length, leds.Length);
        frame[..ledCount].Fill(_c.Bg);
        if (_count == 0) return;

        float life = LifetimeSeconds();
        float aspect = ctx.Aspect;
        float radius = _radiusKeyUnits * KeyUnitNorm * aspect;

        for (int p = 0; p < Capacity; p++)
        {
            ref var pulse = ref _pulses[p];
            if (!pulse.Active) continue;
            if (!IsAlive(pulse, _now, life))
            {
                pulse.Active = false;
                _count--;
                continue;
            }

            double start = _hold && pulse.Released ? pulse.ReleaseTime : pulse.PressTime;
            float t = Math.Clamp((float)((_now - start) / life), 0f, 1f);
            bool held = _hold && pulse.Pressed;
            var col = PulseFx.ColorAt(_c, pulse.Slot);

            if (_mode == 0)
            {
                // neighbor：光斑自按键向外扩张，邻居按可调亮度衰减。
                float fade = held ? 1f : MathF.Pow(1f - t, 1.35f);
                if (fade < 0.005f) continue;
                float reach = held ? radius : radius * MathF.Sqrt(t);
                float gain = 0.6f + _spreadBright * 2.4f;
                for (int i = 0; i < ledCount; i++)
                {
                    float fall;
                    if (i == pulse.Led) fall = 1f;
                    else
                    {
                        float dx = (leds[i].X - pulse.X) * aspect;
                        float dy = leds[i].Y - pulse.Y;
                        float dist = Shape.EvalDistance(_shape, dx, dy, false);
                        if (!(dist < reach)) continue;
                        fall = MathF.Pow(1f - dist / reach, 0.7f);
                    }
                    Fx.Glow(ref frame[i], col, MathF.Min(1f, fade * fall * gain));
                }
            }
            else
            {
                float level = held ? 1f : (1f - t) * (1f - t);
                if (level < 0.005f) continue;
                int gi = (uint)pulse.Led < (uint)_ledFirstGroup.Length ? _ledFirstGroup[pulse.Led] : -1;
                if (gi >= 0)
                {
                    KeyMask mask = _customGroupMasks[gi];
                    for (int i = 0; i < ledCount; i++)
                    {
                        if (!mask.Contains(i)) continue;
                        Fx.Glow(ref frame[i], col, level);
                    }
                    continue;
                }
                for (int i = 0; i < ledCount; i++)
                {
                    if (leds[i].Zone != pulse.Zone) continue;
                    Fx.Glow(ref frame[i], col, level);
                }
            }
        }
    }
}
