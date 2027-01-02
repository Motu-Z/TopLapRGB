using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Aula;

/// <summary>
/// WIN 60 SE（61 键 ANSI，65 颗物理 LED）布局灯位 id → PhotonLink 物理矩阵 (row, col)。
/// 由真机只读键位表（cmd=3 sub=1 profile 0）与物理布局核对：5 行 × 14 列；
/// row2 缺 col12，row3 缺 col1/col12，row4 的 col3/col9 缺。
/// 空格键的五颗灯珠拆成独立灯位：SpaceL2/SpaceL1/Space/SpaceR1/SpaceR2 依次对应
/// (4,4)(4,5)(4,6)(4,7)(4,8)，可分别上色；顺序与 layouts/aula-win60se-split.json 一致。
/// 每格内实际 LED 的方向位以设备 getPhysicalLayout 回读为准（真机全部为 DOWN=0x02）。
/// </summary>
public static class AulaKeyMap
{
    private static readonly (string Id, int Row, int Column)[] Entries =
    [
        ("Esc", 0, 0), ("D1", 0, 1), ("D2", 0, 2), ("D3", 0, 3), ("D4", 0, 4), ("D5", 0, 5), ("D6", 0, 6),
        ("D7", 0, 7), ("D8", 0, 8), ("D9", 0, 9), ("D0", 0, 10), ("Minus", 0, 11), ("Equal", 0, 12),
        ("Backspace", 0, 13),
        ("Tab", 1, 0), ("Q", 1, 1), ("W", 1, 2), ("E", 1, 3), ("R", 1, 4), ("T", 1, 5), ("Y", 1, 6),
        ("U", 1, 7), ("I", 1, 8), ("O", 1, 9), ("P", 1, 10), ("BracketL", 1, 11), ("BracketR", 1, 12),
        ("Backslash", 1, 13),
        ("CapsLock", 2, 0), ("A", 2, 1), ("S", 2, 2), ("D", 2, 3), ("F", 2, 4), ("G", 2, 5), ("H", 2, 6),
        ("J", 2, 7), ("K", 2, 8), ("L", 2, 9), ("Semicolon", 2, 10), ("Quote", 2, 11), ("Enter", 2, 13),
        ("ShiftL", 3, 0), ("Z", 3, 2), ("X", 3, 3), ("C", 3, 4), ("V", 3, 5), ("B", 3, 6), ("N", 3, 7),
        ("M", 3, 8), ("Comma", 3, 9), ("Period", 3, 10), ("Slash", 3, 11), ("ShiftR", 3, 13),
        ("CtrlL", 4, 0), ("WinL", 4, 1), ("AltL", 4, 2), ("AltR", 4, 10), ("Menu", 4, 11),
        ("CtrlR", 4, 12), ("Fn", 4, 13),
        ("SpaceL2", 4, 4), ("SpaceL1", 4, 5), ("Space", 4, 6), ("SpaceR1", 4, 7), ("SpaceR2", 4, 8),
    ];

    public const int Rows = 5;
    public const int Columns = 14;

    private static readonly Dictionary<string, (int Row, int Column)> CellsById =
        Entries.ToDictionary(e => e.Id, e => (e.Row, e.Column), StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> KeyIds { get; } = Entries.Select(e => e.Id).ToArray();

    /// <summary>返回键位对应的主矩阵格。</summary>
    public static bool TryGetCell(string? keyId, out int row, out int column)
    {
        row = -1;
        column = -1;
        if (string.IsNullOrWhiteSpace(keyId)) return false;
        if (!CellsById.TryGetValue(keyId.Trim(), out var primary)) return false;
        row = primary.Row;
        column = primary.Column;
        return true;
    }

    /// <summary>返回键位对应的全部物理矩阵格；拆分空格后每个灯位对应一个矩阵格。</summary>
    public static bool TryGetCells(string? keyId, out (int Row, int Column)[] cells)
    {
        cells = [];
        if (!TryGetCell(keyId, out int row, out int column)) return false;
        cells = [(row, column)];
        return true;
    }

    /// <summary>按布局 LED 顺序返回各自对应的主物理矩阵格；未映射的键返回 (-1,-1)。</summary>
    public static (int Row, int Column)[] ForLayout(KeyboardLayout layout)
    {
        var map = new (int Row, int Column)[layout.Leds.Length];
        for (int i = 0; i < map.Length; i++)
            map[i] = TryGetCell(layout.Leds[i].Id, out int row, out int column) ? (row, column) : (-1, -1);
        return map;
    }
}
