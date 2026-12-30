namespace TopLapRgb.Core;

/// <summary>命名键组：成员保存语义按键 id，可跨布局复用。</summary>
public sealed class KeyGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> KeyIds { get; set; } = new();
}

/// <summary>键组边界校验与 ID/名称规范化。</summary>
public static class KeyGroupRules
{
    public const int MaxGroups = 32;

    /// <summary>内置键组规范 ID，与布局 zone 顺序一致。</summary>
    public static readonly string[] BuiltInIds = ["main", "function", "arrows", "numpad"];

    public static bool IsBuiltInId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        foreach (string builtIn in BuiltInIds)
            if (string.Equals(builtIn, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsValidCustomId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) return false;
        foreach (char ch in id)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) return false;
        }
        return !IsBuiltInId(id);
    }

    public static bool IsValidGroupId(string? id) => IsBuiltInId(id) || IsValidCustomId(id);

    /// <summary>丢弃空名称/空键组，按键 id 去重，重名追加序号，非法或冲突 ID 重新生成。</summary>
    public static List<KeyGroup> Normalize(IEnumerable<KeyGroup>? groups)
    {
        var result = new List<KeyGroup>();
        if (groups == null) return result;
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyGroup? source in groups)
        {
            if (source == null || result.Count >= MaxGroups) continue;
            string name = (source.Name ?? "").Trim();
            if (name.Length == 0) continue;
            var keyIds = new List<string>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? raw in source.KeyIds ?? [])
            {
                string keyId = (raw ?? "").Trim();
                if (keyId.Length == 0 || !seenKeys.Add(keyId)) continue;
                keyIds.Add(keyId);
            }
            if (keyIds.Count == 0) continue;
            string id = (source.Id ?? "").Trim();
            if (!IsValidCustomId(id) || !usedIds.Add(id))
            {
                id = NextGeneratedId(usedIds);
                usedIds.Add(id);
            }
            if (!usedNames.Add(name))
            {
                string baseName = name;
                for (int n = 2; ; n++)
                {
                    string candidate = $"{baseName} ({n})";
                    if (usedNames.Add(candidate))
                    {
                        name = candidate;
                        break;
                    }
                }
            }
            result.Add(new KeyGroup { Id = id, Name = name, KeyIds = keyIds });
        }
        return result;
    }

    public static List<KeyGroup> Clone(IEnumerable<KeyGroup>? groups)
    {
        var result = new List<KeyGroup>();
        if (groups == null) return result;
        foreach (KeyGroup? group in groups)
        {
            if (group == null) continue;
            result.Add(new KeyGroup
            {
                Id = group.Id ?? "",
                Name = group.Name ?? "",
                KeyIds = group.KeyIds == null ? new List<string>() : new List<string>(group.KeyIds),
            });
        }
        return result;
    }

    private static string NextGeneratedId(HashSet<string> usedIds)
    {
        for (int n = 1; ; n++)
        {
            string id = $"kg-{n}";
            if (!usedIds.Contains(id) && !IsBuiltInId(id)) return id;
        }
    }
}

/// <summary>键组在当前布局上解析后的成员索引与位图。</summary>
public sealed class ResolvedKeyGroup
{
    public ResolvedKeyGroup(string id, string name, bool isBuiltIn, int[] indices, int ledCount)
    {
        Id = id;
        Name = name;
        IsBuiltIn = isBuiltIn;
        Indices = indices;
        Mask = new KeyMask(ledCount);
        foreach (int index in indices) Mask.Set(index, true);
    }

    public string Id { get; }
    public string Name { get; }
    public bool IsBuiltIn { get; }
    public int[] Indices { get; }
    public KeyMask Mask { get; }
    public int Count => Indices.Length;
}

/// <summary>按键组解析结果（内置分区键组 + 全局自定义键组），供特效与运行时复用。</summary>
public sealed class KeyGroupSet
{
    private readonly Dictionary<string, ResolvedKeyGroup> _byId;

    public static readonly KeyGroupSet Empty = new([]);

    private KeyGroupSet(List<ResolvedKeyGroup> groups)
    {
        Groups = groups;
        _byId = new Dictionary<string, ResolvedKeyGroup>(groups.Count, StringComparer.OrdinalIgnoreCase);
        foreach (ResolvedKeyGroup group in groups) _byId[group.Id] = group;
    }

    public IReadOnlyList<ResolvedKeyGroup> Groups { get; }

    public bool TryGet(string? id, out ResolvedKeyGroup group)
    {
        if (!string.IsNullOrWhiteSpace(id)) return _byId.TryGetValue(id.Trim(), out group!);
        group = null!;
        return false;
    }

    public ResolvedKeyGroup? Find(string? id) => TryGet(id, out ResolvedKeyGroup group) ? group : null;

    /// <summary>按当前布局 zone 衍生内置键组，再按语义按键 id 解析自定义键组；缺失键静默忽略。</summary>
    public static KeyGroupSet Resolve(KeyboardLayout? layout, IEnumerable<KeyGroup>? custom)
    {
        int ledCount = layout?.Leds.Length ?? 0;
        var groups = new List<ResolvedKeyGroup>();
        if (layout != null && ledCount > 0)
        {
            for (int zone = 0; zone < KeyGroupRules.BuiltInIds.Length; zone++)
            {
                var indices = new List<int>();
                for (int i = 0; i < ledCount; i++)
                    if (layout.Leds[i].Zone == zone) indices.Add(i);
                if (indices.Count == 0) continue;
                groups.Add(new ResolvedKeyGroup(KeyGroupRules.BuiltInIds[zone], KeyGroupRules.BuiltInIds[zone], true, indices.ToArray(), ledCount));
            }
        }

        List<KeyGroup> normalized = KeyGroupRules.Normalize(custom);
        if (normalized.Count > 0)
        {
            var idToIndex = new Dictionary<string, int>(ledCount, StringComparer.OrdinalIgnoreCase);
            if (layout != null)
            {
                for (int i = 0; i < ledCount; i++)
                {
                    string? keyId = layout.Leds[i].Id?.Trim();
                    if (!string.IsNullOrEmpty(keyId)) idToIndex.TryAdd(keyId, i);
                }
            }
            foreach (KeyGroup group in normalized)
            {
                var indices = new List<int>();
                foreach (string keyId in group.KeyIds)
                    if (idToIndex.TryGetValue(keyId, out int index) && !indices.Contains(index)) indices.Add(index);
                indices.Sort();
                groups.Add(new ResolvedKeyGroup(group.Id, group.Name, false, indices.ToArray(), ledCount));
            }
        }
        return groups.Count == 0 ? Empty : new KeyGroupSet(groups);
    }
}
