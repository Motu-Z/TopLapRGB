using System.Globalization;
using System.Text.Json;

namespace TopLapRgb.Core;

/// <summary>按 (vid, pid, usage_page) 与 DMI/BIOS 条件从 devices/*.json 选布局 profile。</summary>
public static class DeviceLayoutMap
{
    private const int ExactBoardBase = 1_000_000;
    private const int WildcardBoardBase = 500_000;
    private const int BiosPrefixBase = 100_000;

    public static string? ResolveProfile(string? devicesJson, string? dmiBoard, Func<string, bool>? layoutExists = null) =>
        ResolveProfile(devicesJson, null, null, null, dmiBoard, null, layoutExists);

    public static string? ResolveProfile(IReadOnlyList<string> devicesJsons, string? dmiBoard, Func<string, bool>? layoutExists = null) =>
        ResolveProfile(devicesJsons, null, null, null, dmiBoard, null, layoutExists);

    public static string? ResolveProfile(
        string? devicesJson,
        ushort? vid,
        ushort? pid,
        ushort? usagePage,
        string? dmiBoard,
        string? biosVersion = null,
        Func<string, bool>? layoutExists = null,
        int? interfaceNumber = null) =>
        ResolveProfile(string.IsNullOrWhiteSpace(devicesJson) ? Array.Empty<string>() : [devicesJson],
            vid, pid, usagePage, dmiBoard, biosVersion, layoutExists, interfaceNumber);

    /// <summary>合并 devices/*.json 多个文件解析，取优先级最高的 profile。</summary>
    public static string? ResolveProfile(
        IReadOnlyList<string> devicesJsons,
        ushort? vid,
        ushort? pid,
        ushort? usagePage,
        string? dmiBoard,
        string? biosVersion = null,
        Func<string, bool>? layoutExists = null,
        int? interfaceNumber = null)
    {
        if (devicesJsons == null || devicesJsons.Count == 0) return null;
        // 仅按 DMI 解析时（未提供设备标识），无主板/BIOS 约束的条目只属于按设备标识匹配的外接设备，不得作为全局兜底。
        bool hasDeviceIdentity = vid.HasValue || pid.HasValue || usagePage.HasValue;
        string? bestProfile = null;
        int bestScore = -1;
        foreach (string? devicesJson in devicesJsons)
        {
            if (string.IsNullOrWhiteSpace(devicesJson)) continue;
            try
            {
                using var document = JsonDocument.Parse(devicesJson);
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("devices", out var devices)
                    || devices.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var entry in devices.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    if (vid is ushort v && !HexEquals(ReadString(entry, "vid"), v)) continue;
                    if (pid is ushort p && !HexEquals(ReadString(entry, "pid"), p)) continue;
                    if (usagePage is ushort page && !HexEquals(ReadString(entry, "usage_page"), page)) continue;
                    if (interfaceNumber is int iface
                        && entry.TryGetProperty("interface_number", out var ifaceProp))
                    {
                        if (ifaceProp.ValueKind != JsonValueKind.Number || !ifaceProp.TryGetInt32(out int entryInterface))
                            continue;
                        if (entryInterface != iface) continue;
                    }
                    int score = MatchPriority(entry, dmiBoard, biosVersion);
                    if (score < 0 || score <= bestScore) continue;
                    if (!hasDeviceIdentity && score == 0) continue;
                    string? profile = ReadString(entry, "profile");
                    if (string.IsNullOrEmpty(profile)) continue;
                    profile = Path.GetFileName(profile);
                    if (layoutExists != null && !layoutExists(profile)) continue;
                    bestScore = score;
                    bestProfile = profile;
                }
            }
            catch (JsonException)
            {
                continue;
            }
        }
        return bestProfile;
    }

    public static int MatchPriority(JsonElement entry, string? probeBoard, string? probeBios)
    {
        if (entry.ValueKind != JsonValueKind.Object) return -1;
        string? single = ReadString(entry, "dmi_board");
        List<string>? boards = ReadStringList(entry, "dmi_boards");
        List<string>? bios = ReadStringList(entry, "bios_prefixes");
        return MatchPriority(single, boards, bios, probeBoard, probeBios);
    }

    /// <summary>返回匹配优先级；-1 表示不匹配。精确主板 &gt; 字面量更长的通配主板 &gt; BIOS 前缀 &gt; 默认 profile。</summary>
    public static int MatchPriority(
        string? dmiBoard,
        IReadOnlyList<string>? dmiBoards,
        IReadOnlyList<string>? biosPrefixes,
        string? probeBoard,
        string? probeBios)
    {
        string? board = string.IsNullOrWhiteSpace(probeBoard) ? null : probeBoard.Trim();
        bool hasBoardConstraint = false;
        bool boardMatched = false;
        bool exactBoard = false;
        int boardSpecificity = 0;

        if (!string.IsNullOrWhiteSpace(dmiBoard))
        {
            hasBoardConstraint = true;
            string single = dmiBoard.Trim();
            if (board != null && string.Equals(single, board, StringComparison.OrdinalIgnoreCase))
            {
                boardMatched = true;
                exactBoard = true;
                boardSpecificity = single.Length;
            }
        }
        if (dmiBoards != null)
        {
            for (int i = 0; i < dmiBoards.Count; i++)
            {
                string? raw = dmiBoards[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string pattern = raw.Trim();
                hasBoardConstraint = true;
                if (board == null) continue;
                if (IsExactPattern(pattern))
                {
                    if (!string.Equals(pattern, board, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!exactBoard || pattern.Length > boardSpecificity)
                    {
                        exactBoard = true;
                        boardMatched = true;
                        boardSpecificity = pattern.Length;
                    }
                }
                else if (WildcardMatch(pattern, board))
                {
                    int literals = CountLiteralChars(pattern);
                    if (!exactBoard && (!boardMatched || literals > boardSpecificity))
                    {
                        boardMatched = true;
                        boardSpecificity = literals;
                    }
                }
            }
        }
        if (hasBoardConstraint && !boardMatched) return -1;

        bool hasBiosConstraint = false;
        bool biosMatched = false;
        int biosLength = 0;
        if (biosPrefixes != null)
        {
            string? bios = string.IsNullOrWhiteSpace(probeBios) ? null : probeBios.Trim();
            for (int i = 0; i < biosPrefixes.Count; i++)
            {
                string? raw = biosPrefixes[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string prefix = raw.Trim();
                hasBiosConstraint = true;
                if (bios != null && bios.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    biosMatched = true;
                    if (prefix.Length > biosLength) biosLength = prefix.Length;
                }
            }
        }
        if (hasBiosConstraint && !biosMatched) return -1;

        if (exactBoard) return ExactBoardBase + boardSpecificity;
        if (boardMatched) return WildcardBoardBase + boardSpecificity;
        if (hasBiosConstraint) return BiosPrefixBase + biosLength;
        return 0;
    }

    /// <summary>零分配通配符匹配：仅支持 '*'，忽略大小写。</summary>
    public static bool WildcardMatch(string? pattern, string? text)
    {
        if (pattern == null || text == null) return false;
        int p = 0, t = 0, star = -1, match = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                match = t;
            }
            else if (p < pattern.Length && CharEqualsIgnoreCase(pattern[p], text[t]))
            {
                p++;
                t++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++match;
            }
            else
            {
                return false;
            }
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    private static bool IsExactPattern(string pattern)
    {
        for (int i = 0; i < pattern.Length; i++)
            if (pattern[i] == '*') return false;
        return true;
    }

    private static int CountLiteralChars(string pattern)
    {
        int count = 0;
        for (int i = 0; i < pattern.Length; i++)
            if (pattern[i] != '*') count++;
        return count;
    }

    private static bool CharEqualsIgnoreCase(char a, char b)
    {
        if (a == b) return true;
        return char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
    }

    private static string? ReadString(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        string? text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static List<string>? ReadStringList(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return null;
        List<string>? list = null;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            string? value = item.GetString()?.Trim();
            if (string.IsNullOrEmpty(value)) continue;
            list ??= new List<string>();
            list.Add(value);
        }
        return list;
    }

    private static bool HexEquals(string? text, ushort value)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        ReadOnlySpan<char> span = text.AsSpan().Trim();
        if (span.Length > 2 && span[0] == '0' && (span[1] == 'x' || span[1] == 'X')) span = span[2..];
        return ushort.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort parsed) && parsed == value;
    }
}
