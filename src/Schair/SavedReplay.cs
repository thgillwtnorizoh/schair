using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Database;
using osu.Game.Models;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osu.Game.Rulesets.Scoring;
using Ohno.CircleGame.Gameplay;

namespace Ohno.Ruleset;

// One call of the rules in a player's own play: everything they were given. Buttons as stable's replays have them: 1 and 2 = left
// and right by whatever key, 4 and 8 = it was the keyboard, 16 = smoke. The rules see only the first two.
public readonly record struct Step(int Time, Vector2 Cursor, int Buttons, bool Sample, double Elapsed)
{
    public bool Changed { get; init; } // this step changed the score: the original stores a frame then
}

// The results of a play as a replay file names them.
public sealed class Tally
{
    public ushort N300, N100, N50, NMiss, Gekis, Katus; public int Score, Combo; public bool Perfect, Failed; public GameMods Mods; public int MostCombo;
    public long Standard = -1; // lazer's standardised score without mods; -1: not known
   
    private IReadOnlyList<(int Time, float Health)> health = [];

    public void Follow(PlaySession s)
    {
        var l = s.Ledger; N300 = l.N300; N100 = l.N100; N50 = l.N50; NMiss = l.NMiss; Gekis = (ushort)s.Gekis; Katus = (ushort)s.Katus;
        Score = l.Score; Combo = l.MaximumCombo; Perfect = s.Perfect; Failed = s.Failed; Mods = s.Mods; MostCombo = ScoreModes.MostCombo(s); Standard = ScoreModes.Standard(l, MostCombo, s.Objects.Count); health = s.HealthCurve;
    }

    public Tally Copy() { var c = (Tally)MemberwiseClone(); c.health = health.ToArray(); return c; }

    public string Health => string.Concat(health.Select(h => FormattableString.Invariant($"{h.Time}|{h.Health},")));

    public static Tally Of(ScoreInfo s) => new()
    {
        N300 = count(s, HitResult.Great), N100 = count(s, HitResult.Ok), N50 = count(s, HitResult.Meh), NMiss = count(s, HitResult.Miss),
        Score = (int)Math.Clamp(s.LegacyTotalScore ?? s.TotalScore, 0, int.MaxValue), Combo = s.MaxCombo, Failed = s.Rank == ScoreRank.F, Mods = StableMods.Of(s.Mods), Standard = s.LegacyTotalScore != null ? s.TotalScoreWithoutMods : -1,
    };
    private static ushort count(ScoreInfo s, HitResult r) => (ushort)Math.Clamp(s.Statistics.GetValueOrDefault(r), 0, ushort.MaxValue);
}

// lazer writes replay files only for its own four rulesets. So a play is kept as a file of our own (ReplayFiles), attached to the
// score in lazer's database: it goes when the score goes. The rules get the same steps again, so a replay is the same play.
public static class SavedReplay
{
    // Not .osr: lazer would read that as one of its own.
    public const string FileName = "schair.replay";
    public const uint Magic = 0x31524353; // "SCR1"
    private const int most = 5_000_000;

    public static byte[] Write(IReadOnlyList<Step> steps)
    {
        var into = new MemoryStream();
        using (var w = new BinaryWriter(into, System.Text.Encoding.UTF8, true)) { w.Write(Magic); w.Write(steps.Count); }
        using (var w = new BinaryWriter(new BufferedStream(new DeflateStream(into, CompressionLevel.Optimal, true), 1 << 16)))
            foreach (var s in steps) { w.Write(s.Time); w.Write(s.Cursor.X); w.Write(s.Cursor.Y); w.Write((byte)(s.Buttons & 3 | (s.Sample ? 4 : 0) | (s.Buttons & 28) << 1)); w.Write(s.Elapsed); }
        return into.ToArray();
    }

    // The file may come from a stranger: every value is checked, and nothing is set aside for steps that are not there.
    public static List<OhnoReplayFrame> Read(Stream from)
    {
        int count;
        using (var r = new BinaryReader(from, System.Text.Encoding.UTF8, true))
        {
            if (r.ReadUInt32() != Magic) throw new InvalidDataException("not a schair replay");
            if ((count = r.ReadInt32()) is < 0 or > most) throw new InvalidDataException("impossible length");
        }
        var frames = new List<OhnoReplayFrame>(); int latest = int.MinValue;
        using var data = new BinaryReader(new BufferedStream(new DeflateStream(from, CompressionMode.Decompress, true), 1 << 16));
        for (int i = 0; i < count; i++)
        {
            var s = new Step(data.ReadInt32(), new Vector2(data.ReadSingle(), data.ReadSingle()), data.ReadByte(), false, data.ReadDouble());
            if (s.Time < latest || Math.Abs((long)s.Time) > 1_000_000_000 || !(Math.Abs(s.Cursor.X) < 1e6f) || !(Math.Abs(s.Cursor.Y) < 1e6f) || s.Buttons > 63 || !(s.Elapsed is >= 0 and < 1e7)) throw new InvalidDataException($"impossible step {i}");
            latest = s.Time;
            int keys = s.Buttons & 3 | s.Buttons >> 1 & 28;
            frames.Add(new OhnoReplayFrame(s.Time, s.Cursor, keys) { Exact = s with { Buttons = keys, Sample = (s.Buttons & 4) != 0 }, Order = i });
        }
        return frames;
    }

    public static List<OhnoReplayFrame>? Of(ScoreInfo score)
    {
        if (score.Files.FirstOrDefault(f => f.Filename == FileName) is not { } file || OriginalMap.PathOf(file.File.Hash) is not { } path) return null;
        try { using var from = File.OpenRead(path); return ReplayFiles.Frames(from); }
        catch (Exception e) { Logger.Log($"schair could not read this replay: {e.Message}", level: LogLevel.Important); return null; }
    }

    // lazer stores a score of a foreign ruleset without any replay, at a moment it does not tell. So the newest play waits here
    // until its score shows up in the database, also after the play's screen is gone. Only the steps are held, not the play.
    private static IDisposable? waiting;
    private static Pending? pending;
    private sealed record Pending(ScoreInfo Score, string Hash, IReadOnlyList<Step> Steps, Tally Tally, RealmAccess Realm, Storage Storage);

    // A failed play is stored only when the player asks for its replay, and is exported in the same moment, too early for the way
    // below. So the file goes in before lazer stores the score, which it does with a copy of the score it filled during the play.
    public static void Attach(ScoreInfo score)
    {
        if (pending is not { } p || score.Hash != p.Hash || ReferenceEquals(score, p.Score) || score.Files.Any(f => f.Filename == FileName)) return;
        try
        {
            byte[] file = ReplayFiles.Make(score, p.Steps.ToArray(), p.Tally.Copy());
            using var data = new MemoryStream(file);
            var stored = p.Realm.Run(r => new RealmFileStore(p.Realm, p.Storage).Add(data, r, addToRealm: false));
            score.Files.Add(new RealmNamedFileUsage(stored, FileName));
            Logger.Log($"schair: replay of a failed play saved, {p.Steps.Count} steps, {file.Length / 1024} KB");
        }
        catch (Exception e) { Logger.Log("schair could not save the replay: " + e, level: LogLevel.Important); }
    }

    // On the update thread. The score's hash is how it is found again; lazer keeps it, and needs one to offer "watch replay".
    public static void Await(ScoreInfo score, IReadOnlyList<Step> steps, Tally tally, RealmAccess realm, ScoreManager scores, Storage storage)
    {
        waiting?.Dispose();
        string hash = score.Hash = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)); bool found = false;
        pending = new(score, hash, steps, tally, realm, storage);
        waiting = realm.RegisterForNotifications(r => r.All<ScoreInfo>().Where(s => s.Hash == hash), (there, _) =>
        {
            if (found || there.Count == 0) return;
            found = true; var id = there[0].ID; var played = steps.ToArray(); var came = tally.Copy();
            realm.WriteAsync(r =>
            {
                if (r.Find<ScoreInfo>(id) is not { } stored || stored.Files.Any(f => f.Filename == FileName)) return;
                byte[] file = ReplayFiles.Make(stored, played, came);
                using var data = new MemoryStream(file); scores.AddFile(stored, data, FileName, r);
                Logger.Log($"schair: replay saved, {played.Length} steps, {file.Length / 1024} KB");
            }).ContinueWith(t => Logger.Log("schair could not save the replay: " + t.Exception?.GetBaseException(), level: LogLevel.Important), TaskContinuationOptions.OnlyOnFaulted);
        });
    }
}

// lazer asks for a recorder; the play keeps its steps itself.
public partial class SilentRecorder : ReplayRecorder { public override void RecordFrame(bool important) { } }
