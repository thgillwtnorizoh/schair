using System.Buffers.Binary;

namespace Ohno.Sounds;

// Only MP3, Ogg Vorbis and plain WAV get through. Everything else is refused here, so the sound library can neither try its
// other formats nor pass the file on to whatever codecs this Windows has installed. Hit sounds may also be WAVs in an old
// format (OldWav); the original does not play songs in those. A refused hit sound is silent.
public static class SoundGate
{
    public const int MaxFileBytes = 256 << 20; // the largest song seen was 92 MB
    private const int MaxPadding = 64 << 10;   // real MP3s start with up to 626 empty bytes

    public static byte[]? TryRead(string path, out string? reason) => Raw(path, out reason) is { } data ? Check(data, out reason) : null;

    // The file as it is: only for code that passes it to Check later.
    public static byte[]? Raw(string path, out string? reason)
    {
        reason = null;
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > MaxFileBytes) { reason = "file too large"; return null; }
            byte[] data = new byte[(int)file.Length];
            file.ReadExactly(data);
            return data;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = e.Message; return null; }
    }

    // The bytes to play, or null. WAV files come back rewritten: same samples, new header.
    public static byte[]? Check(byte[] data, out string? reason, bool hitSound = false)
    {
        reason = null;
        if (data.Length > MaxFileBytes) reason = "file too large";
        else if (data.Length < 4) reason = "empty";
        else if (data.AsSpan().StartsWith("RIFF"u8)) return Wav(data, out reason, hitSound);
        else if (data.AsSpan().StartsWith("OggS"u8)) reason = IsVorbis(data) ? null : "OGG: not Vorbis";
        else if (!IsMp3(data)) reason = "not MP3, OGG or WAV";
        return reason == null ? data : null;
    }

    private static bool IsVorbis(ReadOnlySpan<byte> data)
    {
        // Page header: 27 bytes, then one length byte per segment, then the first packet.
        if (data.Length < 27) return false;
        int packet = 27 + data[26];
        return data.Length >= packet + 7 && data.Slice(packet, 7).SequenceEqual("\u0001vorbis"u8);
    }

    private static bool IsMp3(ReadOnlySpan<byte> data)
    {
        int at = 0;
        while (at + 10 <= data.Length && data.Slice(at, 3).SequenceEqual("ID3"u8)) // some files carry several tags
        {
            var size = data.Slice(at + 6, 4);
            at += 10 + ((size[0] & 127) << 21 | (size[1] & 127) << 14 | (size[2] & 127) << 7 | size[3] & 127);
        }
        for (int end = Math.Min(data.Length, at + MaxPadding); at < end && data[at] is 0 or (byte)' '; at++) { if (at + 1 >= end) return false; }
        if (at + 4 > data.Length) return false;
        uint head = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
        // Sync mark, then version, layer, bit rate and sample rate that exist.
        return head >> 21 == 0x7FF && (head >> 19 & 3) != 1 && (head >> 17 & 3) != 0 && (head >> 12 & 15) != 15 && (head >> 10 & 3) != 3;
    }

    private static byte[]? Wav(ReadOnlySpan<byte> data, out string? reason, bool hitSound)
    {
        reason = "WAV: no sound data";
        if (data.Length < 12 || !data.Slice(8, 4).SequenceEqual("WAVE"u8)) return null;
        int kind = 0, channels = 0, rate = 0, bits = 0, block = 0; uint frames = 0; bool plain = false;
        for (long at = 12; at + 8 <= data.Length;)
        {
            var name = data.Slice((int)at, 4);
            uint stated = BinaryPrimitives.ReadUInt32LittleEndian(data[((int)at + 4)..]);
            at += 8;
            var body = data.Slice((int)at, (int)Math.Min(stated, data.Length - at)); // a cut file keeps what it has
            if (name.SequenceEqual("fmt "u8) && body.Length >= 16)
            {
                kind = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                block = BinaryPrimitives.ReadUInt16LittleEndian(body[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (kind == 0xFFFE && body.Length >= 26) kind = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]);
                plain = kind == 1 && bits is 8 or 16 or 24 or 32 || kind == 3 && bits == 32;
                if (!plain && !(hitSound && kind is (2 or 6 or 7 or 0x11 or 0x55 or 0x674f))) { reason = $"WAV: codec {kind:x} with {bits} bits"; return null; }
                if (channels is < 1 or > 8 || rate is < 100 or > 384000) { reason = "WAV: bad header"; return null; }
            }
            else if (name.SequenceEqual("fact"u8) && body.Length >= 4) frames = BinaryPrimitives.ReadUInt32LittleEndian(body);
            else if (name.SequenceEqual("data"u8))
            {
                if (kind == 0) { reason = "WAV: sound data before its header"; return null; }
                if (!plain)
                {
                    reason = "WAV: broken sound data";
                    if (kind is 0x55 or 0x674f) // a whole MP3 or OGG in a WAV's clothes
                    {
                        if (!(kind == 0x55 ? IsMp3(body) : body.StartsWith("OggS"u8) && IsVorbis(body))) return null;
                        reason = null; return body.ToArray();
                    }
                    if (OldWav.Unpack(body, kind, channels, bits, block, frames) is not { Length: > 0 } pcm) return null;
                    reason = null;
                    return Rebuild(pcm, 1, channels, rate, 16, channels * 2);
                }
                block = channels * bits / 8; int length = body.Length / block * block;
                if (length == 0) return null;
                reason = null;
                return Rebuild(body[..length], kind, channels, rate, bits, block);
            }
            at += stated + (stated & 1);
        }
        return null;
    }

    private static byte[] Rebuild(ReadOnlySpan<byte> samples, int kind, int channels, int rate, int bits, int block)
    {
        byte[] wav = new byte[44 + samples.Length];
        var span = wav.AsSpan();
        "RIFF"u8.CopyTo(span); "WAVEfmt "u8.CopyTo(span[8..]); "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + samples.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], (ushort)kind);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], rate * block);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], (ushort)block);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], (ushort)bits);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples.Length);
        samples.CopyTo(span[44..]);
        return wav;
    }
}
