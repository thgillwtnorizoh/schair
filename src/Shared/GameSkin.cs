using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;
using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Ohno.Pictures;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Textures;
using osu.Framework.Logging;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;

namespace Ohno.Game.Skins;

// A picture for the graphics card: padded to powers of two like the original's, Width x Height pixels are used. The pixels wait in
// memory until the picture is first drawn, so reading can happen on any thread and a skin with hundreds of pictures does not stop the game.
public sealed class SkinTexture(IRenderer renderer, TextureUpload pixels, int width, int height)
{
    private TextureUpload? waiting = pixels;
    private readonly int fullWidth = pixels.Width, fullHeight = pixels.Height;
    private Texture? texture;
    private byte[]? scratch;
    public int Width => width;
    public int Height => height;
    public bool Waiting => waiting != null;

    // Only from the drawing thread.
    public Texture Texture
    {
        get
        {
            if (texture != null) return texture;
            if (waiting is not { } data) return renderer.WhitePixel; // given back before it was drawn
            // Plain linear sampling, no smaller copies.
            texture = renderer.CreateTexture(fullWidth, fullHeight, true, TextureFilteringMode.Linear, WrapMode.ClampToEdge, WrapMode.ClampToEdge);
            texture.BypassTextureUploadQueueing = true; texture.SetData(data); waiting = null;
            return texture;
        }
    }

    public void Dispose() { texture?.Dispose(); texture = null; waiting?.Dispose(); waiting = null; scratch = null; }
}

// Pictures that are kept, with the limit for all of them together. May be used from several threads.
public sealed class PictureStore(IRenderer renderer) : IDisposable
{
    // All pictures of one skin may not unpack to more than this (counted padded, 4 bytes each = 4 GB), so a hostile skin
    // cannot fill the memory. 400 million was too small:real skin folders hold up to 1700 million padded pixels
    // (all modes), and the logs showed core pictures refused.
    private const long max_pixels = 1_000_000_000;
    private static readonly string[] extensions = [".png", ".jpg"];

    // There: a file was there, even if it could not be read. The original then shows nothing instead of looking further.
    public sealed record Entry(bool There, SkinPicture? Picture);

    private readonly ConcurrentDictionary<(string, SkinSource), Lazy<Entry>> loaded = [];
    private readonly ConcurrentDictionary<SkinTexture, long> textures = [];
    private readonly ConcurrentQueue<SkinTexture> fresh = [];
    private long pixels;

    public int MaxSide => renderer.MaxTextureSize;
    public Entry Keep(string name, SkinSource source, Func<Entry> read) => loaded.GetOrAdd((name, source), _ => new Lazy<Entry>(read)).Value;

    public Entry File(string folder, string name, SkinSource source, bool doubled) => Keep(name, source, () =>
    {
        foreach (string extension in extensions)
            for (int scale = doubled ? 2 : 1; scale >= 1; scale--)
            {
                // A skin chooses part of this name (number prefixes), so it must not lead out of the folder.
                string path;
                try { path = Path.GetFullPath(Path.Combine(folder, name + (scale == 2 ? "@2x" : "") + extension)); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return new(false, null); }
                if (!path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(path)) continue;
                var read = PictureReader.TryRead(path, out string? reason);
                if (read == null) Logger.Log($"Picture not used: {Path.GetFileName(path)}: {reason}");
                return new(true, Add(read, name, scale, source));
            }
        return new(false, null);
    });

    public SkinPicture? Add(Picture? p, string name, int scale, SkinSource source)
    {
        if (p == null) return null;
        int width = power(p.Width), height = power(p.Height); long size = (long)width * height;
        if (Math.Max(width, height) > renderer.MaxTextureSize) { Logger.Log($"Picture too large: {name}"); return null; }
        if (Interlocked.Add(ref pixels, size) > max_pixels) { Interlocked.Add(ref pixels, -size); Logger.Log($"Too many pictures: {name}"); return null; }
        byte[] padded = p.Rgba;
        if (width != p.Width || height != p.Height)
        {
            padded = new byte[size * 4];
            for (int y = 0; y < p.Height; y++) p.Rgba.AsSpan(y * p.Width * 4, p.Width * 4).CopyTo(padded.AsSpan(y * width * 4));
        }
        // ImageSharp is only a container for pixels here; it never sees the file.
        var texture = new SkinTexture(renderer, new TextureUpload(Image.LoadPixelData<Rgba32>(padded, width, height)), p.Width, p.Height);
        textures[texture] = size; fresh.Enqueue(texture);
        return new SkinPicture(name, (float)p.Width / scale, (float)p.Height / scale, source, texture);
    }

    // Takes waiting pictures to the graphics card ahead of their first use, a few per frame. Only from the drawing thread.
    public void Warm(double milliseconds)
    {
        if (fresh.IsEmpty) return;
        long until = Stopwatch.GetTimestamp() + (long)(milliseconds * Stopwatch.Frequency / 1000);
        while (Stopwatch.GetTimestamp() < until && fresh.TryDequeue(out var t)) if (t.Waiting && textures.ContainsKey(t)) t.Texture.Bind();
    }

    private static int power(int n) => (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)n);

    public void Dispose() { foreach (var t in textures.Keys) t.Dispose(); textures.Clear(); fresh.Clear(); Interlocked.Exchange(ref pixels, 0); }
}

// osu!'s own pictures and sounds, read from the player's stable installation; schair neither ships nor copies them.
// The file is only read as data: nothing in it is loaded or run.
public sealed class DefaultPictures
{
    private readonly Dictionary<string, byte[]> pictures = [], sounds = [];

    public DefaultPictures(string stableFolder)
    {
        read(Path.Combine(stableFolder, "osu!gameplay.dll"));
        read(Path.Combine(stableFolder, "osu!ui.dll"));
    }

    private static readonly byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G'];
    private void read(string file)
    {
        using var pe = new PEReader(File.OpenRead(file));
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.ManifestResources)
        {
            var resource = metadata.GetManifestResource(handle);
            if (!resource.Implementation.IsNil || !metadata.GetString(resource.Name).EndsWith(".resources", StringComparison.Ordinal)) continue;
            var block = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress + (int)resource.Offset).GetReader();
            using var reader = new ResourceReader(new MemoryStream(block.ReadBytes(block.ReadInt32())));
            var names = reader.GetEnumerator();
            while (names.MoveNext())
            {
                string name = (string)names.Key;
                reader.GetResourceData(name, out string type, out byte[] data);
                if (type == "ResourceTypeCode.ByteArray") { if (data.Length > 12) (data.AsSpan(4).StartsWith(png) ? pictures : sounds).TryAdd(name, data[4..]); continue; } // after a length; the flashlight's picture is stored like a sound; other byte data is there too, the sound gate sorts it out
                int at = data.AsSpan().IndexOf(png); // the picture sits inside a serialised wrapper
                if (at < 0) at = data.AsSpan().IndexOf(new byte[] { 0xFF, 0xD8, 0xFF }); // a few are JPEG (menu-background)
                if (type.Contains("Bitmap", StringComparison.Ordinal) && at >= 0) pictures.TryAdd(name, data[at..]);
            }
        }
    }

    public byte[]? this[string name] => pictures.GetValueOrDefault(name);
    public byte[]? Sound(string name) => sounds.GetValueOrDefault(name);
    public int Count => pictures.Count;
}
