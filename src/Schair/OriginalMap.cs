using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using Ohno.CircleGame.Gameplay;
using CoreMap = Ohno.CircleGame.Gameplay.Beatmap;

namespace Ohno.Ruleset;

// lazer's own reader drops every line with a number over 131072 before a ruleset sees the map. The untouched .osu file is
// still in lazer's file store, named after its hash, so schair's reader opens that one instead.
public static class OriginalMap
{
    private static Storage? files;
    private static (string Hash, GameMods Mods, MirrorType? Mirror, MapChange? Change, WeakReference<CoreMap> Map)? last;
    private static readonly Lock gate = new();

    // A ruleset gets no access to lazer's services until a drawable of it is loaded; the first one is its icon.
    public static void UseStorage(Storage storage) => files ??= storage.GetStorageForDirectory("files");

    // Where lazer keeps a file, or null.
    public static string? PathOf(string hash)
    {
        if (files == null || hash.Length < 3) return null;
        string path = files.GetFullPath(Path.Combine(hash[..1], hash[..2], hash));
        return File.Exists(path) ? path : null;
    }

    // One map at a time, and only for as long as a play holds it; a retry usually still finds it.
    public static CoreMap? Find(BeatmapInfo info, GameMods mods, MirrorType? mirror, MapChange? change)
    {
        lock (gate)
        {
            if (last is { } kept && kept.Hash == info.Hash && kept.Mods == mods && kept.Mirror == mirror && kept.Change == change && kept.Map.TryGetTarget(out var known)) return known;
            last = null;
            if (PathOf(info.Hash) is not { } path) return null;
            try
            {
                var map = CoreMap.LoadForPlay(path, mods, flipX: mirror is MirrorType.Horizontal or MirrorType.Both, flipY: mirror is MirrorType.Vertical or MirrorType.Both, change: change);
                last = (info.Hash, mods, mirror, change, new WeakReference<CoreMap>(map));
                return map;
            }
            catch (Exception e) { Logger.Log($"schair could not read the original map file: {e.Message}", level: LogLevel.Important); return null; }
        }
    }
}
