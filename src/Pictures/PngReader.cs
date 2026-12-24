using System.Buffers.Binary;
using System.IO.Compression;

namespace Ohno.Pictures;

internal static class PngReader
{
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];
    public static bool Matches(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    private const uint IHDR = 0x49484452, PLTE = 0x504C5445, tRNS = 0x74524E53, IDAT = 0x49444154, IEND = 0x49454E44;

    public static Picture Read(byte[] data)
    {
        int width = 0, height = 0, depth = 0, type = -1, at = 8;
        bool interlaced = false, dataSeen = false;
        byte[]? palette = null, transparency = null;
        var parts = new List<ArraySegment<byte>>();
        while (data.Length - at >= 8)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)), name = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 4));
            at += 8;
            int length = (int)Math.Min(size, (uint)(data.Length - at));
            if (type < 0 && name != IHDR) throw new BadPictureException("PNG: header missing");
            dataSeen |= name == IDAT;
            // As in Windows, a data chunk that was cut off is left out unless it is the first.
            if (name == IDAT && (length == size || parts.Count == 0)) parts.Add(new(data, at, length));
            if (length < size || name == IEND) break;
            var body = data.AsSpan(at, length);
            if (name == IHDR)
            {
                if (type >= 0 || length != 13) throw new BadPictureException("PNG: bad header");
                uint w = BinaryPrimitives.ReadUInt32BigEndian(body), h = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                PictureReader.CheckSize(w, h);
                (width, height, depth, type, interlaced) = ((int)w, (int)h, body[8], body[9], body[12] == 1);
                bool known = type switch
                {
                    0 => depth is 1 or 2 or 4 or 8 or 16,
                    3 => depth is 1 or 2 or 4 or 8,
                    2 or 4 or 6 => depth is 8 or 16,
                    _ => false,
                };
                if (!known || body[10] != 0 || body[11] != 0 || body[12] > 1) throw new BadPictureException("PNG: unknown format");
            }
            else if (name == PLTE && palette == null)
            {
                if (body.Length is 0 or > 768 || body.Length % 3 != 0) throw new BadPictureException("PNG: bad palette");
                palette = body.ToArray();
            }
            else if (name == tRNS && parts.Count == 0) transparency = body.ToArray();
            at += length;
            if (data.Length - at < 4) break;
            at += 4; // checksum, not tested: damage can only change colours
        }
        if (!dataSeen) throw new BadPictureException("PNG: no picture data");
        if (type == 3 && palette == null) throw new BadPictureException("PNG: palette missing");

        var rgba = new byte[width * height * 4];
        var writer = new RowWriter(width, depth, type, palette, transparency, rgba);
        if (type is 0 or 2 or 3) writer.Prepare();
        int bits = Channels(type) * depth, step = Math.Max(1, bits / 8);
        using var inflate = new ZLibStream(new PartStream(parts), CompressionMode.Decompress);
        if (interlaced)
            foreach (var (x, y, dx, dy) in new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) })
            {
                if (!Pass(x, y, dx, dy)) break;
            }
        else Pass(0, 0, 1, 1);
        return new(width, height, rgba);

        bool Pass(int x0, int y0, int dx, int dy)
        {
            int columns = (width - x0 + dx - 1) / dx, rows = (height - y0 + dy - 1) / dy;
            if (columns <= 0 || rows <= 0) return true;
            int bytes = (int)(((long)columns * bits + 7) / 8);
            var line = new byte[bytes + 1];
            var above = new byte[bytes + 1];
            for (int r = 0; r < rows; r++)
            {
                // Never unpacks more than the stated size needs. A cut or damaged file keeps the rows read so far.
                if (!TryFill(inflate, line)) return false;
                Unfilter(line[0], line.AsSpan(1), above.AsSpan(1), step);
                writer.Write(line.AsSpan(1), y0 + r * dy, x0, dx, columns);
                (line, above) = (above, line);
            }
            return true;
        }
    }

    private static bool TryFill(Stream stream, byte[] line)
    {
        try { return stream.ReadAtLeast(line, line.Length, throwOnEndOfStream: false) == line.Length; }
        catch (InvalidDataException) { return false; }
    }

    private static int Channels(int type) => type switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };

    private static void Unfilter(int filter, Span<byte> line, ReadOnlySpan<byte> above, int step)
    {
        above = above[..line.Length];
        switch (filter)
        {
            case 0: return;
            case 1:
                for (int i = step; i < line.Length; i++) line[i] += line[i - step];
                return;
            case 2:
                for (int i = 0; i < line.Length; i++) line[i] += above[i];
                return;
            case 3:
                for (int i = 0; i < step && i < line.Length; i++) line[i] += (byte)(above[i] >> 1);
                for (int i = step; i < line.Length; i++) line[i] += (byte)((line[i - step] + above[i]) >> 1);
                return;
            case 4:
                // One channel at a time keeps the neighbours in local variables.
                for (int c = 0; c < step && c < line.Length; c++)
                {
                    int left = line[c] = (byte)(line[c] + above[c]), corner = above[c];
                    for (int i = c + step; i < line.Length; i += step)
                    {
                        int up = above[i], toUp = left - corner, toLeft = up - corner, both = Math.Abs(toUp + toLeft);
                        toUp = Math.Abs(toUp);
                        toLeft = Math.Abs(toLeft);
                        int guess = toLeft <= toUp && toLeft <= both ? left : toUp <= both ? up : corner;
                        left = line[i] = (byte)(line[i] + guess);
                        corner = up;
                    }
                }
                return;
            default: throw new BadPictureException("PNG: unknown row filter");
        }
    }

    private sealed class RowWriter
    {
        private readonly int width, depth, type, keyR = -1, keyG, keyB;
        private readonly byte[] rgba, table = new byte[256 * 4];

        public RowWriter(int width, int depth, int type, byte[]? palette, byte[]? transparency, byte[] rgba)
        {
            (this.width, this.depth, this.type, this.rgba) = (width, depth, type, rgba);
            for (int i = 0; i < 256; i++) table[i * 4 + 3] = 255;
            if (type == 3)
            {
                for (int i = 0; i < palette!.Length / 3; i++) palette.AsSpan(i * 3, 3).CopyTo(table.AsSpan(i * 4));
                for (int i = 0; i < Math.Min(256, transparency?.Length ?? 0); i++) table[i * 4 + 3] = transparency![i];
                return;
            }
            if (type == 0 && depth <= 8)
                for (int i = 0, top = (1 << depth) - 1; i <= top; i++) table.AsSpan(i * 4, 3).Fill((byte)(i * 255 / top));
            if (type == 0 && transparency?.Length >= 2)
            {
                keyR = BinaryPrimitives.ReadUInt16BigEndian(transparency);
                if (depth <= 8 && keyR < 1 << depth) table.AsSpan(keyR * 4, 4).Clear(); // blank, not just transparent, as Windows does
            }
            if (type == 2 && transparency?.Length >= 6)
            {
                keyR = BinaryPrimitives.ReadUInt16BigEndian(transparency);
                keyG = BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2));
                keyB = BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4));
            }
        }

        // What stays visible where a cut file has no rows: the first palette colour, or black. With an alpha channel: nothing.
        public void Prepare()
        {
            uint fill = type == 3 ? BinaryPrimitives.ReadUInt32LittleEndian(table) : 0xFF000000;
            for (int i = 0; i < rgba.Length; i += 4) BinaryPrimitives.WriteUInt32LittleEndian(rgba.AsSpan(i, 4), fill);
        }

        public void Write(ReadOnlySpan<byte> line, int y, int x, int dx, int columns)
        {
            var target = rgba.AsSpan((y * width + x) * 4);
            int step = dx * 4, o = 0;
            if (type == 6 && depth == 8 && dx == 1) { line[..(columns * 4)].CopyTo(target); return; }
            if (type is 0 or 3 && depth <= 8)
            {
                int mask = (1 << depth) - 1;
                for (int i = 0; i < columns; i++, o += step)
                {
                    int value = depth == 8 ? line[i] : (line[i * depth >> 3] >> (8 - depth - (i * depth & 7))) & mask;
                    table.AsSpan(value * 4, 4).CopyTo(target[o..]);
                }
                return;
            }
            int wide = depth / 8, channels = Channels(type), size = channels * wide;
            for (int i = 0, s = 0; i < columns; i++, s += size, o += step)
            {
                var p = target.Slice(o, 4);
                var v = line.Slice(s, size);
                // 16-bit values keep their high byte, except plain grey, which Windows rounds.
                if (channels >= 3) { p[0] = v[0]; p[1] = v[wide]; p[2] = v[2 * wide]; } else p[0] = p[1] = p[2] = type == 0 && keyR < 0 ? (byte)((Full(v, 0, 2) * 255 + 32767) / 65535) : v[0];
                p[3] = channels switch { 2 => v[wide], 4 => v[3 * wide], _ => 255 };
                if (keyR < 0) continue;
                if (type == 0 ? Full(v, 0, wide) == keyR : type == 2 && Full(v, 0, wide) == keyR && Full(v, wide, wide) == keyG && Full(v, 2 * wide, wide) == keyB) p[3] = 0;
            }
        }

        private static int Full(ReadOnlySpan<byte> v, int at, int wide) => wide == 1 ? v[at] : v[at] << 8 | v[at + 1];
    }

    // The picture data chunks joined end to end.
    private sealed class PartStream(List<ArraySegment<byte>> parts) : Stream
    {
        private int part, at;

        public override int Read(Span<byte> buffer)
        {
            while (part < parts.Count)
            {
                var rest = parts[part].AsSpan(at);
                if (rest.Length == 0) { part++; at = 0; continue; }
                int n = Math.Min(rest.Length, buffer.Length);
                rest[..n].CopyTo(buffer);
                at += n;
                return n;
            }
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
