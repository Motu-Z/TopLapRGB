using System.Numerics;

namespace TopLapRgb.Core;

public sealed class KeyMask
{
    private readonly ulong[] _bits;

    public int LedCount { get; }

    public KeyMask(int ledCount)
    {
        LedCount = ledCount;
        _bits = new ulong[(ledCount + 63) / 64];
    }

    public bool Contains(int index) => (uint)index < (uint)LedCount && (_bits[index >> 6] & (1UL << (index & 63))) != 0;

    public void Set(int index, bool value)
    {
        if ((uint)index >= (uint)LedCount) return;
        ulong bit = 1UL << (index & 63);
        if (value) _bits[index >> 6] |= bit;
        else _bits[index >> 6] &= ~bit;
    }

    public void SetAll(bool value)
    {
        Array.Fill(_bits, value ? ulong.MaxValue : 0UL);
        if (value && (LedCount & 63) != 0) _bits[^1] = (1UL << (LedCount & 63)) - 1;
    }

    public int SelectedCount
    {
        get
        {
            int n = 0;
            foreach (ulong w in _bits) n += BitOperations.PopCount(w);
            return n;
        }
    }

    public static KeyMask FromIndices(int ledCount, IEnumerable<int>? indices)
    {
        var mask = new KeyMask(ledCount);
        if (indices == null)
        {
            mask.SetAll(true);
            return mask;
        }
        foreach (int i in indices)
            if ((uint)i < (uint)ledCount)
                mask.Set(i, true);
        return mask;
    }
}
