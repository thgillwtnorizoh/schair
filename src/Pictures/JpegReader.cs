namespace Ohno.Pictures;

// Baseline, extended and progressive Huffman JPEG with 8-bit samples; grey, YCbCr, RGB and CMYK.
internal static class JpegReader
{
    public static bool Matches(ReadOnlySpan<byte> data) => data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;
    public static Picture Read(byte[] data) => new Decoder(data).Run();

    // A tiny file can ask for endless passes over a huge picture; real progressive files use about ten.
    private const int maxScans = 64;

    private static readonly byte[] zigzag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    private sealed class Part
    {
        public int Id, H, V, Quant, Width, Height, Columns, Rows, Stride, Dc;
        public short[] Values = [];
        public int[]? Table;
        public byte[] Samples = [];
        public Huffman? DcCode, AcCode;
    }

    private sealed class Huffman
    {
        // Codes of up to 9 bits come from one lookup (length << 8 | symbol); longer ones are found by length.
        public readonly ushort[] Fast = new ushort[512];
        public readonly int[] Top = new int[17], Shift = new int[17];
        public readonly byte[] Symbols;

        public Huffman(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> symbols)
        {
            Symbols = symbols.ToArray();
            int code = 0, k = 0;
            for (int length = 1; length <= 16; length++)
            {
                Shift[length] = k - code;
                for (int i = 0; i < counts[length - 1]; i++, k++, code++)
                {
                    if (code >= 1 << length) throw new BadPictureException("JPEG: bad code table");
                    if (length <= 9) Fast.AsSpan(code << (9 - length), 1 << (9 - length)).Fill((ushort)(length << 8 | Symbols[k]));
                }
                Top[length] = counts[length - 1] == 0 ? -1 : code - 1;
                code <<= 1;
            }
        }
    }

    private sealed class Decoder(byte[] data)
    {
        private int at = 2, width, height, mostH, mostV, restart, adobe = -1, scans, mcuColumns, mcuRows;
        private bool progressive, jfif;
        private Part[] parts = [];
        private readonly int[]?[] quant = new int[]?[4];
        private readonly Huffman?[] dcCodes = new Huffman?[4], acCodes = new Huffman?[4];

        public Picture Run()
        {
            while (true)
            {
                int marker = NextMarker();
                if (marker is 0xD9 or -1) break;
                if (marker is 0x01 or (>= 0xD0 and <= 0xD8)) continue;
                if (data.Length - at < 2) break;
                int size = data[at] << 8 | data[at + 1];
                if (size < 2) throw new BadPictureException("JPEG: bad block size");
                if (size > data.Length - at) break;
                var body = data.AsSpan(at + 2, size - 2);
                at += size;
                switch (marker)
                {
                    case 0xDB: Quantisation(body); break;
                    case 0xC4: Codes(body); break;
                    case 0xC0 or 0xC1 or 0xC2: Frame(body, marker == 0xC2); break;
                    case 0xC3 or 0xC5 or 0xC6 or 0xC7 or (>= 0xC9 and <= 0xCF): throw new BadPictureException("JPEG: unsupported kind");
                    case 0xDD: if (body.Length >= 2) restart = body[0] << 8 | body[1]; break;
                    case 0xE0: jfif |= body.StartsWith("JFIF\0"u8); break;
                    case 0xEE: if (body.Length >= 12 && body.StartsWith("Adobe"u8)) adobe = body[11]; break;
                    case 0xDA: Scan(body); break;
                }
            }
            if (scans == 0) throw new BadPictureException("JPEG: no picture data");
            foreach (var p in parts) Samples(p);
            return new(width, height, Colours());
        }

        private int NextMarker()
        {
            while (at + 1 < data.Length)
            {
                if (data[at] != 0xFF) { at++; continue; }
                while (at + 1 < data.Length && data[at + 1] == 0xFF) at++;
                if (at + 1 >= data.Length) break;
                int marker = data[at + 1];
                at += 2;
                if (marker != 0) return marker;
            }
            return -1;
        }

        private void Quantisation(ReadOnlySpan<byte> body)
        {
            while (body.Length > 0)
            {
                int wide = body[0] >> 4, id = body[0] & 15;
                if (wide > 1 || id > 3) throw new BadPictureException("JPEG: bad quantisation table");
                var table = new int[64];
                for (int i = 0; i < 64; i++) table[zigzag[i]] = wide == 0 ? body[1 + i] : body[1 + 2 * i] << 8 | body[2 + 2 * i];
                quant[id] = table;
                body = body[(1 + 64 * (wide + 1))..];
            }
        }

        private void Codes(ReadOnlySpan<byte> body)
        {
            while (body.Length > 0)
            {
                int kind = body[0] >> 4, id = body[0] & 15, total = 0;
                if (kind > 1 || id > 3) throw new BadPictureException("JPEG: bad code table");
                var counts = body.Slice(1, 16);
                foreach (byte c in counts) total += c;
                if (total > 256) throw new BadPictureException("JPEG: bad code table");
                (kind == 0 ? dcCodes : acCodes)[id] = new Huffman(counts, body.Slice(17, total));
                body = body[(17 + total)..];
            }
        }

        private void Frame(ReadOnlySpan<byte> body, bool isProgressive)
        {
            if (parts.Length > 0) throw new BadPictureException("JPEG: two pictures in one");
            progressive = isProgressive;
            if (body[0] != 8) throw new BadPictureException("JPEG: only 8-bit samples");
            height = body[1] << 8 | body[2];
            width = body[3] << 8 | body[4];
            int count = body[5];
            PictureReader.CheckSize(width, height);
            if (count is not (1 or 3 or 4)) throw new BadPictureException("JPEG: unknown colour layout");
            var list = new Part[count];
            for (int i = 0; i < count; i++)
            {
                var p = list[i] = new() { Id = body[6 + 3 * i], H = body[7 + 3 * i] >> 4, V = body[7 + 3 * i] & 15, Quant = body[8 + 3 * i] };
                if (p.H is < 1 or > 4 || p.V is < 1 or > 4 || p.Quant > 3) throw new BadPictureException("JPEG: bad component");
                mostH = Math.Max(mostH, p.H);
                mostV = Math.Max(mostV, p.V);
            }
            mcuColumns = (width + 8 * mostH - 1) / (8 * mostH);
            mcuRows = (height + 8 * mostV - 1) / (8 * mostV);
            foreach (var p in list)
            {
                p.Width = (width * p.H + mostH - 1) / mostH;
                p.Height = (height * p.V + mostV - 1) / mostV;
                p.Columns = (p.Width + 7) / 8;
                p.Rows = (p.Height + 7) / 8;
                p.Stride = mcuColumns * p.H;
                p.Values = new short[checked(p.Stride * mcuRows * p.V * 64)];
            }
            parts = list;
        }

        // ---- picture data ----
        private uint bits;
        private int have, padding, skip;
        private bool ended;

        private void Fill()
        {
            while (have <= 24)
            {
                int b = 0;
                // After the data ends, zeros are fed to finish the block being read; Starved then skips the rest.
                if (!ended)
                {
                    if (at >= data.Length) ended = true;
                    else if (data[at] != 0xFF) b = data[at++];
                    else
                    {
                        int next = at + 1;
                        while (next < data.Length && data[next] == 0xFF) next++;
                        if (next < data.Length && data[next] == 0) { b = 0xFF; at = next + 1; } else ended = true;
                    }
                }
                bits |= (uint)b << (24 - have);
                have += 8;
                if (ended) padding += 8;
            }
        }

        private bool Starved => have < padding;

        private int Symbol(Huffman code)
        {
            if (have < 16) Fill();
            int fast = code.Fast[bits >> 23];
            if (fast != 0)
            {
                int n = fast >> 8;
                bits <<= n;
                have -= n;
                return fast & 255;
            }
            int length = 10, top = (int)(bits >> 16);
            while (length <= 16 && top >> (16 - length) > code.Top[length]) length++;
            if (length > 16) { bits <<= 16; have -= 16; return 0; }
            int index = (top >> (16 - length)) + code.Shift[length];
            bits <<= length;
            have -= length;
            return (uint)index < (uint)code.Symbols.Length ? code.Symbols[index] : 0;
        }

        private int Bits(int n)
        {
            if (n == 0) return 0;
            if (have < n) Fill();
            int value = (int)(bits >> (32 - n));
            bits <<= n;
            have -= n;
            return value;
        }

        private int Number(int n)
        {
            if (n == 0) return 0;
            int value = Bits(n);
            return value < 1 << (n - 1) ? value - (1 << n) + 1 : value;
        }

        private void Scan(ReadOnlySpan<byte> body)
        {
            if (parts.Length == 0) throw new BadPictureException("JPEG: picture data before its header");
            if (++scans > maxScans) throw new BadPictureException("JPEG: too many passes");
            int count = body[0], blocks = 0;
            if (count < 1 || count > parts.Length) throw new BadPictureException("JPEG: bad pass");
            var used = new Part[count];
            for (int i = 0; i < count; i++)
            {
                int id = body[1 + 2 * i], codes = body[2 + 2 * i];
                var p = used[i] = Array.Find(parts, x => x.Id == id) ?? throw new BadPictureException("JPEG: bad pass");
                if (Array.IndexOf(used, p) != i || codes >> 4 > 3 || (codes & 15) > 3) throw new BadPictureException("JPEG: bad pass");
                p.DcCode = dcCodes[codes >> 4];
                p.AcCode = acCodes[codes & 15];
                // The table in force at the component's first pass is the one that counts.
                p.Table ??= quant[p.Quant];
                blocks += p.H * p.V;
            }
            int first = body[1 + 2 * count], last = body[2 + 2 * count], high = body[3 + 2 * count] >> 4, low = body[3 + 2 * count] & 15;
            if (!progressive) (first, last, high, low) = (0, 63, 0, 0);
            if (first > last || last > 63 || low > 13 || progressive && (first == 0 ? last != 0 : count != 1)) throw new BadPictureException("JPEG: bad pass");
            if (count > 1 && blocks > 10) throw new BadPictureException("JPEG: bad pass");
            foreach (var p in used)
                if (first == 0 && high == 0 && p.DcCode == null || last > 0 && p.AcCode == null) throw new BadPictureException("JPEG: code table missing");

            Reset(used);
            int left = restart, columns = count == 1 ? used[0].Columns : mcuColumns, rows = count == 1 ? used[0].Rows : mcuRows;
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < columns; x++)
                {
                    if (restart > 0 && left-- == 0)
                    {
                        if (!Restart(used)) return;
                        left = restart - 1;
                    }
                    if (Starved) continue; // the missing part stays grey, as in Windows
                    if (count == 1) Block(used[0], used[0].Values.AsSpan((y * used[0].Stride + x) * 64, 64), first, last, high, low);
                    else
                        foreach (var p in used)
                            for (int v = 0; v < p.V; v++)
                                for (int h = 0; h < p.H; h++)
                                    Block(p, p.Values.AsSpan(((y * p.V + v) * p.Stride + x * p.H + h) * 64, 64), first, last, high, low);
                }
        }

        private void Reset(Part[] used)
        {
            bits = 0;
            have = padding = skip = 0;
            ended = false;
            foreach (var p in used) p.Dc = 0;
        }

        // Goes on at the next restart mark; any other mark ends the pass.
        private bool Restart(Part[] used)
        {
            while (at + 1 < data.Length && !(data[at] == 0xFF && data[at + 1] is not (0 or 0xFF))) at++;
            if (at + 1 >= data.Length || data[at + 1] is < 0xD0 or > 0xD7) return false;
            at += 2;
            Reset(used);
            return true;
        }

        private void Block(Part p, Span<short> block, int first, int last, int high, int low)
        {
            if (!progressive)
            {
                p.Dc += Number(Symbol(p.DcCode!) & 15);
                block[0] = (short)p.Dc;
                var ac = p.AcCode!;
                for (int k = 1; k < 64; k++)
                {
                    int symbol = Symbol(ac), run = symbol >> 4, size = symbol & 15;
                    if (size == 0)
                    {
                        if (run != 15) return;
                        k += 15;
                        continue;
                    }
                    k += run;
                    int value = Number(size);
                    if (k > 63) return;
                    block[zigzag[k]] = (short)value;
                }
            }
            else if (first == 0)
            {
                if (high == 0)
                {
                    p.Dc += Number(Symbol(p.DcCode!) & 15);
                    block[0] = (short)(p.Dc << low);
                }
                else if (Bits(1) != 0) block[0] |= (short)(1 << low);
            }
            else if (high == 0)
            {
                if (skip > 0) { skip--; return; }
                for (int k = first; k <= last; k++)
                {
                    int symbol = Symbol(p.AcCode!), run = symbol >> 4, size = symbol & 15;
                    if (size == 0)
                    {
                        if (run == 15) { k += 15; continue; }
                        skip = (1 << run) + Bits(run) - 1;
                        return;
                    }
                    k += run;
                    int value = Number(size);
                    if (k > 63) return;
                    block[zigzag[k]] = (short)(value << low);
                }
            }
            else Refine(p, block, first, last, low);
        }

        private void Refine(Part p, Span<short> block, int first, int last, int low)
        {
            int k = first;
            short plus = (short)(1 << low), minus = (short)(-1 << low);
            if (skip == 0)
                for (; k <= last; k++)
                {
                    int symbol = Symbol(p.AcCode!), run = symbol >> 4, size = symbol & 15;
                    short value = 0;
                    if (size == 0)
                    {
                        if (run != 15) { skip = (1 << run) + Bits(run); break; }
                    }
                    else value = Bits(1) != 0 ? plus : minus;
                    for (; k <= last; k++)
                    {
                        ref short old = ref block[zigzag[k]];
                        if (old != 0) Sharpen(ref old, plus, minus);
                        else if (--run < 0) break;
                    }
                    if (value != 0 && k <= 63) block[zigzag[k]] = value;
                }
            if (skip == 0) return;
            for (; k <= last; k++)
            {
                ref short old = ref block[zigzag[k]];
                if (old != 0) Sharpen(ref old, plus, minus);
            }
            skip--;
        }

        private void Sharpen(ref short old, short plus, short minus)
        {
            if (Bits(1) != 0 && ((ushort)old & (ushort)plus) == 0) old += old >= 0 ? plus : minus;
        }

        // ---- values to samples: the usual accurate integer transform (13-bit constants, two passes) ----
        private static void Samples(Part p)
        {
            var table = p.Table ?? throw new BadPictureException("JPEG: quantisation table missing");
            int stride = p.Stride * 8, rows = p.Values.Length / 64 / p.Stride;
            var values = p.Values;
            var samples = p.Samples = new byte[stride * rows * 8];
            Parallel.For(0, rows, y =>
            {
                Span<int> work = stackalloc int[64];
                for (int x = 0; x < p.Stride; x++)
                    Transform(values.AsSpan((y * p.Stride + x) * 64, 64), table, work, samples.AsSpan(y * 8 * stride + x * 8), stride);
            });
            p.Values = [];
        }

        private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

        private static void Transform(ReadOnlySpan<short> values, ReadOnlySpan<int> table, Span<int> work, Span<byte> output, int stride)
        {
            values = values[..64];
            table = table[..64];
            work = work[..64];
            if (values[1..].IndexOfAnyExcept((short)0) < 0)
            {
                byte flat = Clamp((((values[0] * table[0]) << 2) + 16 >> 5) + 128);
                for (int y = 0; y < 8; y++) output.Slice(y * stride, 8).Fill(flat);
                return;
            }
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < 8; i++)
                {
                    int z1, z2, z3, z4, z5, t0, t1, t2, t3;
                    if (pass == 0)
                    {
                        int dc = values[i] * table[i];
                        if ((values[i + 8] | values[i + 16] | values[i + 24] | values[i + 32] | values[i + 40] | values[i + 48] | values[i + 56]) == 0)
                        {
                            for (int k = i; k < 64; k += 8) work[k] = dc << 2;
                            continue;
                        }
                        z2 = values[i + 16] * table[i + 16];
                        z3 = values[i + 48] * table[i + 48];
                        z4 = dc;
                        z5 = values[i + 32] * table[i + 32];
                        t0 = values[i + 56] * table[i + 56];
                        t1 = values[i + 40] * table[i + 40];
                        t2 = values[i + 24] * table[i + 24];
                        t3 = values[i + 8] * table[i + 8];
                    }
                    else
                    {
                        int o = i * 8;
                        z2 = work[o + 2];
                        z3 = work[o + 6];
                        z4 = work[o];
                        z5 = work[o + 4];
                        t0 = work[o + 7];
                        t1 = work[o + 5];
                        t2 = work[o + 3];
                        t3 = work[o + 1];
                    }
                    z1 = (z2 + z3) * 4433;
                    int e2 = z1 - z3 * 15137, e3 = z1 + z2 * 6270, e0 = (z4 + z5) << 13, e1 = (z4 - z5) << 13;
                    int a0 = e0 + e3, a3 = e0 - e3, a1 = e1 + e2, a2 = e1 - e2;
                    z1 = t0 + t3;
                    z2 = t1 + t2;
                    z3 = t0 + t2;
                    z4 = t1 + t3;
                    z5 = (z3 + z4) * 9633;
                    z1 *= -7373;
                    z2 *= -20995;
                    z3 = z3 * -16069 + z5;
                    z4 = z4 * -3196 + z5;
                    t0 = t0 * 2446 + z1 + z3;
                    t1 = t1 * 16819 + z2 + z4;
                    t2 = t2 * 25172 + z2 + z3;
                    t3 = t3 * 12299 + z1 + z4;
                    if (pass == 0)
                    {
                        const int half = 1 << 10;
                        work[i] = (a0 + t3 + half) >> 11;
                        work[i + 56] = (a0 - t3 + half) >> 11;
                        work[i + 8] = (a1 + t2 + half) >> 11;
                        work[i + 48] = (a1 - t2 + half) >> 11;
                        work[i + 16] = (a2 + t1 + half) >> 11;
                        work[i + 40] = (a2 - t1 + half) >> 11;
                        work[i + 24] = (a3 + t0 + half) >> 11;
                        work[i + 32] = (a3 - t0 + half) >> 11;
                    }
                    else
                    {
                        const int half = (1 << 17) + (128 << 18);
                        var line = output.Slice(i * stride, 8);
                        line[0] = Clamp((a0 + t3 + half) >> 18);
                        line[7] = Clamp((a0 - t3 + half) >> 18);
                        line[1] = Clamp((a1 + t2 + half) >> 18);
                        line[6] = Clamp((a1 - t2 + half) >> 18);
                        line[2] = Clamp((a2 + t1 + half) >> 18);
                        line[5] = Clamp((a2 - t1 + half) >> 18);
                        line[3] = Clamp((a3 + t0 + half) >> 18);
                        line[4] = Clamp((a3 - t0 + half) >> 18);
                    }
                }
        }

        // ---- samples to colours ----
        private byte[] Colours()
        {
            var rgba = new byte[width * height * 4];
            bool ycc = parts.Length switch
            {
                3 => adobe >= 0 && !jfif ? adobe != 0 : jfif || !(parts[0].Id == 'R' && parts[1].Id == 'G' && parts[2].Id == 'B'),
                4 => adobe == 2,
                _ => false,
            };
            Parallel.For(0, height, () => Array.ConvertAll(parts, _ => new byte[width + 2 * mostH + 8]), (y, _, lines) =>
            {
                for (int i = 0; i < parts.Length; i++) Widen(parts[i], y, lines[i]);
                var target = rgba.AsSpan(y * width * 4, width * 4);
                if (parts.Length == 1) Grey(lines[0].AsSpan(0, width), target);
                else Mix(lines[0].AsSpan(0, width), lines[1].AsSpan(0, width), lines[2].AsSpan(0, width), target, ycc);
                if (parts.Length == 4) Ink(lines[3].AsSpan(0, width), target, inverted: adobe >= 0, ycc);
                return lines;
            }, _ => { });
            return rgba;
        }

        private static void Grey(ReadOnlySpan<byte> grey, Span<byte> target)
        {
            for (int x = 0, o = 0; x < grey.Length; x++, o += 4)
            {
                var p = target.Slice(o, 4);
                p[0] = p[1] = p[2] = grey[x];
                p[3] = 255;
            }
        }

        private static void Mix(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c, Span<byte> target, bool ycc)
        {
            b = b[..a.Length];
            c = c[..a.Length];
            for (int x = 0, o = 0; x < a.Length; x++, o += 4)
            {
                var p = target.Slice(o, 4);
                p[3] = 255;
                if (!ycc) { p[0] = a[x]; p[1] = b[x]; p[2] = c[x]; continue; }
                int l = a[x], cb = b[x] - 128, cr = c[x] - 128;
                p[0] = Clamp(l + ((91881 * cr + 32768) >> 16));
                p[1] = Clamp(l + ((-22554 * cb - 46802 * cr + 32768) >> 16));
                p[2] = Clamp(l + ((116130 * cb + 32768) >> 16));
            }
        }

        // CMYK to RGB. Files from Adobe programs store ink upside down.
        private static void Ink(ReadOnlySpan<byte> key, Span<byte> target, bool inverted, bool ycc)
        {
            for (int x = 0, o = 0; x < key.Length; x++, o += 4)
            {
                var p = target.Slice(o, 4);
                int k = inverted ? key[x] : 255 - key[x];
                for (int i = 0; i < 3; i++) p[i] = (byte)(((inverted && !ycc ? p[i] : 255 - p[i]) * k + 127) / 255);
            }
        }

        // One full-width line of a component. Halved colour is blended 3:1 with its neighbours; other ratios repeat samples.
        private void Widen(Part p, int y, byte[] line)
        {
            int stride = p.Stride * 8, n = p.Width;
            var s = p.Samples;
            if (p.H == mostH && p.V == mostV) { s.AsSpan(y * stride, width).CopyTo(line); return; }
            bool half = p.H * 2 == mostH && n > 2;
            if (half && p.V == mostV)
            {
                var from = s.AsSpan(y * stride, n);
                line[0] = from[0];
                line[1] = (byte)((from[0] * 3 + from[1] + 2) >> 2);
                for (int x = 1; x < n - 1; x++)
                {
                    int v = from[x] * 3;
                    line[2 * x] = (byte)((v + from[x - 1] + 1) >> 2);
                    line[2 * x + 1] = (byte)((v + from[x + 1] + 2) >> 2);
                }
                line[2 * n - 2] = (byte)((from[n - 1] * 3 + from[n - 2] + 1) >> 2);
                line[2 * n - 1] = from[n - 1];
                return;
            }
            if (half && p.V * 2 == mostV)
            {
                int row = y >> 1, other = Math.Clamp((y & 1) == 0 ? row - 1 : row + 1, 0, p.Height - 1);
                var near = s.AsSpan(row * stride, n);
                var far = s.AsSpan(other * stride, n);
                int now = near[0] * 3 + far[0], next = near[1] * 3 + far[1];
                line[0] = (byte)((now * 4 + 8) >> 4);
                line[1] = (byte)((now * 3 + next + 7) >> 4);
                for (int x = 1; x < n - 1; x++)
                {
                    int before = now;
                    now = next;
                    next = near[x + 1] * 3 + far[x + 1];
                    line[2 * x] = (byte)((now * 3 + before + 8) >> 4);
                    line[2 * x + 1] = (byte)((now * 3 + next + 7) >> 4);
                }
                line[2 * n - 2] = (byte)((next * 3 + now + 8) >> 4);
                line[2 * n - 1] = (byte)((next * 4 + 7) >> 4);
                return;
            }
            int start = y * p.V / mostV * stride;
            for (int x = 0; x < width; x++) line[x] = s[start + x * p.H / mostH];
        }
    }
}
