using System.Collections.Concurrent;
using Ohno.Pictures;
using Ohno.Sounds;
using osu.Framework.Audio;
using osu.Framework.Audio.Sample;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Textures;
using osu.Framework.IO.Stores;
using osu.Game.Audio;
using osu.Game.Skinning;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Ohno.Ruleset;

// "Randomize texture" and "Randomize sound" for what lazer itself shows during a play: health bar, score, combo, accuracy, key overlay,
// skin sprites, and sounds such as the fail sound. lazer lets a ruleset stand between the play screen and every skin (SkinTransformer);
// this one gives another picture of the same size. What a skin draws by code and not from pictures (Argon's score) cannot be exchanged.

// What the scene wears now. One for each play; the scene fills it before lazer loads its own displays.
public sealed class PlayScreenLook : IDisposable
{
    private sealed record Now(LazerSkin? Pictures, Func<string, IEnumerable<(string, byte[])>>? Sounds, object Key);
    private readonly record struct Ask(string Name, bool Any, int Width, int Height, float Density, WrapMode S, WrapMode T);

    private volatile Now? now;
    private volatile bool early; // something was asked for; lazer wants its fail sound before the scene has built its first look
    private IRenderer? renderer; private AudioManager? audio;
    private readonly ConcurrentDictionary<Ask, bool> asked = [];                          // what lazer wanted so far, to have it ready for the next look
    private readonly ConcurrentDictionary<(LazerSkin, Ask), Lazy<Texture?>> made = [];
    private readonly Bytes files = new(); private ISampleStore? samples; private bool disposed; private int loads;

    private sealed class Bytes : IResourceStore<byte[]>
    {
        public readonly ConcurrentDictionary<string, byte[]> All = [];
        public byte[] Get(string name) => All.GetValueOrDefault(name)!;
        public Task<byte[]> GetAsync(string name, CancellationToken token = default) => Task.FromResult(Get(name));
        public Stream GetStream(string name) => Get(name) is { } data ? new MemoryStream(data) : null!;
        public IEnumerable<string> GetAvailableResources() => All.Keys;
        public void Dispose() { }
    }

    // True when lazer's displays have to look again.
    public bool Wear(IRenderer renderer, AudioManager audio, LazerSkin skin, LazerSounds? sounds, object key)
    {
        this.renderer = renderer; this.audio = audio;
        var old = now; var next = new Now(skin.Shuffled ? skin : null, sounds?.Swap, key);
        now = next;
        foreach (var known in made.Keys) if (known.Item1 != next.Pictures) made.TryRemove(known, out _);
        if (old == null) return early && (next.Pictures != null || next.Sounds != null);
        if (old.Pictures == null && next.Pictures == null && old.Sounds == null && next.Sounds == null) return false;
        return !old.Key.Equals(key);
    }

    // On the thread that prepares a new look: the pictures lazer asked for before, so that nothing has to be read when it is put on.
    public void Prepare(IRenderer renderer, LazerSkin skin, CancellationToken token)
    {
        if (!skin.Shuffled) return;
        this.renderer ??= renderer;
        foreach (var ask in asked.Keys) { if (token.IsCancellationRequested) return; _ = get(skin, ask); }
    }

    public Texture? Swap(string name, bool any, Texture original, WrapMode s, WrapMode t)
    {
        if (original.Width <= 2 || original.Height <= 2 || original.Width > 4096 || original.Height > 4096) return original; // "nothing here", or too big to copy
        early = true;
        var ask = new Ask(name, any, original.Width, original.Height, original.ScaleAdjust, s, t);
        if (now?.Pictures is not { } skin) { asked.TryAdd(ask, true); return original; }
        if (!any && !skin.TakesPart(name)) return original;
        asked.TryAdd(ask, true);
        return get(skin, ask) ?? original;
    }

    private Texture? get(LazerSkin skin, Ask ask) => made.GetOrAdd((skin, ask), k => new(() => make(k.Item1, k.Item2))).Value;

    private Texture? make(LazerSkin skin, Ask ask)
    {
        if (skin.Replacement(ask.Name, ask.Any) is not { } picture) return null;
        var texture = renderer!.CreateTexture(ask.Width, ask.Height, wrapModeS: ask.S, wrapModeT: ask.T);
        texture.ScaleAdjust = ask.Density;
        // ImageSharp only carries the finished pixels here; it opens no file.
        texture.SetData(new TextureUpload(Image.LoadPixelData<Rgba32>(Resize.To(picture, ask.Width, ask.Height), ask.Width, ask.Height)));
        return texture;
    }

    public ISample? Swap(string name, ISample original)
    {
        early = true;
        if (now?.Sounds is not { } others || audio == null) return original;
        foreach (var (other, file) in others(name))
        {
            if (SoundGate.Check(file, out _, hitSound: true) is not { } data) continue;
            lock (files)
            {
                if (disposed) return original;
                samples ??= audio.GetSampleStore(files);
                string key = $"{name} > {other} {Interlocked.Increment(ref loads)}";
                files.All[key] = data;
                var sample = samples.Get(key);
                files.All.TryRemove(key, out _);
                if (sample == null) continue;
                Ohno.Game.Audio.GameSamples.Heard?.Invoke($"lazer's {name} > {other} is ready");
                return sample;
            }
        }
        return original;
    }

    public void Dispose()
    {
        lock (files) { disposed = true; samples?.Dispose(); samples = null; }
        now = null; made.Clear(); asked.Clear();
    }
}

// Stands in front of one skin. It is also a source of its own, because lazer then listens to it: that is how a new seed in the middle of a play
// reaches lazer's displays.
public sealed class PlayScreenSkin(ISkin skin, PlayScreenLook look) : SkinTransformer(skin), ISkinSource
{
    private readonly bool ofMap = skin is LegacyBeatmapSkin;
    private string[]? fonts;

    public IEnumerable<ISkin> AllSources => [this];
    public ISkin? FindProvider(Func<ISkin, bool> lookup) => lookup(this) ? this : null;
    public event Action? SourceChanged;

    // False when nobody listens.
    public bool Refresh() { if (SourceChanged is not { } heard) return false; heard(); return true; }

    // On skins made of picture files lazer leaves the key overlay to the ruleset, and its osu! ruleset puts one at the right edge. Without one
    // here a player has to add it in the skin layout editor, where it easily lands in the layer that all rulesets share, and osu! then shows two.
    // Whether it is visible stays with lazer ("Always show key overlay"). A layout that the player saved for schair comes before this one.
    public override Drawable? GetDrawableComponent(ISkinComponentLookup lookup)
    {
        var piece = base.GetDrawableComponent(lookup);
        if (Skin is LegacySkin && lookup is GlobalSkinnableContainerLookup { Lookup: GlobalSkinnableContainers.MainHUDComponents, Ruleset: not null }
            && piece is DefaultSkinComponentsContainer layer && !layer.OfType<LegacyKeyCounterDisplay>().Any())
            layer.Add(new LegacyKeyCounterDisplay { Anchor = Anchor.CentreRight, Origin = Anchor.TopRight, Y = -40 * LegacySkin.STABLE_MAGIC_SCALE_FACTOR });
        return piece;
    }

    public override Texture? GetTexture(string name, WrapMode s, WrapMode t)
    {
        if (base.GetTexture(name, s, t) is not { } original) return null;
        string plain = name.Replace('\\', '/'); bool any = false;
        if (Path.GetExtension(plain).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
        {
            // Sprites that a player put on the screen come with the ending. So do a storyboard's, which are the map's own.
            if (ofMap) return original;
            plain = plain[..plain.LastIndexOf('.')]; any = true;
        }
        else if (plain.Contains('/'))
        {
            // Digits may lie in a folder of the skin. Other folders belong to storyboards.
            fonts ??= new[] { LegacyFont.Score, LegacyFont.Combo }.Select(f => this.GetFontPrefix(f).Replace('\\', '/') + "-").ToArray();
            if (!fonts.Any(f => plain.StartsWith(f, StringComparison.OrdinalIgnoreCase))) return original;
            any = true;
        }
        return look.Swap(plain, any, original, s, t);
    }

    private const string folder = "Gameplay/";
    public override ISample? GetSample(ISampleInfo info)
    {
        if (base.GetSample(info) is not { } original) return null;
        // The scene plays the combo break itself, when stable does. lazer's own on top of it would be a second one.
        if (info is SampleInfo && info.LookupNames.Contains(folder + "combobreak")) return new SampleVirtual("no second combo break");
        // The map's own sounds stay, and so do loops: they need a sound made for it.
        if (ofMap || info is not SampleInfo || info.LookupNames.FirstOrDefault(n => n.StartsWith(folder, StringComparison.Ordinal)) is not { } name || name.EndsWith("-loop", StringComparison.Ordinal)) return original;
        return look.Swap(name[folder.Length..], original);
    }
}

// Another size for a picture: every new pixel is the weighted mean of the old ones around it, and see-through pixels lend no colour.
public static class Resize
{
    public static byte[] To(Picture p, int width, int height)
    {
        if (p.Width == width && p.Height == height) return p.Rgba;
        var across = weights(p.Width, width); var down = weights(p.Height, height);
        var rows = new float[width * p.Height * 4];
        Parallel.For(0, p.Height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                var (from, share) = across[x]; float r = 0, g = 0, b = 0, a = 0;
                for (int i = 0; i < share.Length; i++)
                {
                    int at = (y * p.Width + from + i) * 4; float alpha = p.Rgba[at + 3] * share[i];
                    r += p.Rgba[at] * alpha; g += p.Rgba[at + 1] * alpha; b += p.Rgba[at + 2] * alpha; a += alpha;
                }
                int to = (y * width + x) * 4; rows[to] = r; rows[to + 1] = g; rows[to + 2] = b; rows[to + 3] = a;
            }
        });
        var result = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            var (from, share) = down[y];
            for (int x = 0; x < width; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int i = 0; i < share.Length; i++)
                {
                    int at = ((from + i) * width + x) * 4;
                    r += rows[at] * share[i]; g += rows[at + 1] * share[i]; b += rows[at + 2] * share[i]; a += rows[at + 3] * share[i];
                }
                if (a <= 0) continue;
                int to = (y * width + x) * 4;
                result[to] = whole(r / a); result[to + 1] = whole(g / a); result[to + 2] = whole(b / a); result[to + 3] = whole(a);
            }
        });
        return result;
        static byte whole(float v) => (byte)Math.Clamp(MathF.Round(v), 0, 255);
    }

    private static (int From, float[] Share)[] weights(int old, int size)
    {
        double step = (double)old / size, reach = Math.Max(step, 1);
        var all = new (int, float[])[size];
        for (int i = 0; i < size; i++)
        {
            double middle = (i + 0.5) * step - 0.5;
            int from = Math.Clamp((int)Math.Ceiling(middle - reach), 0, old - 1), to = Math.Clamp((int)Math.Floor(middle + reach), from, old - 1);
            var share = new double[to - from + 1];
            for (int j = 0; j < share.Length; j++) share[j] = Math.Max(1 - Math.Abs(from + j - middle) / reach, 0);
            double sum = share.Sum();
            if (sum <= 0) { share[0] = 1; sum = 1; }
            all[i] = (from, share.Select(w => (float)(w / sum)).ToArray());
        }
        return all;
    }
}
