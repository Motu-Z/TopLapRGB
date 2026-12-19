using System.Drawing;

namespace TopLapRgb.Playground;

/// <summary>托盘位图包：magic "ZWT1" | int32 档数 | 每档 [宽][高][BGRA 像素]（顶行在前，直通 alpha）。</summary>
internal sealed class TrayIconSet
{
    private const uint Magic = 0x3154575A;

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

    /// <summary>按目标边长取最接近的一档，构造单帧 ICO 供 NotifyIcon 使用。</summary>
    public Icon? CreateIcon(int targetSize)
    {
        if (_frames.Count == 0) return null;
        var frame = _frames[0];
        foreach (var candidate in _frames)
        {
            if (Math.Abs(candidate.Size - targetSize) < Math.Abs(frame.Size - targetSize)) frame = candidate;
        }
        byte[] ico = BuildIco(frame.Size, frame.Pixels);
        using var stream = new MemoryStream(ico, writable: false);
        return new Icon(stream, new Size(frame.Size, frame.Size));
    }

    private static byte[] BuildIco(int size, byte[] pixels)
    {
        int xorLength = size * size * 4;
        int maskStride = ((size + 31) / 32) * 4;
        int maskLength = maskStride * size;
        int imageLength = 40 + xorLength + maskLength;
        using var stream = new MemoryStream(6 + 16 + imageLength);
        using var writer = new BinaryWriter(stream);

        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((byte)(size < 256 ? size : 0));
        writer.Write((byte)(size < 256 ? size : 0));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(imageLength);
        writer.Write(6 + 16);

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

        // ICO 的 XOR 位图与 AND 掩码均自底向上存放。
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
}
