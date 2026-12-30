namespace TopLapRgb.Core.Effects;

public sealed class StaticZoneEffect : LightEffect
{
    public const string EffectId = "static-zone";
    public const string GroupColorsParam = "groupColors";

    /// <summary>内置 4 个固定分区规范键名（87/85 键小布局自动隐藏 numpad）。</summary>
    public static readonly string[] BuiltInZoneIds = KeyGroupRules.BuiltInIds;

    /// <summary>自定义分区总数上限（超出应引导改用 custom-paint）。</summary>
    public const int MaxCustomZones = Fx.MaxCustomZones;

    private static readonly ParamDef[] Defs =
    [
        new("palette", "分区调色盘", ParamKind.Palette, Fx.GroupColor, "#ff7a1a,#ffd23f,#38d996,#4aa8ff", 3, Fx.MaxPaletteColors, 1),
        new(GroupColorsParam, "键组配色", ParamKind.GroupColors, Fx.GroupColor, ""),
        S.BgColor(),
    ];

    private readonly RgbColor[] _pal = new RgbColor[Fx.MaxPaletteColors];
    private int _palCount = 4;
    private RgbColor _bg = RgbColor.Transparent;
    private readonly List<(string Id, RgbColor Color)> _groupColors = new();
    private KeyGroupSet? _groups;
    private int[] _groupPick = [];
    private bool _groupPickDirty = true;

    public override string Id => EffectId;
    public override string Name => "区域";
    public override string MinCap => "4zone";
    public override bool IsStatic => true;
    public override bool SupportsKeyColors => false;
    public override IReadOnlyList<ParamDef> Schema => Defs;

    public override void Configure(ParamReader p)
    {
        _palCount = Fx.ParsePalette(p.GetString("palette"), _pal, Fx.ZonePal);
        _bg = p.GetColor("bgColor");
        ParseGroupColors(p.GetString(GroupColorsParam));
    }

    public override void AttachKeyGroups(KeyGroupSet? groups)
    {
        _groups = groups;
        _groupPickDirty = true;
    }

    public override void Render(Span<RgbColor> frame, EffectContext ctx)
    {
        var leds = ctx.Leds;
        int count = Math.Min(frame.Length, leds.Length);
        EnsureGroupPick(count);
        for (int i = 0; i < count; i++)
        {
            int pick = _groupPick[i];
            if (pick >= 0)
            {
                frame[i] = Fx.Compose(_groupColors[pick].Color, _bg);
                continue;
            }
            int z = leds[i].Zone;
            if (z < 0)
            {
                frame[i] = _bg;
                continue;
            }
            int idx = ((z % _palCount) + _palCount) % _palCount;
            frame[i] = Fx.Compose(_pal[idx], _bg);
        }
    }

    private void ParseGroupColors(string? raw)
    {
        _groupColors.Clear();
        if (string.IsNullOrWhiteSpace(raw)) return;
        foreach (string token in raw.Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq <= 0 || eq == token.Length - 1) continue;
            string id = token[..eq].Trim();
            string color = token[(eq + 1)..].Trim();
            if (!KeyGroupRules.IsValidGroupId(id) || !RgbColor.TryFromHex(color, out RgbColor parsed)) continue;
            int existing = _groupColors.FindIndex(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) _groupColors[existing] = (id, parsed);
            else _groupColors.Add((id, parsed));
        }
    }

    private void EnsureGroupPick(int count)
    {
        if (!_groupPickDirty && _groupPick.Length == count) return;
        _groupPick = new int[count];
        Array.Fill(_groupPick, -1);
        if (_groups != null && _groupColors.Count > 0)
        {
            for (int c = 0; c < _groupColors.Count; c++)
            {
                ResolvedKeyGroup? group = _groups.Find(_groupColors[c].Id);
                if (group == null) continue;
                foreach (int index in group.Indices)
                    if ((uint)index < (uint)count && _groupPick[index] < 0) _groupPick[index] = c;
            }
        }
        _groupPickDirty = false;
    }
}
