using System.Buffers.Binary;

namespace Ohno.Sounds;

// Hit sounds in old WAV formats, which the original plays through the codecs of Windows. schair never calls those: the simple
// ones are unpacked here. Lengths and broken blocks as the original's library gives them.
internal static class OldWav
{
    private const int MaxInput = 32 << 20; // unpacks to at most four times as much
    private static readonly int[] first = [256, 512, 0, 192, 240, 460, 392], second = [0, -256, 0, 64, 0, -208, -232],
        growth = [230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230], move = [-1, -1, -1, -1, 2, 4, 6, 8],
        steps = [7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449,
            494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442,
            11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767];

    // 16-bit samples, or null. frames: the length the file states before its data, 0 = none.
    public static byte[]? Unpack(ReadOnlySpan<byte> data, int kind, int channels, int bits, int block, uint frames)
    {
        if (data.Length > MaxInput || channels is < 1 or > 2) return null;
        byte[]? pcm = kind switch
        {
            2 when bits == 4 && block > 7 * channels => adaptive(data, channels, block),
            0x11 when bits == 4 && block > 4 * channels && block % (4 * channels) == 0 => ima(data, channels, block),
            6 or 7 when bits == 8 => law(data, kind == 6),
            _ => null
        };
        if (pcm == null) return null;
        long length = pcm.Length / (2 * channels) * (2 * channels);
        if (frames > 0) length = Math.Min(length, (long)frames * 2 * channels);
        return pcm[..(int)length];
    }

    private static short low(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data[at..]);
    private static void put(byte[] pcm, int sample, int value) => BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(sample * 2), (short)value);

    private static byte[]? adaptive(ReadOnlySpan<byte> data, int channels, int block)
    {
        int head = 7 * channels, rest = data.Length % block;
        int samples = data.Length / block * ((block - head) * 2 + 2 * channels) + (rest >= head ? (rest - head) * 2 + 2 * channels : 0), o = 0;
        byte[] pcm = new byte[samples * 2];
        Span<int> a = stackalloc int[2], b = stackalloc int[2], delta = stackalloc int[2], one = stackalloc int[2], two = stackalloc int[2];
        for (; data.Length >= head; data = data[Math.Min(block, data.Length)..])
        {
            var part = data[..Math.Min(block, data.Length)];
            for (int c = 0; c < channels; c++)
            {
                if (part[c] >= first.Length) return null; // one broken block and the original plays nothing
                a[c] = first[part[c]]; b[c] = second[part[c]];
                delta[c] = low(part, channels + 2 * c); one[c] = low(part, 3 * channels + 2 * c); two[c] = low(part, 5 * channels + 2 * c);
            }
            for (int c = 0; c < channels; c++) put(pcm, o++, two[c]);
            for (int c = 0; c < channels; c++) put(pcm, o++, one[c]);
            for (int i = head * 2; i < part.Length * 2; i++)
            {
                int c = i % channels, nibble = (i & 1) == 0 ? part[i >> 1] >> 4 : part[i >> 1] & 15;
                int value = Math.Clamp((one[c] * a[c] + two[c] * b[c] >> 8) + (nibble < 8 ? nibble : nibble - 16) * delta[c], -32768, 32767);
                two[c] = one[c]; one[c] = value; delta[c] = Math.Max(unchecked(growth[nibble] * delta[c]) >> 8, 16); // runs over in 32 bits, as in the original
                put(pcm, o++, value);
            }
        }
        return pcm;
    }

    private static byte[]? ima(ReadOnlySpan<byte> data, int channels, int block)
    {
        int head = 4 * channels, each = (block - head) * 2 + channels, o = 0;
        byte[] pcm = new byte[data.Length / block * each * 2]; // a cut block is dropped
        for (; data.Length >= block; data = data[block..], o += each)
            for (int c = 0; c < channels; c++)
            {
                int value = low(data, 4 * c), index = data[4 * c + 2];
                if (index >= steps.Length) return null;
                put(pcm, o + c, value);
                for (int i = 0; i < (block - head) * 2 / channels; i++)
                {
                    int at = head + (i >> 3) * head + 4 * c + (i >> 1 & 3), nibble = (i & 1) == 0 ? data[at] & 15 : data[at] >> 4, step = steps[index];
                    int change = (step >> 3) + ((nibble & 1) != 0 ? step >> 2 : 0) + ((nibble & 2) != 0 ? step >> 1 : 0) + ((nibble & 4) != 0 ? step : 0);
                    value = Math.Clamp((nibble & 8) != 0 ? value - change : value + change, -32768, 32767);
                    index = Math.Clamp(index + move[nibble & 7], 0, steps.Length - 1);
                    put(pcm, o + (i + 1) * channels + c, value);
                }
            }
        return pcm;
    }

    private static byte[] law(ReadOnlySpan<byte> data, bool a)
    {
        byte[] pcm = new byte[data.Length * 2];
        for (int i = 0; i < data.Length; i++)
        {
            int v = a ? data[i] ^ 0x55 : ~data[i] & 255, power = v >> 4 & 7, part = v & 15, size;
            if (a) { size = (part << 4) + 8; if (power > 0) size = size + 256 << power - 1; }
            else size = ((part << 3) + 132 << power) - 132;
            put(pcm, i, a == ((v & 128) != 0) ? size : -size);
        }
        return pcm;
    }
}
