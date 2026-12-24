using Ohno.CircleGame.Gameplay;
using Ohno.Ruleset;
using osu.Framework.Bindables;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Judgements;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;
using LazerRuleset = osu.Game.Rulesets.Ruleset;
using Mod = osu.Game.Rulesets.Mods.Mod;

// <file.osu> health: "oh lazer"'s health beside lazer's own processor for osu! (from osu.Game.Rulesets.Osu.dll beside this program),
// and who may fail with it. No window.
public static class HealthTest
{
    // <file.osu> ticks: the parts of every slider in stable and in lazer, and those Auto loses
    public static int Ticks(string file)
    {
        var rules = (LazerRuleset)Activator.CreateInstance(System.Reflection.Assembly.Load("osu.Game.Rulesets.Osu").GetType("osu.Game.Rulesets.Osu.OsuRuleset")!)!;
        var theirs = new FlatWorkingBeatmap(file).GetPlayableBeatmap(rules.RulesetInfo, []).HitObjects;
        var map = Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(file, 0); var play = new PlaySession(map);
        ReplayRun.Play(play, AutoPlay.Frames(new(map)));
        Console.WriteLine($"  Auto: {play.Ledger.N300}/{play.Ledger.N100}/{play.Ledger.N50}/{play.Ledger.NMiss}, failed {play.Failed}, stopped at {play.Now} of {play.LastEnd}");
        int shown = 0, more = 0, fewer = 0;
        foreach (var s in play.Objects.Where(o => o.Slider != null))
        {
            var own = s.Slider!.Definition; var other = theirs.FirstOrDefault(t => Math.Abs(t.StartTime - s.Start) < 1 && t is osu.Game.Rulesets.Objects.Types.IHasDuration);
            int ticks = own.Checkpoints.Count(c => c.Kind == SliderCheckpointKind.Interior), lazerTicks = other?.NestedHitObjects.Count(n => n.GetType().Name == "SliderTick") ?? -1;
            if (ticks > lazerTicks) more++; else if (ticks < lazerTicks) fewer++;
            if (ticks == lazerTicks && s.Slider.FailedCheckpoints == 0 || shown++ >= 30) continue;
            Console.WriteLine($"  {s.Start}: length {own.PixelLength:0} x{own.Traversals}, stable {own.EndTime - s.Start} ms {ticks} ticks, lazer {(other?.GetEndTime() ?? 0) - s.Start:0} ms {lazerTicks} ticks; Auto: head {s.Slider.Head.Result}, {s.Slider.SuccessfulCheckpoints} parts got, {s.Slider.FailedCheckpoints} lost of {own.Checkpoints.Count}");
        }
        Console.WriteLine($"  {more} sliders with more ticks than lazer, {fewer} with fewer"); return 0;
    }

    public static int Run(string file)
    {
        int wrong = 0; bool dies = false; Console.WriteLine(Path.GetFileName(file));
        foreach (bool head in new[] { true, false })
            foreach (bool miss in new[] { false, true })
            {
                var theirs = lazer(file, head, miss, out double? theirFail);
                var (play, fail) = ours(file, $"HeadAccuracy={head}", [], miss);
                if (miss && head) dies = theirFail != null;
                double most = 0; int at = 0, count = 0;
                foreach (var (time, value) in play.HealthCurve)
                {
                    if (fail != null && time >= fail || theirFail != null && time >= theirFail) break;
                    // the results of one moment come in another order in the two games: take the nearest value around it
                    double away = theirs.Where(x => Math.Abs(x.Time - time) <= 20).Select(x => Math.Abs(x.Value - value)).DefaultIfEmpty(double.NaN).Min();
                    if (double.IsNaN(away)) continue;
                    count++; if (away > most) { most = away; at = time; }
                }
                bool good = most < 0.02 && (fail == null) == (theirFail == null) && Math.Abs((fail ?? 0) - (theirFail ?? 0)) <= 20; if (!good) wrong++;
                Console.WriteLine($"  {(good ? "ok " : "BAD")} head accuracy {head,-5} {(miss ? "all missed" : "perfect   ")}: {count} values, furthest apart {most:0.0000} at {at}; lowest {(play.HealthCurve.Count > 0 ? play.HealthCurve.Min(h => h.Item2) : 1):0.000} / lazer {theirs.Min(x => x.Value):0.000}; fails at {fail?.ToString() ?? "never"} / lazer {theirFail?.ToString("0") ?? "never"}");
            }
        foreach (bool head in new[] { true, false })
        {
            double most = mixed(file, head, out int count); bool good = most < 1e-9; if (!good) wrong++;
            Console.WriteLine($"  {(good ? "ok " : "BAD")} head accuracy {head,-5} random results without drain: {count} values, furthest apart {most:0.0000000}");
        }
        // no input at all: who fails?
        foreach (var (code, on, expected) in new[] { ("RX", true, dies), ("AP", true, dies), ("RX", false, false), ("AP", false, false), ("NF", true, false) })
        {
            var (_, fail) = ours(file, $"LazerHealth={on}", [code], true);
            bool good = (fail != null) == expected; if (!good) wrong++;
            Console.WriteLine($"  {(good ? "ok " : "BAD")} {code} lazer health {on,-5} no input: fails at {fail?.ToString() ?? "never"}");
        }
        foreach (string code in new[] { "RX", "AP" })
        {
            var (play, fail) = ours(file, "", [code], false); if (fail != null) wrong++;
            Console.WriteLine($"  {(fail == null ? "ok " : "BAD")} {code} lazer health True  Auto's play: fails at {fail?.ToString() ?? "never"}, {play.Ledger.N300}/{play.Ledger.N100}/{play.Ledger.N50}/{play.Ledger.NMiss}");
        }
        Console.WriteLine($"  wrong: {wrong}"); return wrong;
    }

    private static (PlaySession, int?) ours(string file, string values, string[] codes, bool miss)
    {
        var all = new OhnoRuleset().CreateAllMods().ToArray(); var mods = codes.Append("OL").Select(c => all.First(m => m.Acronym == c).DeepClone()).ToArray();
        foreach (var pair in values.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(v => v.Split('=')))
            ((IParseable)mods[^1].GetType().GetProperty(pair[0])!.GetValue(mods[^1])!).Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture);
        var map = Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(file, StableMods.Of(mods), change: StableMods.ChangeOf(mods));
        var frames = miss ? [] : AutoPlay.Frames(new(map)); if (codes.Contains("RX") && !miss) frames = early(new(map), frames); var play = new PlaySession(map); int? failed = null;
        if (miss) for (int t = play.Objects[0].Start - 1000; t < play.LastEnd + 1000 && failed == null; t += 2) { play.Frame(t, new(-400, -400), 0, true, 2); if (play.Failed) failed = t; }
        else { ReplayRun.Play(play, frames); if (play.Failed) failed = play.Now; }
        return (play, failed);
    }

    // Relax clicks at the end of a frame. A slider of 0 ms is over in the frame it starts in, so for Relax the cursor must be there before.
    private static List<ReplayFrame> early(PlaySession play, IReadOnlyList<ReplayFrame> auto)
    {
        const int ahead = 20; var starts = play.Objects.Where(o => o.Spinner == null).ToArray(); var all = new List<ReplayFrame>(); int k = 0;
        foreach (var f in auto)
        {
            while (k < starts.Length && starts[k].Start < f.Time) k++;
            if (k == starts.Length || starts[k].Start - ahead > f.Time) all.Add(f);
        }
        foreach (var o in starts) { all.Add(new(o.Start - ahead, o.Position, 0)); all.Add(new(o.Start, o.Position, 0)); }
        return [.. all.OrderBy(f => f.Time)];
    }

    // The same random results given to both, note by note.
    private static double mixed(string file, bool head, out int count)
    {
        var rules = (LazerRuleset)Activator.CreateInstance(System.Reflection.Assembly.Load("osu.Game.Rulesets.Osu").GetType("osu.Game.Rulesets.Osu.OsuRuleset")!)!;
        var map = new FlatWorkingBeatmap(file).GetPlayableBeatmap(rules.RulesetInfo, head ? [] : [rules.CreateAllMods().First(m => m.Acronym == "CL")]);
        var random = new Random(1); double most = 0; count = 0;
        var notes = new PlaySession(Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(file, 0)).Objects;
        for (int round = 0; round < 50; round++)
        {
            using var theirs = rules.CreateHealthProcessor(0); theirs.ApplyBeatmap(map);
            var own = new LazerHealth(map.Difficulty.DrainRate, notes, [], head);
            foreach (var o in map.HitObjects)
                foreach (var part in o.NestedHitObjects.Append(o))
                {
                    var best = part.Judgement.MaxResult; bool whole = part == o;
                    HitResult[] some = best == HitResult.Great ? [HitResult.Great, HitResult.Great, HitResult.Great, HitResult.Ok, HitResult.Meh, HitResult.Miss] : [best, best, best, part.Judgement.MinResult];
                    var r = some[random.Next(some.Length)];
                    theirs.ApplyResult(new JudgementResult(part, part.Judgement) { Type = r });
                    string kind = part.GetType().Name; bool tick = kind == "SliderTick";
                    var ours = r switch
                    {
                        HitResult.Great => HealthResult.Great, HitResult.Ok => HealthResult.Ok, HitResult.Meh => HealthResult.Meh, HitResult.Miss => HealthResult.Miss,
                        HitResult.SmallBonus => HealthResult.SpinnerTurn, HitResult.LargeBonus => HealthResult.SpinnerBonus,
                        HitResult.LargeTickHit or HitResult.SmallTickHit or HitResult.SliderTailHit => tick ? HealthResult.TickHit : HealthResult.PartHit,
                        HitResult.LargeTickMiss or HitResult.SmallTickMiss => HealthResult.PartMiss,
                        _ => kind == "SliderTailCircle" ? HealthResult.TailMiss : r == HitResult.IgnoreHit ? HealthResult.NothingHit : HealthResult.Nothing,
                    };
                    var combo = (osu.Game.Rulesets.Objects.Types.IHasComboInformation)o;
                    own.Apply(whole && combo.NewCombo, ours, whole && combo.LastInCombo && r.IsHit());
                    count++; most = Math.Max(most, Math.Abs(own.Value - theirs.Health.Value));
                    if (theirs.HasFailed) goto next;
                }
            next:;
        }
        return most;
    }

    private static List<(double Time, double Value)> lazer(string file, bool head, bool miss, out double? failed)
    {
        var rules = (LazerRuleset)Activator.CreateInstance(System.Reflection.Assembly.Load("osu.Game.Rulesets.Osu").GetType("osu.Game.Rulesets.Osu.OsuRuleset")!)!;
        Mod[] mods = head ? [] : [rules.CreateAllMods().First(m => m.Acronym == "CL")];
        var map = new FlatWorkingBeatmap(file).GetPlayableBeatmap(rules.RulesetInfo, mods);
        double first = map.HitObjects[0].StartTime, last = map.HitObjects.Max(o => o.GetEndTime());
        using var health = rules.CreateHealthProcessor(first); health.ApplyBeatmap(map);
        double rate = (double)typeof(DrainingHealthProcessor).GetProperty("DrainRate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(health)!;
        var pauses = map.Breaks.Select(b => (From: map.HitObjects.Select(o => o.GetEndTime()).Where(t => t <= b.StartTime).DefaultIfEmpty(first).Max(), To: map.HitObjects.Select(o => o.StartTime).Where(t => t >= b.EndTime).DefaultIfEmpty(last).Min())).ToArray();
        var results = new List<(double Time, HitObject Object)>();
        void add(HitObject o)
        {
            foreach (var n in o.NestedHitObjects) add(n);
            // a missed circle or slider head is judged when it can no longer be hit
            double late = miss && o.HitWindows != null && o.HitWindows != HitWindows.Empty && o.GetEndTime() == o.StartTime ? o.HitWindows.WindowFor(HitResult.Meh) : 0;
            results.Add((o.GetEndTime() + late, o));
        }
        foreach (var o in map.HitObjects) add(o);
        var curve = new List<(double, double)>(); double now = first; failed = null;
        foreach (var (time, o) in results.OrderBy(r => r.Time))
        {
            double to = Math.Clamp(time, first, last);
            if (to > now) { health.Health.Value -= rate * (to - now - pauses.Sum(p => Math.Max(0, Math.Min(to, p.To) - Math.Max(now, p.From)))); now = to; }
            curve.Add((time, health.Health.Value));
            health.ApplyResult(new JudgementResult(o, o.Judgement) { Type = miss ? o.Judgement.MinResult : o.Judgement.MaxResult });
            curve.Add((time, health.Health.Value));
            if (health.HasFailed) { failed = time; break; }
        }
        return curve;
    }
}
