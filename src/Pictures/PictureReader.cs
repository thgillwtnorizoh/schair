namespace Ohno.Pictures;

// Red, green, blue, alpha; one byte each; rows from the top, no gaps.
public sealed record Picture(int Width, int Height, byte[] Rgba);

internal sealed class BadPictureException(string reason) : Exception(reason);

// Skins and maps come from strangers, so no known security hole may be reachable from their files. Stable uses Windows' reader;
// this one follows the published PNG and JPEG standards in bounds-checked C#, so a hostile file can only fail to load.
public static class PictureReader
{
    public const int MaxFileBytes = 64 * 1024 * 1024, MaxSide = 16384, MaxPixels = 40_000_000;

    // Null means "no picture", like stable's loader for unreadable files. There is never a second reader to fall back to.
    public static Picture? TryRead(string path, out string? reason)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return TryRead(file, out reason);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            reason = e.Message;
            return null;
        }
    }

    public static Picture? TryRead(Stream stream, out string? reason)
    {
        // Counts the bytes actually read, so a wrong or unknown stream length cannot get past the limit.
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > MaxFileBytes) { reason = "file too large"; return null; }
            buffer.Write(chunk, 0, read);
        }
        return TryRead(buffer.ToArray(), out reason);
    }

    public static Picture? TryRead(byte[] data, out string? reason)
    {
        reason = null;
        try
        {
            if (data.Length > MaxFileBytes) throw new BadPictureException("file too large");
            // By content; the file name does not matter.
            if (PngReader.Matches(data)) return PngReader.Read(data);
            if (JpegReader.Matches(data)) return JpegReader.Read(data);
            throw new BadPictureException("not a PNG or JPEG");
        }
        catch (Exception e) when (e is BadPictureException or IOException or InvalidDataException or IndexOutOfRangeException or ArgumentException
            or OverflowException or OutOfMemoryException or AggregateException)
        {
            reason = e.Message;
            return null;
        }
    }

    // Called with the sizes a file claims, before any memory is set aside for them.
    internal static void CheckSize(long width, long height)
    {
        if (width <= 0 || height <= 0) throw new BadPictureException("empty picture");
        if (width > MaxSide || height > MaxSide || width * height > MaxPixels) throw new BadPictureException("picture too large");
    }
}
