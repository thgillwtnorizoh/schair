using osu.Game.Database;
using Ohno.CircleGame.Gameplay;
using Ohno.Game.Audio;
using Ohno.Sounds;
using osu.Framework.Audio;
using osu.Framework.IO.Stores;
using osu.Game.Beatmaps;
using osu.Game.IO;
using osu.Game.Skinning;
using CoreMap = Ohno.CircleGame.Gameplay.Beatmap;

namespace Ohno.Ruleset;

// stable's hit sounds inside lazer: schair's own rules and voices (PlaySounds), fed from lazer's file store. Files of strangers
// pass SoundGate. What map and skin leave out comes from the classic sounds inside lazer.
public sealed class LazerSounds : IDisposable
{
    // Names of a map's or skin's files; lazer keeps the files themselves under their hashes.
    private sealed class Files(IEnumerable<(string Name, string Hash)> list) : ISampleFiles
    {
        private readonly Dictionary<string, string> hashes = make(list);
        private static Dictionary<string, string> make(IEnumerable<(string Name, string Hash)> list)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, hash) in list) d[name.Replace('\\', '/')] = hash;
            return d;
        }
        public IEnumerable<string> Names => hashes.Keys;
        public bool Any => hashes.Count > 0;
        public bool Exists(string name) => hashes.ContainsKey(name.Replace('\\', '/'));
        public byte[]? Read(string name) => !hashes.TryGetValue(name.Replace('\\', '/'), out string? hash) ? null : OriginalMap.PathOf(hash) is { } path ? SoundGate.Raw(path, out _) ?? [] : [];
    }

    private static readonly string[] endings = [".wav", ".mp3", ".ogg"];

    private sealed class Classic(IResourceStore<byte[]> store, string[] first) : IDefaultSamples
    {
        private readonly string[] folders = [.. first, "Skins/Legacy/", "Samples/Gameplay/"];
        public IEnumerable<string> Names()
        {
            var all = store.GetAvailableResources().Select(n => n.Replace('\\', '/')).ToArray();
            return folders.SelectMany(f => Shuffle.Names(all, f, endings));
        }
        public byte[]? Ui(string key) => null;
        public byte[]? Gameplay(string key)
        {
            foreach (string folder in folders)
                foreach (string ext in endings)
                    if (store.Get(folder + key + ext) is { Length: > 0 } data) return data;
            return null;
        }
    }

    public PlaySounds Hits { get; }
    public Func<string, IEnumerable<(string, byte[])>>? Swap { get; } // null without "Randomize sound"
    private readonly AudioManager audio;
    private readonly int comboBreak;
    private readonly Func<double> loudness; // the ruleset's own volume, which the mod Muted turns down
    private int volume;

    private int wanted => (int)Math.Round(Math.Clamp(audio.AggregateVolume.Value * audio.VolumeSample.Value * loudness(), 0, 1) * 100);

    public LazerSounds(Func<double> loudness, CoreMap map, BeatmapInfo info, SkinManager manager, Live<SkinInfo> chosen, AudioManager audio, bool layered, bool mapSounds, int? seed = null)
    {
        this.audio = audio; this.loudness = loudness; volume = wanted;
        List<(string, string)> own = [];
        chosen.PerformRead(s => { foreach (var f in s.Files) own.Add((f.Filename, f.File.Hash)); });
        var skin = new Files(own); var classic = new Classic(((IStorageResourceProvider)manager).Resources, BuiltInSkin.SoundFolders(chosen.PerformRead(s => s.InstantiationInfo)));
        var folder = new Files(info.BeatmapSet?.Files.Select(f => (f.Filename, f.File.Hash)).ToArray() ?? []);
        Swap = seed is { } number ? swap(skin, classic, number) : null;
        Hits = new PlaySounds(map, folder, skin.Any ? skin : null, classic, layered, mapSounds, volume, 100, Swap);
        if (Hits.Own.TryGetValue("combobreak", out comboBreak)) return;
        foreach (string ext in new[] { ".wav", ".mp3", ".ogg" })
            if (skin.Read("combobreak" + ext) is { } file) { comboBreak = Hits.Samples.Load(new("combobreak" + ext, file, SampleOrigin.Skin, SampleLoadMode.SkinFile)); return; }
        comboBreak = classic.Gameplay("combobreak") is { } data ? Hits.Samples.Load(new("combobreak", data, SampleOrigin.Default, SampleLoadMode.EmbeddedBytes)) : 0;
    }

    // "Randomize sound": the sounds to try in place of one of the skin's or the classic ones. Music and the map's own sounds take no part.
    private static Func<string, IEnumerable<(string, byte[])>> swap(Files skin, Classic classic, int seed)
    {
        var shuffle = new Shuffle(classic.Names().Concat(Shuffle.Names(skin.Names, "", endings)).Where(n => !n.StartsWith("bgm_", StringComparison.OrdinalIgnoreCase)), seed);
        return name => others(name);
        IEnumerable<(string, byte[])> others(string name)
        {
            foreach (string other in shuffle.For(name))
                if ((endings.Select(e => skin.Read(other + e)).FirstOrDefault(d => d != null) ?? classic.Gameplay(other)) is { Length: > 0 } data) yield return (other, data);
        }
    }

    public void ComboBroken(int combo) { if (combo > 20 && !Hits.Muted) Hits.PlayOwn(comboBreak, volume / 100f); }

    // Before and after the rules' frame.
    public void Begin(int now, bool muted)
    {
        if (muted != Hits.Muted) { if (muted) Hits.Silence(); Hits.Muted = muted; GameSamples.Heard?.Invoke(muted ? "muted" : "unmuted"); }
        if (wanted != volume) Hits.SetVolume(volume = wanted, 100);
        Hits.Clock(now);
    }
    public void End() => Hits.Flush();

    public void Dispose() { Hits.Silence(); Hits.Dispose(); }
}
