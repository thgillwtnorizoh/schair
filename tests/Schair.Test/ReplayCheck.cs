using System.Globalization;
using Ohno.CircleGame.Gameplay;

namespace Ohno.Ruleset.Test;

/// <summary>
/// Plays replays that osu! stable recorded and compares what comes out with what stable wrote into the same file.
/// The expected values come only from stable, never from schair. The text files are made by tools/osr_info.py --dump;
/// tests/replays.sh runs all of it.
/// </summary>
static class ReplayCheck
{
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    /// <summary>Counts, score, combo and health curve of every pair of map and replay. <paramref name="gap"/>: milliseconds between two game frames where the replay holds none.</summary>
    public static int Run(string[] pairs, int gap)
    {
        int pass = 0, fail = 0;
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            var lines = File.ReadAllLines(pairs[i + 1]);
            var want = lines[0].Split(' ').Select(q => q.Split('=')).ToDictionary(q => q[0], q => int.Parse(q[1], IC));
            var play = new PlaySession(Beatmap.LoadForPlay(pairs[i], (GameMods)want["mods"]));
            var view = new HealthLog(play); play.View = view;
            ReplayRun.Play(play, ReplayRun.Parse(lines[1]), gap);

            var l = play.Ledger;
            var have = new Dictionary<string, int> { ["n300"] = l.N300, ["n100"] = l.N100, ["n50"] = l.N50, ["miss"] = l.NMiss, ["geki"] = play.Gekis, ["katu"] = play.Katus, ["score"] = l.Score, ["combo"] = l.MaximumCombo };
            string text = string.Join(" ", have.Select(q => want[q.Key] == q.Value ? $"{q.Key}={q.Value}" : $"{q.Key}={q.Value}(stable {want[q.Key]})"));

            // Stable notes its health after finished notes, at most every 2 s, as a share of the health it calibrated for that note, with two digits.
            var stored = lines[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(q => q.Split('|')).Select(q => (Time: int.Parse(q[0], IC), Health: double.Parse(q[1], IC))).ToList();
            int points = 0, off = 0;
            foreach (var (time, health) in stored)
            {
                var near = view.Health.Where(h => Math.Abs(h.Time - time) <= 20).ToList();
                if (near.Count == 0) continue;
                points++;
                if (!near.Any(h => Math.Abs(h.Share - health) <= 0.0075)) off++;
            }
            text += $" health {points - off}/{points}";

            // schair's own list, thinned by stable's rule (first, last, and more than 2 s after the one before), must have the same entries.
            var kept = new List<(int Time, float Health)>();
            for (int k = 0; k < play.HealthCurve.Count; k++)
                if (k == 0 || k == play.HealthCurve.Count - 1 || play.HealthCurve[k].Time - kept[^1].Time > 2000) kept.Add(play.HealthCurve[k]);
            int equal = stored.Zip(kept).Count(q => Math.Abs(q.First.Time - q.Second.Time) <= 20 && Math.Abs(q.First.Health - q.Second.Health) <= 0.0075);
            text += $" curve {equal}/{stored.Count}" + (kept.Count == stored.Count ? "" : $"(has {kept.Count})");

            bool same = off == 0 && equal == stored.Count && kept.Count == stored.Count && have.All(q => want[q.Key] == q.Value);
            if (same) pass++; else fail++;
            Console.WriteLine($"{(same ? "ok  " : "FAIL")} {Path.GetFileName(pairs[i + 1])} mods {want["mods"]}: {text}{(play.HealthProblem is { } p ? " | " + p : "")}");
        }
        Console.WriteLine($"replays: pass {pass}, fail {fail}");
        return fail == 0 && pass > 0 ? 0 : 1;
    }

    /// <summary>A replay of stable's Autopilot holds where stable itself moved the cursor. Compared with schair's movement at the same times.</summary>
    public static int Autopilot(string map, string replay)
    {
        var lines = File.ReadAllLines(replay); int mods = int.Parse(lines[0].Split(' ')[0]["mods=".Length..], IC);
        var play = new PlaySession(Beatmap.LoadForPlay(map, (GameMods)mods)); var mine = AutoPlay.Frames(play); var theirs = ReplayRun.Parse(lines[1]);
        int n = 0, close = 0, at = 0; double worst = 0;
        foreach (var f in theirs)
        {
            if (f.Time < play.Objects[0].Start - 1500 || f.Time > play.LastEnd) continue;
            // A stored frame has whole milliseconds, which hides up to one of movement, so the nearest of three moments counts.
            double best = double.MaxValue;
            foreach (int t in new[] { f.Time - 1, f.Time, f.Time + 1 })
            {
                while (at > 0 && mine[at].Time > t) at--;
                while (at + 1 < mine.Count && mine[at + 1].Time <= t) at++;
                var (a, b) = (mine[at], mine[Math.Min(at + 1, mine.Count - 1)]);
                var p = System.Numerics.Vector2.Lerp(a.Cursor, b.Cursor, b.Time > a.Time ? (t - a.Time) / (float)(b.Time - a.Time) : 0);
                best = Math.Min(best, (p - f.Cursor).Length());
            }
            n++; if (best <= 1) close++;
            worst = Math.Max(worst, best);
        }
        Console.WriteLine($"autopilot: {close} of {n} places within 1 unit, worst {worst:0.00}");
        return n > 1000 && close == n ? 0 : 1;
    }

    sealed class HealthLog(PlaySession play) : IPlayView
    {
        public readonly List<(int Time, double Share)> Health = [];
        public void Settled(PlayObject o) { if (play.Health is { } h) Health.Add((play.Now, Math.Min(1, h.State.H / h.Calibration.Snapshots[o.Index]))); }
        public void HeadJudged(PlayObject o, bool hit) { }
        public void Judged(PlayObject o, string name, int points) { }
        public void Shaken(PlayObject o) { }
        public void TrackingChanged(PlayObject o, bool tracking) { }
        public void TickPassed(PlayObject o, int time) { }
        public void SpinnerMoved(PlayObject o, float turned) { }
        public void SpinnerBonus(PlayObject o, int points) { }
        public void ComboBroken(int combo) { }
        public void HealthGained(double target) { }
    }
}
