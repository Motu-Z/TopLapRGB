namespace TopLapRgb.Core.Effects;

public sealed class ScanEffect : LightEffect
{
    public const string EffectId = "scan";

    private static readonly string[] Styles = ["oneway", "bounce", "collide", "volley"];
    private const float KeyUnitNorm = 1f / 22f;

    private static readonly ParamDef[] Defs =
    [
        S.Enum("style", "样式", Styles, "oneway"),
        S.Mode(Opts.Color3, "single"),
        S.Color("color", "扫光色", "#00e5ff", S.When("colorMode", "single", "dual")),
        S.Color("color2", "辅色", "#ff2d7a", S.When("colorMode", "dual")),
        S.Palette(S.Rainbow, ["multi"]),
        S.Direction("0"),
        S.Speed("速率", "1.0"),
        S.Slider("width", "扫光宽度", "2.5", 0.5, 8.0, 0.1),
        S.Slider("beams", "光束数", "7", 3, 12, 1, S.When("style", "volley")),
        S.Slider("minBright", "暗部亮度", "0", 0, 1, 0.01),
        S.BgColor(),
    ];

    private readonly ColorSet _c = new();
    private int _style;
    private int _beams = 7;
    private float _dir;
    private float _width = 2.5f * KeyUnitNorm;
    private float _minBright;
    private float _speed = Fx.SpeedDefault;
    private float _minX, _maxX, _minY, _maxY;
    private float _fanOx, _fanOy, _fanMaxR = 1f;
    private bool _hasBounds;

    public override string Id => EffectId;
    public override string Name => "扫描";
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _c.Load(p, Fx.Rainbow);
        _style = p.GetEnum("style");
        _dir = p.GetFloat("direction");
        _width = Math.Clamp(p.GetFloat("width"), 0.5f, 8.0f) * KeyUnitNorm;
        _beams = Math.Clamp((int)MathF.Round(p.GetFloat("beams")), 3, 12);
        _minBright = Math.Clamp(p.GetFloat("minBright"), 0f, 1f);
        _speed = Math.Clamp(p.GetFloat("speed"), Fx.SpeedMin, Fx.SpeedMax);
        UpdateFanFrame();
    }

    public override void AttachLayout(ReadOnlySpan<LedPoint> leds, int layoutKey)
    {
        base.AttachLayout(leds, layoutKey);
        if (leds.Length == 0)
        {
            _hasBounds = false;
            return;
        }
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        foreach (var l in leds)
        {
            minX = MathF.Min(minX, l.X - l.Width * 0.5f);
            maxX = MathF.Max(maxX, l.X + l.Width * 0.5f);
            minY = MathF.Min(minY, l.Y - l.Height * 0.5f);
            maxY = MathF.Max(maxY, l.Y + l.Height * 0.5f);
        }
        _minX = minX; _maxX = maxX; _minY = minY; _maxY = maxY;
        _hasBounds = true;
        UpdateFanFrame();
    }

    private void UpdateFanFrame()
    {
        if (!_hasBounds) return;
        float rad = _dir * (MathF.PI / 180f);
        float cos = MathF.Cos(rad), sin = MathF.Sin(rad);
        float cx = (_minX + _maxX) * 0.5f, cy = (_minY + _maxY) * 0.5f;
        float ext = (_maxX - _minX) * 0.5f * MathF.Abs(cos) + (_maxY - _minY) * 0.5f * MathF.Abs(sin);
        _fanOx = cx - cos * ext;
        _fanOy = cy - sin * ext;
        float maxR = 0f;
        for (int xi = 0; xi < 2; xi++)
        for (int yi = 0; yi < 2; yi++)
        {
            float x = xi == 0 ? _minX : _maxX, y = yi == 0 ? _minY : _maxY;
            maxR = MathF.Max(maxR, MathF.Sqrt((x - _fanOx) * (x - _fanOx) + (y - _fanOy) * (y - _fanOy)));
        }
        _fanMaxR = MathF.Max(maxR, 0.05f);
    }

    private RgbColor BeamColor(float u) => _c.Mode switch
    {
        0 => _c.C1,
        1 => RgbColor.Lerp(_c.C1, _c.C2, u),
        _ => Fx.PaletteAt(_c.Pal, _c.PalCount, u, _c.Bounce),
    };

    private float SoftBand(float dist)
    {
        if (dist >= _width) return 0f;
        float f = 1f - dist / _width;
        return f * f;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        if (_style == 3)
        {
            RenderVolley(frame, leds, count, ctx);
            return;
        }

        double td = ctx.Time * Fx.Rate(_speed, 0.55f);
        float p01 = (float)(td - Math.Floor(td));

        for (int i = 0; i < count; i++)
        {
            float u = Fx.AngleU(_dir, leds[i].X, leds[i].Y);
            float level;
            if (_style == 0) // oneway：严格单调 0->1
            {
                float behind = Fx.Frac(p01 - u);
                level = SoftBand(behind);
            }
            else if (_style == 1) // bounce：线性往返
            {
                float pos = Fx.Fold01(p01);
                level = SoftBand(MathF.Abs(u - pos));
            }
            else // collide：两端匀速对撞（三角波，无峰值停顿）
            {
                float pos = Fx.Fold01(p01) * 0.5f;
                float d1 = MathF.Abs(u - pos);
                float d2 = MathF.Abs(u - (1f - pos));
                level = MathF.Max(SoftBand(d1), SoftBand(d2));
            }

            level = _minBright + (1f - _minBright) * level;
            frame[i] = Fx.Lit(_c, BeamColor(u), level);
        }
    }

    private void RenderVolley(Span<RgbColor> frame, ReadOnlySpan<LedPoint> leds, int count, EffectContext ctx)
    {
        if (count <= 0) return;
        const float active = 0.78f;
        const float fanHalf = 0.785f; // 45°
        const float trail = 0.18f; // 约 4 键长拖尾
        double td = ctx.Time * Fx.Rate(_speed, 0.8f);
        float cycle = Fx.Frac((float)td);
        bool activeNow = cycle < active;
        float headR = activeNow ? _fanMaxR * (cycle / active) : 0f;
        float beamHalfW = Math.Clamp(_width * 0.28f, 0.004f, 0.07f);
        float rad = _dir * (MathF.PI / 180f);
        float step = 2f * fanHalf / (_beams - 1);
        float invSpan = 1f / (_beams - 1);

        for (int i = 0; i < count; i++)
        {
            float dx = leds[i].X - _fanOx;
            float dy = leds[i].Y - _fanOy;
            float r = MathF.Sqrt(dx * dx + dy * dy);
            if (!activeNow || r <= 0.0001f || r > headR)
            {
                frame[i] = Fx.Lit(_c, _c.C1, 0f);
                continue;
            }
            float behind = headR - r;
            if (behind >= trail)
            {
                frame[i] = Fx.Lit(_c, _c.C1, 0f);
                continue;
            }
            float ang = MathF.Atan2(dy, dx) - rad;
            if (ang > MathF.PI) ang -= MathF.Tau;
            else if (ang < -MathF.PI) ang += MathF.Tau;
            if (MathF.Abs(ang) > fanHalf + 0.01f)
            {
                frame[i] = Fx.Lit(_c, _c.C1, 0f);
                continue;
            }
            int k = Math.Clamp((int)MathF.Round((ang + fanHalf) / step), 0, _beams - 1);
            float rayAng = -fanHalf + k * step;
            float dAng = ang - rayAng;
            float perp = MathF.Abs(r * MathF.Sin(dAng));
            float wf = 1f - perp / beamHalfW;
            if (wf <= 0f)
            {
                frame[i] = Fx.Lit(_c, _c.C1, 0f);
                continue;
            }
            wf *= wf;
            float rf = 1f - behind / trail;
            rf *= rf;
            float level = wf * rf;
            level = _minBright + (1f - _minBright) * level;
            float u = k * invSpan;
            frame[i] = Fx.Lit(_c, BeamColor(u), level);
        }
    }
}
