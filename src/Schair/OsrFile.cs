using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SharpCompress.Compressors.LZMA;

namespace Ohno.Ruleset;

// A replay file as osu!stable writes and reads it. After stable's own part, schair adds a block of its own; stable stops
// reading before it. The file may come from a stranger: every length is checked before anything is set aside for it, and
// bad data ends in an InvalidDataException or EndOfStreamException, never in anything else.
public sealed class OsrFile
{
    public const int StableVersion = 20260711; // of the original the recorded plays come from
    public const int MostBytes = 64 << 20;
    private const int most_text = 96 << 20;
    private const uint block_magic = 0x32524353; // "SCR2"

    public byte Mode; public int Version = StableVersion;
    public string Map = "", Player = "", Hash = "", Health = "";
    public ushort N300, N100, N50, Gekis, Katus, NMiss, Combo; public int Score; public bool Perfect; public int Mods;
    public DateTime Date = DateTime.UnixEpoch; public string Frames = ""; public byte[]? Block;

    public byte[] Write()
    {
        var into = new MemoryStream();
        using (var w = new BinaryWriter(into, Encoding.UTF8, true))
        {
            w.Write(Mode); w.Write(Version); text(w, Map); text(w, Player); text(w, Hash);
            w.Write(N300); w.Write(N100); w.Write(N50); w.Write(Gekis); w.Write(Katus); w.Write(NMiss);
            w.Write(Score); w.Write(Combo); w.Write(Perfect); w.Write(Mods); text(w, Health); w.Write(Date.Ticks);
            byte[] packed = pack(Encoding.ASCII.GetBytes(Frames)); w.Write(packed.Length); w.Write(packed);
            w.Write(0L); // no online score
            if (Block != null) { w.Write(block_magic); w.Write(Block.Length); w.Write(Block); }
        }
        return into.ToArray();
    }

    public static OsrFile Read(Stream from)
    {
        try { return read(from); }
        catch (Exception e) when (e is not (InvalidDataException or EndOfStreamException or OutOfMemoryException)) { throw new InvalidDataException("not a replay file: " + e.Message, e); }
    }

    // Only the score at the front of a file, without unpacking its frames.
    public static int ScoreIn(Stream from)
    {
        using var r = new BinaryReader(from, Encoding.UTF8, true);
        r.ReadByte(); r.ReadInt32(); for (int i = 0; i < 3; i++) text(r, 256);
        for (int i = 0; i < 6; i++) r.ReadUInt16();
        return r.ReadInt32();
    }

    private static OsrFile read(Stream from)
    {
        if (from.Length - from.Position > MostBytes) throw new InvalidDataException("the file is too big for a replay");
        using var r = new BinaryReader(from, Encoding.UTF8, true);
        var f = new OsrFile { Mode = r.ReadByte(), Version = r.ReadInt32(), Map = text(r, 256), Player = text(r, 256), Hash = text(r, 256) };
        f.N300 = r.ReadUInt16(); f.N100 = r.ReadUInt16(); f.N50 = r.ReadUInt16(); f.Gekis = r.ReadUInt16(); f.Katus = r.ReadUInt16(); f.NMiss = r.ReadUInt16();
        f.Score = r.ReadInt32(); f.Combo = r.ReadUInt16(); f.Perfect = r.ReadByte() != 0; f.Mods = r.ReadInt32(); f.Health = text(r, 4 << 20);
        long ticks = r.ReadInt64(); if (ticks < 0 || ticks > DateTime.MaxValue.Ticks) throw new InvalidDataException("impossible date");
        f.Date = new DateTime(ticks, DateTimeKind.Utc);
        if (r.ReadInt32() is var size && size > 0) f.Frames = Encoding.ASCII.GetString(unpack(bytes(r, size)));
        long left = from.Length - from.Position;
        if (left >= 8) { r.ReadInt64(); left -= 8; } else if (left >= 4) { r.ReadInt32(); left -= 4; } // the online score; older files have less
        if (left >= 8 && r.ReadUInt32() == block_magic) f.Block = bytes(r, r.ReadInt32());
        return f;
    }

    private static byte[] bytes(BinaryReader r, int size)
    {
        if (size < 0 || size > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException("the replay ends too early");
        return r.ReadBytes(size);
    }

    internal static string text(BinaryReader r, int most)
    {
        byte kind = r.ReadByte(); if (kind == 0) return "";
        if (kind != 0x0b) throw new InvalidDataException("not a text");
        int size = r.Read7BitEncodedInt(); if (size < 0 || size > most) throw new InvalidDataException("a text is too long");
        return Encoding.UTF8.GetString(bytes(r, size));
    }

    internal static void text(BinaryWriter w, string s) { if (s.Length == 0) w.Write((byte)0); else { w.Write((byte)0x0b); w.Write(s); } }

    private static byte[] pack(byte[] content)
    {
        var into = new MemoryStream();
        using (var lzma = LzmaStream.Create(new LzmaEncoderProperties(false, 1 << 21, 255), false, into))
        {
            into.Write(lzma.Properties); into.Write(BitConverter.GetBytes((long)content.Length)); lzma.Write(content);
        }
        return into.ToArray();
    }

    private static byte[] unpack(byte[] packed)
    {
        if (packed.Length < 13) throw new EndOfStreamException("the replay ends too early");
        long size = BitConverter.ToInt64(packed, 5);
        // The dictionary is set aside before a single byte is unpacked, so its size may not be the file's free choice.
        if (packed[0] >= 225 || BitConverter.ToUInt32(packed, 1) > 1 << 26 || size > most_text || size < -1) throw new InvalidDataException("impossible packing");
        using var from = new MemoryStream(packed, 13, packed.Length - 13);
        using var lzma = LzmaStream.Create(packed[..5], from, packed.Length - 13, size);
        var into = new MemoryStream(); var part = new byte[1 << 16];
        for (int n; (n = lzma.Read(part, 0, part.Length)) > 0;)
        {
            if (into.Length + n > most_text) throw new InvalidDataException("the replay unpacks to too much");
            into.Write(part, 0, n);
        }
        return into.ToArray();
    }

    // The frames the original would have stored of this play: on its 60 Hz tick, when a key changes and when the score does.
    public static string FramesOf(IReadOnlyList<Step> steps, bool failed)
    {
        var s = new StringBuilder("0|256|-500|0,-1|256|-500|0,"); int last = -1, keys = 0; Step? end = null;
        foreach (var p in steps)
        {
            if (!p.Sample && !p.Changed && p.Buttons == keys && end != null) continue;
            add(p.Time, p.Cursor.X, p.Cursor.Y, p.Buttons); keys = p.Buttons; end = p;
        }
        if (failed && end is { } e) add(e.Time + 5, e.Cursor.X, e.Cursor.Y, 0);
        return s.Append(CultureInfo.InvariantCulture, $"-12345|0|0|{RandomNumberGenerator.GetInt32(1, int.MaxValue)}").ToString();

        void add(int time, float x, float y, int k) { s.Append(CultureInfo.InvariantCulture, $"{time - last}|{x}|{y}|{k},"); last = time; }
    }
}
