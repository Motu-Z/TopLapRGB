using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TopLapRgb.App;

/// <summary>托盘位图包：magic "ZWT1" | int32 档数 | 每档 [宽][高][BGRA 像素]（顶行在前，直通 alpha）。</summary>
internal sealed class TrayIconSet
{
    private const uint Magic = 0x3154575A;
    private const uint IconResourceVersion = 0x00030000;
    private const uint LrDefaultColor = 0x00000000;

    private readonly List<(int Size, byte[] Pixels)> _frames = new();

    public static TrayIconSet Load(string resourceName)
    {
        var set = new TrayIconSet();
        using Stream? stream = typeof(TrayIconSet).Assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return set;
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != Magic) return set;
        int count = reader.ReadInt32();
        if (count is < 0 or > 64) return set;
        for (int i = 0; i < count; i++)
        {
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            if (width is < 1 or > 256 || height != width) return set;
            set._frames.Add((width, reader.ReadBytes(width * height * 4)));
        }
        return set;
    }

    public bool IsEmpty => _frames.Count == 0;

    /// <summary>
    /// 按目标边长取最接近的一档，通过 Win32 CreateIconFromResourceEx 创建原生 HICON。
    /// 调用方负责在不再使用时调用 <see cref="DestroyIconSafe"/> 释放非零句柄。
    /// </summary>
    public IntPtr CreateIcon(int targetSize)
    {
        if (_frames.Count == 0) return IntPtr.Zero;
        var frame = _frames[0];
        foreach (var candidate in _frames)
        {
            if (Math.Abs(candidate.Size - targetSize) < Math.Abs(frame.Size - targetSize)) frame = candidate;
        }
        byte[] dib = BuildDibResource(frame.Size, frame.Pixels);
        return CreateIconFromResourceEx(dib, (uint)dib.Length, fIcon: true, IconResourceVersion,
            frame.Size, frame.Size, LrDefaultColor);
    }

    /// <summary>
    /// 解析内存中的 ICO 文件字节（兼容 DIB 与 PNG 帧），选取最接近 targetSize 的帧并创建原生 HICON。
    /// 调用方负责在不再使用时调用 <see cref="DestroyIconSafe"/> 释放非零句柄。
    /// </summary>
    public static IntPtr CreateIconFromIcoBytes(ReadOnlySpan<byte> icoBytes, int targetSize)
    {
        if (icoBytes.Length < 6) return IntPtr.Zero;
        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes[..2]);
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(2, 2));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(4, 2));
        if (reserved != 0 || type != 1 || count == 0) return IntPtr.Zero;
        if (icoBytes.Length < 6 + count * 16) return IntPtr.Zero;

        int bestIndex = -1;
        int bestDelta = int.MaxValue;
        int bestSize = targetSize;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + i * 16;
            int w = icoBytes[entry] == 0 ? 256 : icoBytes[entry];
            int h = icoBytes[entry + 1] == 0 ? 256 : icoBytes[entry + 1];
            int size = Math.Max(w, h);
            int delta = Math.Abs(size - targetSize);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                bestIndex = i;
                bestSize = size;
            }
        }
        if (bestIndex < 0) return IntPtr.Zero;

        int bestEntry = 6 + bestIndex * 16;
        uint bytesInRes = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(bestEntry + 8, 4));
        uint imageOffset = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(bestEntry + 12, 4));
        if (bytesInRes == 0 || imageOffset > (uint)icoBytes.Length || bytesInRes > (uint)icoBytes.Length - imageOffset)
            return IntPtr.Zero;

        byte[] frameBytes = icoBytes.Slice((int)imageOffset, (int)bytesInRes).ToArray();
        int desired = Math.Clamp(targetSize > 0 ? targetSize : bestSize, 16, 256);
        return CreateIconFromResourceEx(frameBytes, (uint)frameBytes.Length, fIcon: true, IconResourceVersion,
            desired, desired, LrDefaultColor);
    }

    public static void DestroyIconSafe(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
    }

    private static byte[] BuildDibResource(int size, byte[] pixels)
    {
        int xorLength = size * size * 4;
        int maskStride = ((size + 31) / 32) * 4;
        int maskLength = maskStride * size;
        int imageLength = 40 + xorLength + maskLength;
        using var stream = new MemoryStream(imageLength);
        using var writer = new BinaryWriter(stream);

        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0u);
        writer.Write((uint)(xorLength + maskLength));
        writer.Write(0);
        writer.Write(0);
        writer.Write(0u);
        writer.Write(0u);

        // ICO/DIB 的 XOR 位图与 AND 掩码均自底向上存放。
        for (int y = size - 1; y >= 0; y--)
            writer.Write(pixels, y * size * 4, size * 4);

        var mask = new byte[maskLength];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (pixels[(y * size + x) * 4 + 3] == 0)
                    mask[(size - 1 - y) * maskStride + x / 8] |= (byte)(0x80 >> (x % 8));
            }
        }
        writer.Write(mask);
        writer.Flush();
        return stream.ToArray();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(
        byte[] presbits,
        uint dwResSize,
        [MarshalAs(UnmanagedType.Bool)] bool fIcon,
        uint dwVer,
        int cxDesired,
        int cyDesired,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
