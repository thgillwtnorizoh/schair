using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using osu.Framework.Allocation;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Models;
using osu.Game.Online.API;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Scoring;
using osu.Game.Scoring;
using osu.Game.Screens.Ranking;
using osu.Game.Utils;
using Ohno.CircleGame.Gameplay;

namespace Ohno.Ruleset;

// Replays as files. The file kept with a score is a real .osr with a block of schair's own behind it, so lazer's own export
// (F2) gives a file the original can open, and schair finds every step of the play in it again.
public static class ReplayFiles
{
    private const int most_mods = 16 << 10;
    private static readonly WeakReference<OsuGame?> installed = new(null);
    private static ScoreManager? scores; private static RealmAccess? realm; private static INotificationOverlay? notices; private static OsuGame? game;

    public static void Install(OsuGame? into, ScoreManager? manager, RealmAccess? data, INotificationOverlay? overlay)
    {
        if (into == null || manager == null || data == null || installed.TryGetTarget(out var known) && known == into) return;
        installed.SetTarget(into); game = into; Use(manager, data, overlay);
        // lazer hands a dropped .osr to its own score list, which knows nothing of schair. We look first and pass the rest on.
        into.UnregisterImportHandler(manager); into.RegisterImportHandler(new Door(manager));
        ScoreModes.Follow(into.Dependencies.Get<OsuConfigManager>());
        Task.Run(() => { renewAll(manager, data); Settle(); });
        ScoreModes.Mode.BindValueChanged(_ => Task.Run(Settle));
    }

    public static void Use(ScoreManager manager, RealmAccess data, INotificationOverlay? overlay) { scores = manager; realm = data; notices = overlay; }

    // ---- the file of a play

    public static byte[] Make(ScoreInfo score, IReadOnlyList<Step> steps, Tally t)
    {
        string map = score.BeatmapInfo?.MD5Hash ?? "", player = cut(score.RealmUser.Username);
        var block = new MemoryStream();
        using (var w = new BinaryWriter(block, Encoding.UTF8, true))
        {
            foreach (string s in new[] { score.Hash, map, player, score.ModsJson }) OsrFile.text(w, s);
            w.Write(score.Date.UtcTicks); w.Write((long)Math.Max(0, t.Score)); w.Write(t.Failed);
            byte[] exact = SavedReplay.Write(steps); w.Write(exact.Length); w.Write(exact);
            w.Write(t.Standard); // files of older versions end before it
        }
        return new OsrFile
        {
            // A play the original could not repeat names no map, so that it is refused there and not judged wrongly.
            Map = score.Mods.All(stableCan) ? map : "schair-only", Player = player, Hash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(score.Hash))),
            N300 = t.N300, N100 = t.N100, N50 = t.N50, NMiss = t.NMiss, Gekis = t.Gekis, Katus = t.Katus, Score = t.Score,
            Combo = (ushort)Math.Min(t.Combo, ushort.MaxValue), Perfect = t.Perfect, Mods = (int)StableMods.Of(score.Mods), Health = t.Health,
            Date = score.Date.UtcDateTime, Frames = OsrFile.FramesOf(steps, t.Failed), Block = block.ToArray(),
        }.Write();
    }

    // Mods that only change the picture or the sound do no harm: the original plays the same presses without them.
    private static bool stableCan(Mod m) => m is OhnoTransform or PictureMod or OhnoMuted or OhnoNoScope or OhnoTouchDevice or WowMod
                                            || StableMods.Of([m]) != GameMods.None && m.UsesDefaultConfiguration;

    private static string cut(string s) => s.Length > 64 ? s[..64] : s;

    private sealed record Own(string Hash, string Map, string Player, string Mods, DateTimeOffset Date, long Score, bool Failed, byte[] Steps, long Standard);

    private static Own? own(OsrFile file)
    {
        if (file.Block == null) return null;
        try
        {
            using var r = new BinaryReader(new MemoryStream(file.Block));
            string hash = OsrFile.text(r, 64), map = OsrFile.text(r, 64), player = OsrFile.text(r, 256), mods = OsrFile.text(r, most_mods);
            long ticks = r.ReadInt64(), score = r.ReadInt64(); bool failed = r.ReadByte() != 0; int size = r.ReadInt32();
            if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigitLower) || ticks < 0 || ticks > DateTime.MaxValue.Ticks || score < 0) throw new InvalidDataException("impossible values");
            if (size < 0 || size > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException("the replay ends too early");
            byte[] steps = r.ReadBytes(size); long standard = r.BaseStream.Length - r.BaseStream.Position >= 8 ? r.ReadInt64() : -1;
            if (standard > int.MaxValue) throw new InvalidDataException("impossible values");
            return new(hash, map, player, mods, new DateTimeOffset(ticks, TimeSpan.Zero), score, failed, steps, standard);
        }
        catch (Exception e) when (e is FormatException or ArgumentException) { throw new InvalidDataException("not a schair replay", e); }
    }

    // What the player is fed: every step of a play in schair, or the frames of an original replay.
    public static List<OhnoReplayFrame> Frames(Stream from)
    {
        var head = new byte[4]; from.ReadExactly(head); from.Position -= 4;
        return BitConverter.ToUInt32(head) == SavedReplay.Magic ? SavedReplay.Read(from) : frames(OsrFile.Read(from));
    }

    private static List<OhnoReplayFrame> frames(OsrFile file)
    {
        if (own(file) is { } o) { using var steps = new MemoryStream(o.Steps); return SavedReplay.Read(steps); }
        var into = new List<OhnoReplayFrame>(); int latest = int.MinValue;
        foreach (var f in ReplayRun.Parse(file.Frames))
        {
            if (f.Time < latest) continue; // the original passes over a frame that goes back in time
            if (!float.IsFinite(f.Cursor.X) || !float.IsFinite(f.Cursor.Y) || Math.Abs((long)f.Time) > 86_400_000 || into.Count >= 5_000_000) throw new InvalidDataException("impossible frames");
            into.Add(new OhnoReplayFrame(f.Time, f.Cursor, f.Keys) { Order = into.Count }); latest = f.Time;
        }
        return into.Count > 0 ? into : throw new InvalidDataException("there is no play in this replay");
    }

    // ---- import

    private const GameMods known_mods = GameMods.NoFail | GameMods.Easy | GameMods.Hidden | GameMods.HardRock | GameMods.SuddenDeath | GameMods.DoubleTime | GameMods.Relax
                                        | GameMods.HalfTime | GameMods.Nightcore | GameMods.Flashlight | GameMods.SpunOut | GameMods.Autopilot | GameMods.Perfect | GameMods.ScoreV2;
    private const int touch_device = 4;

    private static Mod[] modsOf(int bits)
    {
        var m = (GameMods)(bits & ~touch_device);
        if ((m & ~known_mods) != 0) throw new InvalidDataException("it was played with a mod schair does not have");
        bool has(GameMods one) => (m & one) != 0;
        var into = new List<Mod>();
        if (has(GameMods.NoFail)) into.Add(new OhnoNoFail());
        if (has(GameMods.Easy)) into.Add(new OhnoEasy());
        if (has(GameMods.Hidden)) into.Add(new OhnoHidden());
        if (has(GameMods.HardRock)) into.Add(new OhnoHardRock());
        if (has(GameMods.Perfect)) into.Add(new OhnoPerfect()); else if (has(GameMods.SuddenDeath)) into.Add(new OhnoSuddenDeath());
        if (has(GameMods.Nightcore)) into.Add(new OhnoNightcore()); else if (has(GameMods.DoubleTime)) into.Add(new OhnoDoubleTime());
        if (has(GameMods.HalfTime)) into.Add(new OhnoHalfTime());
        if (has(GameMods.Relax)) into.Add(new OhnoRelax());
        if (has(GameMods.Autopilot)) into.Add(new OhnoAutopilot());
        if (has(GameMods.Flashlight)) into.Add(new OhnoFlashlight());
        if (has(GameMods.SpunOut)) into.Add(new OhnoSpunOut());
        if (has(GameMods.ScoreV2)) into.Add(new OhnoScoreV2());
        return into.ToArray();
    }

    private static Mod[] modsOf(string json, osu.Game.Rulesets.Ruleset ruleset)
    {
        if (json.Length == 0) return [];
        try
        {
            var named = JsonConvert.DeserializeObject<APIMod[]>(json) ?? [];
            if (named.Length > 32) throw new InvalidDataException("too many mods");
            var mods = named.Select(m => m.ToMod(ruleset)).ToArray();
            return mods.Any(m => m is UnknownMod) ? throw new InvalidDataException("it was played with a mod this schair does not have") : mods;
        }
        catch (Exception e) when (e is not InvalidDataException) { throw new InvalidDataException("its mods can not be read", e); }
    }

    // Adds the replay to schair's scores. Not on the update thread. The message of an InvalidDataException is meant for the player.
    public static (ScoreInfo Score, bool Known) Import(string path)
    {
        if (scores == null || realm == null) throw new InvalidOperationException("schair is not ready yet");
        if (new FileInfo(path).Length > OsrFile.MostBytes) throw new InvalidDataException("the file is too big for a replay");
        byte[] content = File.ReadAllBytes(path);
        OsrFile file; Own? o;
        try { file = OsrFile.Read(new MemoryStream(content)); o = own(file); if (file.Mode == 0) frames(file); }
        catch (EndOfStreamException) { throw new InvalidDataException("the file is damaged or cut off"); }
        if (file.Mode != 0) throw new InvalidDataException("it is of another game mode");

        string hash = o?.Hash ?? apart(Convert.ToHexStringLower(SHA256.HashData(content))), md5 = o?.Map ?? file.Map;
        if (scores.Query(s => s.Hash == hash && !s.DeletePending) is { } there) return (there, true);
        var ruleset = new OhnoRuleset(); var mods = o != null ? modsOf(o.Mods, ruleset) : modsOf(file.Mods);
        if (!ModUtils.CheckCompatibleSet(mods, out _)) throw new InvalidDataException("lazer does not allow its mods together");
        var (map, info) = realm.Run(r => (r.All<BeatmapInfo>().Where(b => b.MD5Hash == md5).AsEnumerable().FirstOrDefault(b => b.BeatmapSet?.DeletePending == false)?.Detach(),
            r.Find<RulesetInfo>(OhnoRuleset.Id)?.Detach()));
        if (map == null) throw new InvalidDataException("you don't have its map, or have another version of it");
        if (info == null) throw new InvalidDataException("lazer does not know schair yet; restart it once");

        var bits = StableMods.Of(mods); int notes, most;
        if (OriginalMap.Find(map, bits, StableMods.MirrorOf(mods), StableMods.ChangeOf(mods)) is not { } core) throw new InvalidDataException("its map can not be read");
        var session = new PlaySession(core); notes = session.Objects.Count; most = Math.Max(ScoreModes.MostCombo(session), file.Combo);
        int judged = file.N300 + file.N100 + file.N50 + file.NMiss;
        if (judged > notes) throw new InvalidDataException("its results do not fit its map");
        double accuracy = judged == 0 ? 1 : (file.N300 * 300.0 + file.N100 * 100 + file.N50 * 50) / (judged * 300.0);
        var results = new Dictionary<HitResult, int> { [HitResult.Great] = file.N300, [HitResult.Ok] = file.N100, [HitResult.Meh] = file.N50, [HitResult.Miss] = file.NMiss };
        bool failed = o?.Failed == true || judged < notes;
        var rank = ruleset.CreateScoreProcessor().RankFromScore(accuracy, results);
        foreach (var m in mods.OfType<IApplicableToScoreProcessor>()) rank = m.AdjustRank(rank, accuracy);

        long stable = file.Score > 0 ? file.Score : o?.Score ?? 0, standard = o is { Standard: >= 0 } ? o.Standard : ScoreModes.Guess(file.Combo, file.NMiss, most, accuracy, judged, notes);
        var score = new ScoreInfo(map, info, new RealmUser { Username = cut(o?.Player ?? file.Player) })
        {
            Mods = mods, Statistics = results, Accuracy = accuracy, TotalScore = ScoreModes.Shown(stable, standard, ScoreModes.Factor(mods)), LegacyTotalScore = stable, TotalScoreWithoutMods = standard, MaxCombo = file.Combo, Date = o?.Date ?? new DateTimeOffset(file.Date, TimeSpan.Zero),
            MaximumStatistics = new Dictionary<HitResult, int> { [HitResult.Great] = notes, [HitResult.LegacyComboIncrease] = Math.Max(0, most - notes) },
            Rank = failed ? ScoreRank.F : rank, Passed = !failed, Hash = hash,
        };
        var id = (scores.Import(score) ?? throw new InvalidDataException("lazer refused the score")).ID;
        realm.Write(r =>
        {
            var stored = r.Find<ScoreInfo>(id)!; stored.Hash = hash;
            using var data = new MemoryStream(content); scores.AddFile(stored, data, SavedReplay.FileName, r);
        });
        return (scores.Query(s => s.ID == id) ?? score, false);
    }

    public static Task Take(IEnumerable<string> paths)
    {
        string[] all = paths.ToArray();
        return Task.Run(() =>
        {
            foreach (string path in all)
            {
                string name = Path.GetFileName(path);
                try
                {
                    var (score, known) = Import(path);
                    notices?.Post(new SimpleNotification
                    {
                        Text = $"{(known ? "This replay is already in schair" : "Replay added to schair")}: {score.RealmUser.Username} on {score.BeatmapInfo?.Metadata.Title}. Click to see it.",
                        Activated = () => { game?.PresentScore(score); return true; },
                    });
                    Logger.Log($"schair: replay {(known ? "known" : "imported")}: {name}");
                }
                catch (Exception e)
                {
                    Logger.Log($"schair could not import {name}: {e}");
                    say($"schair can't import {name}: {(e is InvalidDataException ? e.Message : "something went wrong (see the log)")}.");
                }
            }
        });
    }

    private static void say(string text) => notices?.Post(new SimpleErrorNotification { Text = text });

    // ---- export

    private sealed record AutoPlay(ScoreInfo Score, Func<Step[]> Steps, Tally Tally);
    private static AutoPlay? auto; // the last one that Auto or "wow!" played to the end; holds nothing of the play itself

    // Without the mod Auto the file is a plain replay by the player "Auto": the original and schair then play these presses.
    // "wow!" has no presses, so its file gets those of ManyPlaces (made only when it is exported) with the results of "wow!"; schair
    // sees the mod and plays "wow!" again, the original judges a cursor that is in many places at the same moment.
    public static void Remember(string player, BeatmapInfo map, RulesetInfo rules, Mod[] mods, Func<Step[]> steps, Tally tally)
    {
        tally.Mods = StableMods.Of(mods);
        auto = new(new ScoreInfo(map, rules, new RealmUser { Username = player }) { Mods = mods, TotalScore = tally.Score, LegacyTotalScore = tally.Score, TotalScoreWithoutMods = Math.Max(0, tally.Standard), MaxCombo = tally.Combo, Date = DateTimeOffset.Now }, steps, tally);
    }

    public static bool ExportAuto()
    {
        if (auto is not { } last || game?.Dependencies.Get<Storage>() is not { } storage) return false;
        Task.Run(async () =>
        {
            try
            {
                var steps = last.Steps();
                // The same play gives the same name, so importing it twice adds one score.
                last.Score.Hash = Convert.ToHexStringLower(SHA256.HashData([.. Encoding.UTF8.GetBytes(last.Score.BeatmapInfo?.MD5Hash + last.Score.ModsJson), .. SavedReplay.Write(steps)]));
                await new AutoExporter(storage, Make(last.Score, steps, last.Tally)) { PostNotification = n => notices?.Post(n) }.ExportAsync(last.Score.ToLiveUnmanaged()).ConfigureAwait(false);
            }
            catch (Exception e) { Logger.Log($"schair could not export the replay of {last.Score.RealmUser.Username}: {e}"); say("schair could not export this replay (see the log)."); }
        });
        return true;
    }

    // lazer's own export, with its folder, file name and message, but for a score that is not in its database.
    private sealed class AutoExporter(Storage storage, byte[] file) : LegacyScoreExporter(storage)
    {
        public override void ExportToStream(ScoreInfo model, Stream to, ProgressNotification? notification, CancellationToken stop = default) => to.Write(file);
    }

    public static void ExportLast()
    {
        if (scores is not { } from || realm is not { } data) return;
        Task.Run(async () =>
        {
            try
            {
                var last = data.Run(r => ours(r).OrderByDescending(s => s.Date).AsEnumerable()
                    .FirstOrDefault(s => s.Files.Any(f => f.Filename == SavedReplay.FileName))?.Detach());
                if (auto is { } a && (last == null || a.Score.Date > last.Date) && ExportAuto()) return;
                if (last == null) { say("There is no schair replay to export yet."); return; }
                renew(last, from, data); await export(from, last).ConfigureAwait(false);
            }
            catch (Exception e) { Logger.Log($"schair could not export the replay: {e}"); say("schair could not export the replay (see the log)."); }
        });
    }

    private static IQueryable<ScoreInfo> ours(Realms.Realm r) => Realms.CollectionExtensions.Filter(r.All<ScoreInfo>(), "Ruleset.ShortName == $0 && DeletePending == false", OhnoRuleset.Id);

    // The argument is a ScoreInfo in one lazer version and an IScoreInfo in the next, so a direct call would only work in one of them.
    private static Task export(ScoreManager from, ScoreInfo score) =>
        (Task)typeof(ScoreManager).GetMethods().First(m => m.Name == "Export" && m.GetParameters() is [var one] && one.ParameterType.IsAssignableFrom(typeof(ScoreInfo))).Invoke(from, [score])!;

    // lazer's own export (F2) copies the kept file as it is, so the first version's replays are turned into .osr files once, at the start.
    // lazer names an imported score by the SHA-256 of its file and looks scores up by that name alone, whatever their ruleset:
    // the same replay taken in by osu! and by schair needs two names, or a click on schair's opens osu!'s.
    private static string apart(string fileHash) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("schair " + fileHash)));

    private static void renewAll(ScoreManager from, RealmAccess data)
    {
        try
        {
            foreach (var score in data.Run(r => ours(r).AsEnumerable()
                         .Where(s => s.Files.Any(f => f.Filename == SavedReplay.FileName)).Select(s => s.Detach()).ToList()))
            {
                try { renew(score, from, data); }
                catch (Exception e) { Logger.Log($"schair could not renew the replay of score {score.ID}: {e}"); }
            }
        }
        catch (Exception e) { Logger.Log($"schair could not look through the old replays: {e}"); }
    }

    // Scores of older versions hold only stable's number, and a longest combo that no one can reach: they get both right once. Then
    // every total is brought to what the setting asks for. Not on the update thread.
    private static readonly object settling = new();
    public static void Settle()
    {
        if (realm is not { } data) return;
        lock (settling)
            try
            {
                var maps = new Dictionary<(string, string), (int Notes, int Most)?>();
                foreach (var s in data.Run(r => ours(r).AsEnumerable().Where(s => s.LegacyTotalScore == null).Select(s => s.Detach()).ToList()))
                {
                    try { complete(s, data, maps); }
                    catch (Exception e) { Logger.Log($"schair could not complete score {s.ID}: {e}"); }
                }
                data.Write(r =>
                {
                    foreach (var s in ours(r).ToList())
                        if (s.LegacyTotalScore is { } stable && ScoreModes.Shown(stable, s.TotalScoreWithoutMods, ScoreModes.Factor(s.Mods)) is var shown && shown != s.TotalScore) s.TotalScore = shown;
                });
            }
            catch (Exception e) { Logger.Log($"schair could not bring its scores to the display mode: {e}"); }
    }

    private static void complete(ScoreInfo s, RealmAccess data, Dictionary<(string, string), (int Notes, int Most)?> maps)
    {
        if (s.BeatmapInfo is not { } map) return;
        if (!maps.TryGetValue((map.Hash, s.ModsJson), out var known))
            maps[(map.Hash, s.ModsJson)] = known = OriginalMap.Find(map, StableMods.Of(s.Mods), StableMods.MirrorOf(s.Mods), StableMods.ChangeOf(s.Mods)) is { } core
                && new PlaySession(core) is var session ? (session.Objects.Count, ScoreModes.MostCombo(session)) : null;
        if (known is not { } k) return; // the map is gone
        int most = Math.Max(k.Most, s.MaxCombo), misses = s.Statistics.GetValueOrDefault(HitResult.Miss);
        int judged = misses + s.Statistics.GetValueOrDefault(HitResult.Great) + s.Statistics.GetValueOrDefault(HitResult.Ok) + s.Statistics.GetValueOrDefault(HitResult.Meh);
        long standard = ScoreModes.Guess(s.MaxCombo, misses, most, s.Accuracy, judged, k.Notes);
        data.Write(r =>
        {
            if (r.Find<ScoreInfo>(s.ID) is not { LegacyTotalScore: null } stored) return;
            stored.LegacyTotalScore = stored.TotalScore; stored.TotalScoreWithoutMods = standard;
            var longest = new Dictionary<HitResult, int>(s.MaximumStatistics) { [HitResult.LegacyComboIncrease] = Math.Max(0, most - k.Notes) };
            stored.MaximumStatistics = longest; stored.MaximumStatisticsJson = JsonConvert.SerializeObject(longest);
        });
    }

    // Replays of the first version are no .osr yet; replays from stable were once named like lazer's own import of them.
    private static void renew(ScoreInfo score, ScoreManager from, RealmAccess data)
    {
        string content = score.Files.First(f => f.Filename == SavedReplay.FileName).File.Hash;
        if (score.Hash == content) { data.Write(r => r.Find<ScoreInfo>(score.ID)!.Hash = apart(content)); score.Hash = apart(content); }
        if (OriginalMap.PathOf(score.Files.First(f => f.Filename == SavedReplay.FileName).File.Hash) is not { } path) return;
        List<OhnoReplayFrame> old;
        using (var s = File.OpenRead(path))
        {
            var head = new byte[4]; s.ReadExactly(head); s.Position = 0;
            if (BitConverter.ToUInt32(head) != SavedReplay.Magic)
            {
                // Older versions made lazer store the score with the mods counted twice (0 with Relax); the file has the right one.
                long right = OsrFile.ScoreIn(s);
                if (right > 0 && right != (score.LegacyTotalScore ?? score.TotalScore))
                    data.Write(r => { var stored = r.Find<ScoreInfo>(score.ID)!; if (stored.LegacyTotalScore != null) stored.LegacyTotalScore = right; else stored.TotalScore = right; });
                return;
            }
            old = SavedReplay.Read(s);
        }
        data.Write(r =>
        {
            var stored = r.Find<ScoreInfo>(score.ID)!;
            using var file = new MemoryStream(Make(stored, old.Where(f => f.Exact != null).Select(f => f.Exact!.Value).ToArray(), Tally.Of(stored)));
            from.ReplaceFile(stored.Files.First(f => f.Filename == SavedReplay.FileName), file, r);
        });
    }

    // ---- files dropped on the window

    private sealed class Door(ScoreManager lazer) : ICanAcceptFiles
    {
        public IEnumerable<string> HandledExtensions => lazer.HandledExtensions;

        public Task Import(params string[] paths)
        {
            if (ReplayBox.OnScreen) return Task.CompletedTask; // the box takes them
            var ours = paths.Where(isOurs).ToArray(); var rest = paths.Except(ours).ToArray();
            return Task.WhenAll(ours.Length > 0 ? Take(ours) : Task.CompletedTask, rest.Length > 0 ? lazer.Import(rest) : Task.CompletedTask);
        }

        public Task Import(ImportTask[] tasks, ImportParameters parameters = default) => lazer.Import(tasks, parameters);

        private static bool isOurs(string path)
        {
            try { using var s = File.OpenRead(path); return OsrFile.Read(s).Block != null; }
            catch (Exception) { return false; } // lazer says what is wrong with it
        }
    }
}

// The box in schair's settings: click to choose a replay, or drop one on the window while the box is in view.
public partial class ReplayBox : FormFileSelector, ICanAcceptFiles
{
    private static ReplayBox? newest;
    public static bool OnScreen => newest is { IsDisposed: false, IsLoaded: true } b && b.FindClosestParent<SettingsPanel>() is { } panel
                                   && panel.State.Value == Visibility.Visible && panel.ScreenSpaceDrawQuad.AABBFloat.IntersectsWith(b.ScreenSpaceDrawQuad.AABBFloat);

    public ReplayBox() : base(".osr")
    {
        Caption = "Import a replay"; PlaceholderText = "Click to choose, or drop an .osr file here";
        HintText = "Takes replays exported from schair and replays from osu!stable. You need the same map.";
    }

    protected override void LoadComplete()
    {
        base.LoadComplete(); newest = this;
        Current.BindValueChanged(chosen =>
        {
            if (chosen.NewValue is not { } file) return;
            ReplayFiles.Take([file.FullName]); Schedule(() => Current.Value = null);
        });
    }

    Task ICanAcceptFiles.Import(params string[] paths) => OnScreen ? ReplayFiles.Take(paths) : Task.CompletedTask;
}
