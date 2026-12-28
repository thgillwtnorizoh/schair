using System.Collections.Concurrent;
using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Ohno.Game.Skins;
using Ohno.Pictures;
using osu.Framework.Graphics.Rendering;
using osu.Framework.IO.Stores;
using osu.Framework.Logging;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.IO;
using osu.Game.Skinning;
using ISkin = Ohno.CircleGame.Skins.ISkin;

namespace Ohno.Ruleset;

// The skin chosen in lazer and the map's own pictures, looked up the way stable does (same rules as GameSkin). lazer keeps files
// under their hashes, so names come from its lists. Files of strangers are opened by Ohno.Pictures only, which is safe for them.
// What a skin leaves out comes from the classic pictures inside lazer. lazer's built-in skins have no files: see BuiltInSkins.cs.
public sealed class LazerSkin : ISkin, IDisposable
{
    public SkinSettings Settings { get; } = SkinSettings.Default;

    private static readonly string[] extensions = [".png", ".jpg"];
    private readonly PictureStore store;
    private readonly bool big;
    private readonly Dictionary<string, string> own = new(StringComparer.OrdinalIgnoreCase), maps = new(StringComparer.OrdinalIgnoreCase);
    private readonly IResourceStore<byte[]> classic;
    public BuiltInSkin? BuiltIn { get; }
    private readonly ConcurrentDictionary<(string, int), SkinPicture?> found = [];
    private readonly ConcurrentDictionary<(string, string), IReadOnlyList<SkinPicture>> animations = [];

    public LazerSkin(IRenderer renderer, SkinManager manager, Live<SkinInfo> chosen, BeatmapInfo info, bool mapPictures, int windowHeight, int? seed = null)
    {
        store = new PictureStore(renderer);
        big = windowHeight >= 800 && renderer.MaxTextureSize > 2048;
        classic = ((IStorageResourceProvider)manager).Resources;
        string? type = null;
        chosen.PerformRead(s => { type = s.InstantiationInfo; foreach (var f in s.Files) own[f.Filename.Replace('\\', '/')] = f.File.Hash; });
        if (mapPictures && info.BeatmapSet != null) foreach (var f in info.BeatmapSet.Files) maps[f.Filename.Replace('\\', '/')] = f.File.Hash;
        BuiltIn = BuiltInSkin.Of(type, classic);
        if (seed is { } number)
            shuffle = new(Shuffle.Names(classic.GetAvailableResources().Select(n => n.Replace('\\', '/')), "Skins/Legacy/", ".png")
                .Concat(Shuffle.Names(own.Keys, "", extensions)).Concat(BuiltIn != null ? BuiltInSkin.Names : []), number);
        if (BuiltIn != null) { Settings = BuiltIn.Settings(); return; }
        if (own.Count == 0) return;
        Settings = new SkinSettings();
        if (own.TryGetValue("skin.ini", out string? hash) && OriginalMap.PathOf(hash) is { } ini && new System.IO.FileInfo(ini).Length <= SkinSettings.MaxFileBytes)
            Settings = SkinSettings.Read(File.ReadAllLines(ini));
    }

    private PictureStore.Entry file(Dictionary<string, string> files, string name, SkinSource source, bool doubled) => store.Keep(name, source, () =>
    {
        foreach (string extension in extensions)
            for (int scale = doubled ? 2 : 1; scale >= 1; scale--)
            {
                if (!files.TryGetValue((name + (scale == 2 ? "@2x" : "") + extension).Replace('\\', '/'), out string? hash) || OriginalMap.PathOf(hash) is not { } path) continue;
                var read = PictureReader.TryRead(path, out string? reason);
                if (read == null) Logger.Log($"Picture not used: {name}: {reason}");
                return new(true, store.Add(read, name, scale, source));
            }
        return new(false, null);
    });

    // Kept apart from the skin's files of the same name.
    private PictureStore.Entry made(string name) => store.Keep("built-in/" + name, SkinSource.User, () =>
        BuiltIn!.Get(name) is { } p ? new(true, store.Add(p.Picture, name, p.Density, SkinSource.User)) : new(false, null));

    private SkinPicture? standard(string name) => store.Keep(name, SkinSource.Default, () =>
    {
        if (name == Ohno.Game.Play.CursorView.Dot) return new(true, store.Add(dot(), name, 1, SkinSource.Default));
        if (name == Ohno.Game.Play.CursorView.Ring) return new(true, store.Add(ring(), name, 1, SkinSource.Default));
        if (name == "flashlightv2") return new(true, store.Add(darkness(), name, 1, SkinSource.Default));
        byte[]? data = big ? get(name + "@2x") : null; int scale = data != null ? 2 : 1;
        data ??= get(name);
        if (data == null && (data = get(name + "@2x")) != null) scale = 2;
        return new(data != null, data == null ? null : store.Add(PictureReader.TryRead(data, out _), name, scale, SkinSource.Default));
    }).Picture;

    // osu!'s flashlight picture is not in lazer. This one is made here: black, with a soft round hole of the same size and fade
    // (dark by distance from the middle, one value per 3 px).
    private static readonly byte[] fade = [0, 0, 1, 2, 4, 7, 12, 18, 25, 34, 44, 54, 66, 81, 108, 145, 189, 234, 255];
    private static Picture darkness()
    {
        const int side = 800; var rgba = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                double far = Math.Sqrt((x - 400) * (x - 400) + (y - 400) * (y - 400)) / 3; int at = (int)far;
                rgba[(y * side + x) * 4 + 3] = at >= fade.Length - 1 ? (byte)255 : (byte)Math.Round(fade[at] + (fade[at + 1] - fade[at]) * (far - at));
            }
        return new(side, side, rgba);
    }

    // One round white dot for the smooth cursor trail: full in the middle, soft at the edge.
    private static Picture dot()
    {
        const int side = 64; var rgba = new byte[side * side * 4];
        for (int i = 0; i < side * side; i++)
        {
            double x = i % side - 31.5, y = i / side - 31.5, inside = Math.Clamp((1 - Math.Sqrt(x * x + y * y) / 31.5) / 0.6, 0, 1);
            rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255; rgba[i * 4 + 3] = (byte)Math.Round(255 * inside * inside * (3 - 2 * inside));
        }
        return new(side, side, rgba);
    }

    // One round white ring for the cursor's ripples: only a thin line at the very edge, growing from nothing, as faint as stable's.
    private static Picture ring()
    {
        const int side = 520; var rgba = new byte[side * side * 4];
        for (int i = 0; i < side * side; i++)
        {
            double x = i % side - 259.5, y = i / side - 259.5, away = Math.Sqrt(x * x + y * y), line = Math.Clamp((away / 260 - 0.885) / 0.115, 0, 1);
            rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255;
            rgba[i * 4 + 3] = (byte)Math.Round(96 * line * line * Math.Clamp(260 - away, 0, 1));
        }
        return new(side, side, rgba);
    }

    private byte[]? get(string name) => classic.Get($"Skins/Legacy/{name}.png");

    private readonly Shuffle? shuffle;

    // With "Randomize texture" a picture keeps its name, size and place, and only what is drawn there is another one's.
    public SkinPicture? Find(string name, int sources = 7) => found.GetOrAdd((name, sources), _ =>
    {
        var picture = look(name, sources);
        if (shuffle == null || picture == null) return picture;
        foreach (string other in shuffle.For(name))
            if (look(other, 7) is { Handle: not null, Width: > 0, Height: > 0 } target && (BuiltIn == null || target.Width > 2)) // the built-in skins' "nothing here" is 2 px
                return picture with { Handle = target.Handle };
        return picture;
    });

    public bool Shuffled => shuffle != null;
    public bool TakesPart(string name) => shuffle?.Has(name) == true;

    // For lazer's own displays (PlayScreenSkin.cs): the pixels of the picture that takes this one's place, the same as in the play area.
    // Read again, because the scene gives its pixels away to the graphics card.
    public Picture? Replacement(string name, bool any)
    {
        if (shuffle == null) return null;
        foreach (string other in any ? shuffle.ForAny(name) : shuffle.For(name))
            if (pixels(other) is { Width: > 0, Height: > 0 } p && (BuiltIn == null || p.Width > 2)) return p;
        return null;
    }

    // The same order as look().
    private Picture? pixels(string name)
    {
        foreach (var (files, doubled) in new[] { (maps, false), (own, big) })
            foreach (string extension in extensions)
                for (int scale = doubled ? 2 : 1; scale >= 1; scale--)
                    if (files.TryGetValue(name + (scale == 2 ? "@2x" : "") + extension, out string? hash) && OriginalMap.PathOf(hash) is { } path) return PictureReader.TryRead(path, out _);
        if (BuiltIn?.Get(name) is { } made) return made.Picture;
        return ((big ? get(name + "@2x") : null) ?? get(name) ?? get(name + "@2x")) is { } data ? PictureReader.TryRead(data, out _) : null;
    }

    private SkinPicture? look(string name, int sources)
    {
        if ((sources & (int)SkinSource.Beatmap) != 0 && file(maps, name, SkinSource.Beatmap, false) is { There: true } map) return map.Picture;
        if ((sources & (int)SkinSource.User) != 0 && file(own, name, SkinSource.User, big) is { There: true } mine) return mine.Picture;
        if ((sources & (int)SkinSource.User) != 0 && BuiltIn != null && made(name) is { There: true } ours) return ours.Picture;
        return (sources & (int)SkinSource.Default) != 0 ? standard(name) : null;
    }

    public IReadOnlyList<SkinPicture> Animation(string name, string dash = "-") => animations.GetOrAdd((name, dash), _ =>
    {
        var frame = Find(name + dash + "0"); var single = Find(name);
        if (frame == null || (single != null && frame.Source < single.Source)) return single != null ? [single] : [];
        var frames = new List<SkinPicture>();
        for (int i = 1; frame != null; i++) { frames.Add(frame); frame = Find(name + dash + i, (int)frame.Source); }
        return frames;
    });

    public void Warm(double milliseconds) => store.Warm(milliseconds);
    public void Dispose() => store.Dispose();
}
