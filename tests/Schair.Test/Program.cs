using Ohno.Ruleset;
using osu.Framework;
using osu.Framework.Allocation;
using osu.Framework.Configuration;
using osu.Framework.Extensions;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Game;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Online.API;
using osu.Game.Scoring;
using osu.Game.Screens;
using osu.Game.Screens.Play;
using osu.Game.Screens.Play.Leaderboards;
using SixLabors.ImageSharp;

// schair-test <folder with one .osu and its sound> <gl|glsqueeze|d3d11> <t1,t2,...> <picture folder or ->
// then optionally: wow (the mod is on), and a skin folder to import
// "-" saves no pictures: always use it for maps that are not synthetic.
if (args.Length > 3 && args[0] == "replays") return Ohno.Ruleset.Test.ReplayCheck.Run(args[2..], int.Parse(args[1])); // see tests/replays.sh
if (args.Length > 2 && args[0] == "autopilot") return Ohno.Ruleset.Test.ReplayCheck.Autopilot(args[1], args[2]);
if (args.Length > 1 && args[1] == "rules") // <folder> rules [mods]: only the rules, 16 ms a frame, no window: which notes are never judged?
{
    var codes = args.Length > 2 ? args[2].Split(',') : [];
    var flags = Ohno.CircleGame.Gameplay.GameMods.None;
    foreach (string c in codes) flags |= c switch { "RX" => Ohno.CircleGame.Gameplay.GameMods.Relax, "AP" => Ohno.CircleGame.Gameplay.GameMods.Autopilot, "SO" => Ohno.CircleGame.Gameplay.GameMods.SpunOut, "DT" => Ohno.CircleGame.Gameplay.GameMods.DoubleTime, "HR" => Ohno.CircleGame.Gameplay.GameMods.HardRock, "EZ" => Ohno.CircleGame.Gameplay.GameMods.Easy, "SV2" => Ohno.CircleGame.Gameplay.GameMods.ScoreV2, _ => 0 };
    var rules = new Ohno.CircleGame.Gameplay.PlaySession(Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(Directory.GetFiles(args[0], "*.osu").Single(), flags));
    var judged = new NoteLog(); rules.View = judged;
    bool auto = args.Contains("auto"); int most = rules.Objects.Max(o => o.End);
    if (auto) foreach (var f in Ohno.CircleGame.Gameplay.AutoPlay.Frames(rules)) rules.Frame((int)f.Time, f.Cursor, f.Keys, true, 16);
    else for (int t = rules.Objects[0].Start - 1000; t < rules.LastEnd + 3000; t += 16) rules.Frame(t, new(256, 192), 0, true, 16);
    if (args.Contains("ticks")) // which sliders hold how many ticks, repeats and ends, and how many of those lie outside the slider's own time?
        foreach (var o in rules.Objects.Where(o => o.Slider != null).OrderByDescending(o => o.Slider!.Checkpoints.Count).Take(14))
        {
            var times = o.Slider!.Checkpoints.Select(c => (int)c.Definition.Time).ToArray();
            Console.WriteLine($"  slider {o.Index} {o.Start} -> {o.End}: {times.Length} points, before the start {times.Count(t => t < o.Start)}, after the end {times.Count(t => t > o.End)}, different times {times.Distinct().Count()}, taken {o.Slider.SuccessfulCheckpoints}, missed {o.Slider.FailedCheckpoints}");
        }
    var never = rules.Objects.Where(o => !judged.Done.Contains(o.Index)).ToArray();
    Console.WriteLine($"{string.Join(",", codes)}: {rules.Objects.Count} notes, never judged {never.Length}, last note ends {rules.LastEnd}, latest end {most}, score {rules.Ledger.Score}, combo {rules.Ledger.MaximumCombo}/{ScoreModes.MostCombo(rules)} (points counted without their time: {rules.MostCombo}), standardised {ScoreModes.Standard(rules.Ledger, ScoreModes.MostCombo(rules), rules.Objects.Count)}, guessed {ScoreModes.Guess(rules.Ledger.MaximumCombo, rules.Ledger.NMiss, ScoreModes.MostCombo(rules), rules.Ledger.AccuracyFraction, rules.Ledger.TotalWholeResults, rules.Objects.Count)}");
    foreach (var o in never.Take(6)) Console.WriteLine($"  note {o.Index} {o.Kind} {o.Start} -> {o.End}");
    return 0;
}
if (args.Length > 1 && args[1] == "changes") // <folder> changes: what the mods' own settings do to the rules: when a play without input fails, spinners, slider ends let go
{
    string file = Directory.GetFiles(args[0], "*.osu").Single(); var all = new OhnoRuleset().CreateAllMods().ToArray();
    void run(string code, string values, bool auto, bool letGo)
    {
        var mod = all.First(m => m.Acronym == code).DeepClone();
        foreach (var pair in values.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(v => v.Split('=')))
            ((osu.Framework.Bindables.IParseable)mod.GetType().GetProperty(pair[0])!.GetValue(mod)!).Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture);
        var change = StableMods.ChangeOf([mod]);
        var map = Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(file, StableMods.Of([mod]), change: change);
        var frames = Ohno.CircleGame.Gameplay.AutoPlay.Frames(new(map)); var play = new Ohno.CircleGame.Gameplay.PlaySession(map); // in this order: a run leaves its results in the map's notes
        int? failed = null;
        void step(int t, System.Numerics.Vector2 at, int keys)
        { play.Frame(t, at, keys, true, 16); if (play.Failed) failed ??= t; }
        if (auto)
        {
            Ohno.CircleGame.Gameplay.ReplayRun.Play(play, frames.Select(f =>
                letGo && play.Objects.Any(o => o.Slider != null && f.Time > o.End - 150 && f.Time <= o.End) ? f with { Cursor = new(-400, -400) } : f).ToList());
            if (play.Failed) failed = -1; // some time in the play
        }
        else for (int t = play.Objects[0].Start - 1000; t < play.LastEnd + 3000; t += 16) step(t, new(256, 192), 0);
        Console.WriteLine($"{code} {values,-28} clock {map.ClockRate}, failed at {failed?.ToString() ?? "never"}, 300 {play.Ledger.N300} 100 {play.Ledger.N100} miss {play.Ledger.NMiss}, spinners {string.Join(" ", play.Objects.Where(o => o.Spinner != null).Select(o => o.Spinner!.Result))}, health {play.Health?.State.H:0.0}");
    }
    foreach (string v in new[] { "", "Retries=0", "Retries=1", "Retries=5" }) run("EZ", v, false, false);
    foreach (string v in new[] { "", "FailOnSliderTail=True" }) { run("SD", v, true, true); run("SD", v, true, false); }
    foreach (string v in new[] { "", "SpeedChange=0.5", "SpeedChange=0.9" }) { run("HT", v, true, false); run("DC", v, false, false); }
    foreach (string v in new[] { "", "SpeedChange=1.1", "SpeedChange=2" }) { run("DT", v, true, false); run("NC", v, false, false); }
    return 0;
}
if (args.Length > 1 && args[1] == "ticks") return HealthTest.Ticks(args[0]); // <file.osu> ticks: slider ticks in stable and in lazer
if (args.Length > 1 && args[1] == "health") return HealthTest.Run(args[0]); // <file.osu> health: "oh lazer"'s health beside lazer's own
if (args.Length > 1 && args[1] == "remake") // <folder> remake [one case, with one seed]: Random and Target Practice: the same seed twice, other seeds, notes inside the field, and Auto's play of the new map
{
    string file = Directory.GetFiles(args[0], "*.osu").First(); const Ohno.CircleGame.Gameplay.GameMods HR = Ohno.CircleGame.Gameplay.GameMods.HardRock;
    string places(Ohno.CircleGame.Gameplay.Beatmap m) => string.Join(" ", Ohno.CircleGame.Gameplay.MapObject.Build(m).Select(o => $"{o.Start}:{o.Circle?.Position ?? o.Slider?.Head.Position}{o.Slider?.EndPosition}"));
    var clock = System.Diagnostics.Stopwatch.StartNew(); var plain = Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(file, 0); Console.WriteLine($"plain {clock.ElapsedMilliseconds} ms");
    foreach (var (name, mods, flip, change) in new (string, Ohno.CircleGame.Gameplay.GameMods, bool, Func<int, Ohno.CircleGame.Gameplay.MapChange>)[] {
        ("RD 1", 0, false, s => new() { RandomSeed = s, Sharpness = 1 }), ("RD 7", 0, false, s => new() { RandomSeed = s, Sharpness = 7 }), ("RD 10", 0, false, s => new() { RandomSeed = s, Sharpness = 10 }),
        ("RD HR", HR, false, s => new() { RandomSeed = s, Sharpness = 7 }), ("RD MR", 0, true, s => new() { RandomSeed = s, Sharpness = 7 }), ("TP", 0, false, s => new() { TargetSeed = s }), ("TP HR", HR, false, s => new() { TargetSeed = s }) })
    {
        if (args.Length > 2 && args[2] != name) continue;
        Ohno.CircleGame.Gameplay.Beatmap load(int seed) => Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(file, mods, flipX: flip, change: change(seed));
        clock.Restart(); var one = load(5); long ms = clock.ElapsedMilliseconds; bool same = args.Length > 2 || places(one) == places(load(5)), other = args.Length > 2 || places(one) != places(load(6));
        int outside = 0, miss = 0, below = 0, count = 0; double odd = 0;
        for (int seed = 1; seed <= (args.Length > 2 ? 1 : 10); seed++)
        {
            var m = args.Length > 2 ? one : load(seed); var all = Ohno.CircleGame.Gameplay.MapObject.Build(m); count = all.Count; float r = Ohno.CircleGame.Rendering.SliderBodyShape.OsuRadius(m.CircleSize) - 1;
            foreach (var p in all.SelectMany(o => o.Circle != null ? [o.Circle.Position] : o.Slider != null ? o.Slider.Movements.Select(v => v.To).Prepend(o.Slider.Head.Position) : Array.Empty<System.Numerics.Vector2>()))
                if (p.X < r || p.Y < r || p.X > 512 - r || p.Y > 384 - r) outside++;
            if (change(seed).RandomSeed != null) foreach (var (a, b) in Ohno.CircleGame.Gameplay.MapObject.Build(plain).Zip(all)) if (a.Slider != null) odd = Math.Max(odd, Math.Abs(a.Slider.PixelLength - b.Slider!.PixelLength) + Math.Abs(a.End - b.End));
            var made = Ohno.CircleGame.Gameplay.AutoPlay.Frames(new(m)); var play = new Ohno.CircleGame.Gameplay.PlaySession(m); Ohno.CircleGame.Gameplay.ReplayRun.Play(play, made);
            miss += play.Ledger.NMiss; below += play.Ledger.N100 + play.Ledger.N50;
        }
        Console.WriteLine($"{name,-5} {count} notes in {ms} ms; same seed same map {same}, other seed other map {other}; 10 seeds: places outside {outside}, sliders changed by {odd:0.##}, Auto misses {miss}, 100/50 {below}; AR {one.ApproachRate} (plain {plain.ApproachRate})");
    }
    return 0;
}
if (args.Length > 1 && args[1] == "lazer") // <folder> lazer: lazer's rule changing mods beside stable's rules, with hits that are late, let go, skipped or without moving
{
    string file = Directory.GetFiles(args[0], "*.osu").Single(); var all = new OhnoRuleset().CreateAllMods().SelectMany(m => m is osu.Game.Rulesets.Mods.MultiMod many ? many.Mods : [m]).ToArray();
    void run(string code, string values, string way)
    {
        var mods = all.Where(m => m.Acronym == code).Take(1).Select(m => m.DeepClone()).ToArray();
        if (mods.Length == 0 && code != "-") throw new ArgumentException(code);
        foreach (var pair in values.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(v => v.Split('=')))
            ((osu.Framework.Bindables.IParseable)mods[0].GetType().GetProperty(pair[0])!.GetValue(mods[0])!).Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture);
        var map = Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(file, StableMods.Of(mods), change: StableMods.ChangeOf(mods));
        var play = new Ohno.CircleGame.Gameplay.PlaySession(map); var notes = play.Objects; int breaks = 0, combo = 0;
        var still = new System.Numerics.Vector2(256, 192);
        for (int t = notes[0].Start - 1500; t < play.LastEnd + 1000; t += 4)
        {
            int late = way == "late" ? 80 : 0;
            var due = notes.Where(o => o.Start + late <= t && t < Math.Max(o.End, o.Start + late + 40)).LastOrDefault();
            if (way == "skip" && due is { Index: var n } && n % 3 == 1) due = null; // every third note is left out
            if (way == "ahead") due = notes.LastOrDefault(o => o.Start - 60 <= t && t < o.Start - 20);
            var next = due ?? notes.FirstOrDefault(o => o.Start > t) ?? notes[^1];
            var at = way == "still" ? still : next.Slider is { } s && t > next.Start ? s.Definition.BallPosition(t) : next.Position;
            bool down = due != null;
            if (way == "letgo" && due?.Slider != null && t > due.Start + (due.End - due.Start) * 0.4 && t < due.Start + (due.End - due.Start) * 0.4 + 40) down = false;
            play.Frame(t, at, down ? 1 : 0, true, 4);
            if (play.Ledger.CurrentCombo < combo) breaks++;
            combo = play.Ledger.CurrentCombo;
        }
        Console.WriteLine($"{code,-2} {values,-22} {way,-6} 300 {play.Ledger.N300} 100 {play.Ledger.N100} 50 {play.Ledger.N50} miss {play.Ledger.NMiss}, combo {play.Ledger.MaximumCombo}, breaks {breaks}, sliders {string.Join(" ", notes.Where(o => o.Slider != null).Select(o => o.Slider!.Result))}, failed {play.Failed}");
    }
    foreach (string way in new[] { "exact", "late", "letgo", "skip", "ahead" }) { run("-", "", way); run("OL", "", way); run("ST", "", way); }
    run("OL", "HeadAccuracy=False", "late"); run("DP", "", "exact"); run("DP", "MaxDepth=200", "exact");
    foreach (string v in new[] { "Strength=0.05", "Strength=0.5", "Strength=1" }) { run("MG", v, "still"); run("RP", v, "exact"); }
    run("-", "", "still"); foreach (string way in new[] { "exact", "skip" }) { run("RD", "", way); run("TP", "", way); }
    return 0;
}
if (args.Length > 1 && args[1] == "many") // <folder> many: the frames of a "wow!" file, played by the original's rules, beside Auto's
{
    var chart = Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(Directory.GetFiles(args[0], "*.osu").Single(), args.Contains("DT") ? Ohno.CircleGame.Gameplay.GameMods.DoubleTime : args.Contains("HR") ? Ohno.CircleGame.Gameplay.GameMods.HardRock : args.Contains("HT") ? Ohno.CircleGame.Gameplay.GameMods.HalfTime : 0);
    foreach (string way in new[] { "auto", "many" })
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var made = way == "many" ? Ohno.CircleGame.Gameplay.ManyPlaces.Frames(new(chart)) : Ohno.CircleGame.Gameplay.AutoPlay.Frames(new(chart)); long ms = clock.ElapsedMilliseconds;
        var play = new Ohno.CircleGame.Gameplay.PlaySession(chart); Ohno.CircleGame.Gameplay.ReplayRun.Play(play, made); var l = play.Ledger;
        Console.WriteLine($"{way}: {made.Count} frames in {ms} ms, most at one moment {made.GroupBy(f => f.Time).Max(g => g.Count())}; of {play.Objects.Count} notes 300 {l.N300}, 100 {l.N100}, 50 {l.N50}, miss {l.NMiss}; combo {l.MaximumCombo}/{ScoreModes.MostCombo(play)}, accuracy {l.AccuracyFraction * 100:0.00} %, score {l.Score}{(play.Failed ? $", FAILED at {play.Now}" : "")}");
        if (way == "many")
        {
            foreach (var g in play.Objects.Where(o => o.Slider != null ? o.Slider.Result != Ohno.CircleGame.Gameplay.Judgement.Hit300 : (o.Head?.Result ?? o.Spinner!.Result) != Ohno.CircleGame.Gameplay.Judgement.Hit300).Take(8))
                Console.WriteLine($"  note {g.Index} {g.Kind} {g.Start} -> {g.End}: {g.Slider?.Result ?? g.Head?.Result ?? g.Spinner!.Result}, start {g.Head?.Result}, points {g.Slider?.SuccessfulCheckpoints}/{g.Slider?.Checkpoints.Count}");
            var odd = play.Objects.Where(o => o.Slider is { } s && s.Result != Ohno.CircleGame.Gameplay.Judgement.Hit300 && !play.Objects.Any(b => b != o && b.Start != b.End && b.Index < o.Index && s.Checkpoints.Count > 0 && b.Start <= s.Checkpoints[^1].Definition.Time && b.End >= s.Checkpoints[^1].Definition.Time)).ToArray();
            Console.WriteLine($"  sliders below 300 that no earlier note covers at their end: {odd.Length}: {string.Join("; ", odd.Take(12).Select(g => $"{g.Index} {g.Start}-{g.End} {g.Slider!.Result} head {g.Head?.Result} {g.Slider.SuccessfulCheckpoints}/{g.Slider.Checkpoints.Count} last point {g.Slider.Checkpoints.LastOrDefault()?.Definition.Time} ball {(g.Slider.Checkpoints.Count > 0 ? g.Slider.Definition.RequiredPosition((int)g.Slider.Checkpoints[^1].Definition.Time) : default)}"))}");
            foreach (var g in play.Objects.Where(o => (o.Slider?.Result ?? o.Head?.Result ?? o.Spinner!.Result) == Ohno.CircleGame.Gameplay.Judgement.Miss || o.Kind == Ohno.CircleGame.Gameplay.ScoreObjectKind.Circle && o.Head!.Result != Ohno.CircleGame.Gameplay.Judgement.Hit300).Take(45))
                Console.WriteLine($"  lost {g.Index} {g.Kind} {g.Start} -> {g.End} at {g.Position}: {g.Slider?.Result ?? g.Head?.Result ?? g.Spinner!.Result}, start {g.Head?.Result} {g.Head?.JudgedAt}; before it {string.Join(", ", play.Objects.Where(b => b.Index < g.Index && b.End + 3 >= g.Start - 3 && b.End > g.Start - 200 && b.Start <= g.Start).TakeLast(3).Select(b => $"{b.Index} {b.Kind} {b.Start}-{b.End} {b.Position}"))}");
        }
    }
    return 0;
}
if (args.Length > 1 && args[1] == "memory") // <folder> memory [mods]: what a loaded map and its rules keep in memory
{
    copies(); static void copies() // apart, so that this program also starts with an older ruleset
    {   // a sprite copied into a used one must be the same as a new copy, field by field, whatever fields are added later
        var fields = typeof(Ohno.CircleGame.Rendering.Sprite).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        var from = new Ohno.CircleGame.Rendering.Sprite(); var into = new Ohno.CircleGame.Rendering.Sprite(); int unset = 0;
        foreach (var f in fields)
        {
            var type = Nullable.GetUnderlyingType(f.FieldType) ?? f.FieldType; object? odd =
                type == typeof(bool) ? !(bool)(f.GetValue(from) ?? false) : type == typeof(int) ? 7 : type == typeof(float) ? 7f : type == typeof(double) ? 7d
                : type.IsEnum ? Enum.ToObject(type, 1) : type == typeof(System.Numerics.Vector2) ? new System.Numerics.Vector2(7, 8) : type == typeof((float, float)) ? (7f, 8f)
                : type == typeof(Ohno.CircleGame.Rendering.Rgb) ? new Ohno.CircleGame.Rendering.Rgb(7, 8, 9) : type == typeof(Ohno.CircleGame.Rendering.Sprite) ? new Ohno.CircleGame.Rendering.Sprite() : null;
            if (odd != null) f.SetValue(from, odd); else if (!f.Name.Contains("Steps")) { unset++; Console.WriteLine($"  not tried: {f.Name} ({type.Name})"); }
        }
        from.FreezeInto(into, 0); var fresh = from.Freeze(0);
        var wrong = fields.Where(f => !Equals(f.GetValue(fresh), f.GetValue(into))).Select(f => f.Name).ToArray();
        Console.WriteLine($"sprite copies: {fields.Length} fields, {unset} not tried, wrong: {(wrong.Length == 0 ? "none" : string.Join(", ", wrong))}");
    }
    long at = held(); var watch = System.Diagnostics.Stopwatch.StartNew();
    void tell(string what) { long ms = watch.ElapsedMilliseconds, now = held(); Console.WriteLine($"{what,-28} {(now - at) / 1048576.0,8:0.0} MB more, {ms} ms"); at = now; watch.Restart(); }
    static long held() { for (int i = 0; i < 3; i++) { GC.Collect(2, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); } return GC.GetTotalMemory(true); }
    var map = Ohno.CircleGame.Gameplay.Beatmap.LoadForPlay(Directory.GetFiles(args[0], "*.osu").Single(), args.Contains("HR") ? Ohno.CircleGame.Gameplay.GameMods.HardRock : Ohno.CircleGame.Gameplay.GameMods.None);
    tell("map loaded");
    var play = new Ohno.CircleGame.Gameplay.PlaySession(map); tell("rules made");
    var sliders = play.Objects.Where(o => o.Slider != null).Select(o => o.Slider!.Definition).ToArray();
    void count<T>(string what, Func<Ohno.CircleGame.Gameplay.SliderDefinition, IReadOnlyList<T>?> list)
    {
        var lists = sliders.Select(list).Where(l => l != null).Distinct(ReferenceEqualityComparer.Instance).Cast<IReadOnlyList<T>>().ToArray(); long n = lists.Sum(l => (long)l.Count);
        Console.WriteLine($"  {what,-20} {lists.Length,6} lists {n,12:N0} entries {n * System.Runtime.CompilerServices.Unsafe.SizeOf<T>() / 1048576.0,8:0.0} MB, longest {(lists.Length == 0 ? 0 : lists.Max(l => l.Count)):N0}");
    }
    count("controls", s => s.ControlPoints); count("source controls", s => s.Geometry.SourceControls); count("raw pieces", s => s.Geometry.RawSegments); count("pieces", s => s.Geometry.Segments);
    count("lengths", s => s.Geometry.CumulativeLengths); count("movements", s => s.Movements); count("points", s => s.Checkpoints);
    // A sum over every value of the ball's way and the drawn pieces: two builds that say the same number hold the same path.
    ulong sum = 14695981039346656037; void mix(int v) { sum = (sum ^ (uint)v) * 1099511628211; }
    void point(System.Numerics.Vector2 v) { mix(BitConverter.SingleToInt32Bits(v.X)); mix(BitConverter.SingleToInt32Bits(v.Y)); }
    foreach (var s in sliders)
    {
        foreach (var m in s.Movements) { point(m.From); point(m.To); mix(m.StartTime); mix(m.EndTime); }
        foreach (var g in s.Geometry.Segments) { point(g.From); point(g.To); mix(g.IsLinear ? 1 : 0); mix(g.IsSubcurveEnd ? 1 : 0); }
        foreach (var c in s.Checkpoints) { mix(c.Time); point(c.Position); }
        mix(BitConverter.DoubleToInt64Bits(s.Geometry.CumulativeLengths[^1]).GetHashCode());
    }
    long gaps = 0, holed = 0, loose = 0; int told = 0;
    foreach (var s in sliders)
    {
        var g = s.Geometry.Segments; int here = 0;
        for (int i = 1; i < g.Count; i++) if (g[i].From != g[i - 1].To) { here++; if (told++ < 4) Console.WriteLine($"  gap: {g[i - 1].To} to {g[i].From}, straight {g[i].IsLinear}"); }
        gaps += here; if (here > 0) { holed++; loose += g.Count; }
    }
    Console.WriteLine($"  {gaps:N0} gaps in {holed} paths of {loose:N0} pieces; kinds of list: {string.Join(", ", sliders.GroupBy(s => s.Geometry.Segments.GetType().Name).Select(g => $"{g.Key} {g.Count()} ({g.Sum(s => (long)s.Geometry.Segments.Count):N0})"))}");
    Console.WriteLine($"  sum of all paths {sum:x16}"); held(); at = held(); watch.Restart();
    var lazer = new osu.Game.Beatmaps.FlatWorkingBeatmap(Directory.GetFiles(args[0], "*.osu").Single()); var notes = lazer.Beatmap; tell("lazer's own copy of the map");
    GC.KeepAlive(notes); GC.KeepAlive(lazer); GC.KeepAlive(play); GC.KeepAlive(map); return 0;
}
if (args.Length > 1 && args[1] == "fits") // <folder> fits: does every method of schair find what it calls in the lazer files beside this program?
{
    int good = 0, bad = 0, open = 0;
    foreach (var type in typeof(Ohno.Ruleset.OhnoRuleset).Assembly.GetTypes())
        foreach (var m in type.GetMembers((System.Reflection.BindingFlags)62).OfType<System.Reflection.MethodBase>().Where(m => m.DeclaringType == type && !m.IsAbstract && m.GetMethodBody() != null))
        {
            if (type.ContainsGenericParameters || m.ContainsGenericParameters) { open++; continue; }
            try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle); good++; }
            catch (Exception e) { bad++; Console.WriteLine($"DOES NOT FIT {type}.{m.Name}: {e.Message}"); }
        }
    Console.WriteLine($"fits: {good} good, {bad} bad, {open} generic ones not checked"); return bad == 0 ? 0 : 1;
}
if (args.Length > 1 && args[1] == "pp") return PerformanceTest.Run(args[0], args.Skip(2).ToArray()); // <folder> pp [HR,DT ...]: schair's pp beside the osu! ruleset's own
if (args.Length > 1 && args[1] == "ram") return PerformanceTest.Memory(args[0]); // <folder> ram: what reading and rating a map leaves in memory
if (args.Length > 1 && args[1] == "info") // <folder or folder of map folders> info: the bars of song select
{
    foreach (string file in Directory.EnumerateFiles(args[0], "*.osu", SearchOption.AllDirectories).Take(int.TryParse(args.ElementAtOrDefault(2), out int most) ? most : 50))
    {
        var working = new osu.Game.Beatmaps.FlatWorkingBeatmap(file); var w = System.Diagnostics.Stopwatch.StartNew();
        // lazer's database holds the star rating of the osu! ruleset; here it is worked out first
        var rater = (osu.Game.Rulesets.Ruleset)Activator.CreateInstance(Type.GetType("osu.Game.Rulesets.Osu.OsuRuleset, osu.Game.Rulesets.Osu")!)!;
        using var limit = new CancellationTokenSource(20000);
        try { working.BeatmapInfo.StarRating = rater.CreateDifficultyCalculator(working).Calculate(limit.Token).StarRating; } catch (OperationCanceledException) { working.BeatmapInfo.StarRating = -1; }
        w.Restart();
        var playable = working.GetPlayableBeatmap(new OhnoRuleset().RulesetInfo);
        Console.WriteLine($"{playable.BeatmapInfo.StarRating:0.00}* {string.Join(" ", playable.GetStatistics().Select(s => $"{s.Content}({s.BarDisplayLength:0.##})"))} {w.ElapsedMilliseconds} ms, strain {(playable as OhnoBeatmap)?.Info?.Strain:0.00} | {Path.GetFileName(file)}");
    }
    return 0;
}
if (args.Length > 2 && args[1] == "strain") // <folder> strain <part>/<parts> [HR,DT ... or -] [stars]: Absurdity and its parts for every map, as song select works them out; with lazer's stars for those mods (slow)
{
    var part = args[2].Split('/').Select(int.Parse).ToArray(); int at = 0;
    var rules = new OhnoRuleset(); var mods = (args.ElementAtOrDefault(3) ?? "").Split([',', '-'], StringSplitOptions.RemoveEmptyEntries).Select(code => rules.CreateAllMods().First(m => m.Acronym == code)).ToArray();
    var rater = args.ElementAtOrDefault(4) != "stars" ? null : (osu.Game.Rulesets.Ruleset)Activator.CreateInstance(Type.GetType("osu.Game.Rulesets.Osu.OsuRuleset, osu.Game.Rulesets.Osu")!)!;
    foreach (string file in Directory.EnumerateFiles(args[0], "*.osu", SearchOption.AllDirectories))
    {
        if (at++ % part[1] != part[0]) continue;
        try
        {
            var working = new osu.Game.Beatmaps.FlatWorkingBeatmap(file);
            if (working.BeatmapInfo.Ruleset.OnlineID != 0) continue;
            var w = System.Diagnostics.Stopwatch.StartNew(); var info = ((OhnoBeatmap)working.GetPlayableBeatmap(rules.RulesetInfo, mods)).Info; w.Stop();
            Console.WriteLine($"{info.Strain:0.000}\t{info.Hardness:0.00}\t{info.Absurd}\t{info.Circles + info.Sliders + info.Spinners}\t{w.Elapsed.TotalMilliseconds:0.0}\t{Path.GetFileName(file)}\t{info.Leap:0.00}\t{info.Aim:0.00}\t{info.Crowd:0.000}\t{info.Absurdity:0.00}\t{info.Bars().Last().Content}{stars()}");

            string stars()
            {
                if (rater == null) return "";
                using var limit = new CancellationTokenSource(10000);
                var theirs = mods.Select(mine => rater.CreateAllMods().First(m => m.Acronym == mine.Acronym)).ToArray();
                try { return $"\t{rater.CreateDifficultyCalculator(working).Calculate(theirs, limit.Token).StarRating:0.00}"; } catch (OperationCanceledException) { return "\t-1"; }
            }
        }
        catch (Exception e) { Console.WriteLine($"failed\t{e.GetType().Name}\t{Path.GetFileName(file)}"); }
    }
    return 0;
}
if (args.Length > 1 && args[1] == "stars") // <folder> stars [HR,DT ...]: schair's star rating beside the osu! ruleset's own
{
    var working = new osu.Game.Beatmaps.FlatWorkingBeatmap(Directory.GetFiles(args[0], "*.osu").Single());
    var osuRuleset = (osu.Game.Rulesets.Ruleset)Activator.CreateInstance(Type.GetType("osu.Game.Rulesets.Osu.OsuRuleset, osu.Game.Rulesets.Osu")!)!;
    foreach (string set in args.Skip(2).Prepend(""))
    {
        osu.Game.Rulesets.Mods.Mod[] of(osu.Game.Rulesets.Ruleset r) => set.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(a => valued(r.CreateModFromAcronym(a)!)).ToArray();
        osu.Game.Rulesets.Mods.Mod valued(osu.Game.Rulesets.Mods.Mod mod) // OHNO_VALUES here too
        {
            foreach (var pair in (Environment.GetEnvironmentVariable("OHNO_VALUES") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')))
                if (mod.GetType().GetProperty(pair[0])?.GetValue(mod) is osu.Framework.Bindables.IBindable value)
                    ((osu.Framework.Bindables.IParseable)value).Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture);
            return mod;
        }
        double calc(osu.Game.Rulesets.Ruleset r, out string cost)
        {
            long before = GC.GetTotalAllocatedBytes(); var w = System.Diagnostics.Stopwatch.StartNew(); double s;
            try { s = r.CreateDifficultyCalculator(working).Calculate(of(r)).StarRating; } catch (OperationCanceledException) { s = -1; }
            cost = $"{w.ElapsedMilliseconds} ms, {(GC.GetTotalAllocatedBytes() - before) >> 20} MB"; return s;
        }
        double theirs = calc(osuRuleset, out string a), mine = calc(new OhnoRuleset(), out string b);
        Console.WriteLine($"[{set}] osu! {theirs:0.####} ({a}) schair {mine:0.####} ({b}) {(theirs == mine ? "same" : "DIFFERENT")}");
    }
    return 0;
}
if (args.Length < 4) { Console.WriteLine("folder, renderer, times and picture folder are needed"); return 2; }
bool gl = args[1] != "d3d11";
Environment.SetEnvironmentVariable("OSU_GRAPHICS_RENDERER", gl ? "gl" : "veldrid");
Environment.SetEnvironmentVariable("OSU_GRAPHICS_SURFACE", gl ? "OpenGL" : "Direct3D11");
SliderBodyPainter.DriverSqueezes = args[1] == "glsqueeze";
if (Environment.GetEnvironmentVariable("OHNO_HEARD") is { Length: > 0 } heardFile) // a list of every short sound that starts, with the song time
{
    File.WriteAllText(heardFile, "");
    Ohno.Game.Audio.GameSamples.Heard = what => { File.AppendAllText(heardFile, $"{TestPlayer.Now:0} {what}\n"); };
}
SliderBodyPainter.Apart = Environment.GetEnvironmentVariable("OHNO_APART") == "1";
if (args[2] == "files") return ShiftTest.Run(Path.GetFullPath(args[0]), new FilesTest(Path.GetFullPath(args[4]), Path.GetFullPath(args[3]))); // replay files in the whole of lazer: <folder> gl files <pictures> <exported .osr>
if (args[2] == "shift") return ShiftTest.Run(Path.GetFullPath(args[0])); // Shift + play in lazer's own song select
using var host = Host.GetSuitableDesktopHost("schair-ruleset-test", new HostOptions { PortableInstallation = true });
using var game = new TestGame(Path.GetFullPath(args[0]), args[2].Split(',').Select(int.Parse).ToArray(), args[3] == "-" ? null : Path.GetFullPath(args[3]), args[1], args.Length > 4 && args[4] == "wow", args.Length > 5 ? Path.GetFullPath(args[5]) : null);
host.Run(game);
return game.Done ? 0 : 1;

public partial class PageColours : osu.Framework.Graphics.Containers.Container
{
    [Cached] private readonly osu.Game.Overlays.OverlayColourProvider colours = new(osu.Game.Overlays.OverlayColourScheme.Purple);
}

public partial class TestGame(string folder, int[] times, string? pictures, string tag, bool wow, string? skin) : OsuGameBase
{
    public bool Done { get; private set; }
    private LiveInput? input; private TestPlayer? player; private int step, settle; private bool saving, told, stopping; private double waited; private LeakTest? leak; private OsuScreenStack? screens;

    protected override IDictionary<FrameworkSetting, object> GetFrameworkConfigDefaults() => new Dictionary<FrameworkSetting, object>
    {
        [FrameworkSetting.WindowMode] = WindowMode.Windowed, [FrameworkSetting.WindowedSize] = new System.Drawing.Size(1024, 768),
        [FrameworkSetting.VolumeUniversal] = double.TryParse(Environment.GetEnvironmentVariable("OHNO_VOLUME"), System.Globalization.CultureInfo.InvariantCulture, out double loud) ? loud : 0.0,
    };

    // lazer fetches its song database when online.db is missing; an empty one keeps this offline.
    protected override Storage CreateStorage(GameHost host, Storage defaultStorage)
    {
        var storage = base.CreateStorage(host, defaultStorage);
        File.WriteAllBytes(storage.GetFullPath("online.db"), []);
        return storage;
    }

    [BackgroundDependencyLoader]
    private void load() { }

    protected override IReadOnlyDependencyContainer CreateChildDependencies(IReadOnlyDependencyContainer parent)
    {
        API = new DummyAPIAccess();
        return base.CreateChildDependencies(parent);
    }

    protected override void LoadComplete()
    {
        base.LoadComplete();
        var info = RulesetStore.GetRuleset("schair");
        say($"ruleset found by lazer: {info != null}, available: {info?.Available}");
        if (info == null) { Exit(); return; }
        // The icon is how the ruleset gets at the files, as in lazer's own toolbar.
        Add(info.CreateInstance().CreateIcon());
        if (BrowseTest.Folder != null) { Schedule(() => Task.Run(() => BrowseTest.Run(BeatmapManager, info, say)).ContinueWith(t => { if (t.Exception != null) say(t.Exception.ToString()); Schedule(() => { stopping = Done = true; Exit(); }); })); return; }
        // lazer deletes nothing here, but it gets a copy with only the map and its sound.
        string copy = Directory.CreateTempSubdirectory("schair-ruleset-test").FullName;
        string chart = Directory.GetFiles(folder, "*.osu").Single();
        string? sound = File.ReadLines(chart).Take(40).FirstOrDefault(l => l.StartsWith("AudioFilename:"))?[14..].Trim();
        File.Copy(chart, Path.Combine(copy, "map.osu"));
        if (sound != null && File.Exists(Path.Combine(folder, sound))) File.Copy(Path.Combine(folder, sound), Path.Combine(copy, Path.GetFileName(sound)));
        foreach (var mod in info.CreateInstance().CreateAllMods()) say($"mod {mod.Acronym} {mod.Name} ({mod.Type}): {(mod.HasImplementation ? "in mod select" : $"HIDDEN, implemented {mod.HasImplementation}, playable {mod.UserPlayable}")}");
        foreach (string f in Directory.GetFiles(folder, "*.png")) File.Copy(f, Path.Combine(copy, Path.GetFileName(f)), true); // the map's own pictures
        foreach (string f in Directory.GetFiles(folder, "*.wav")) File.Copy(f, Path.Combine(copy, Path.GetFileName(f)), true); // the map's own hit sounds
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Task.Run(async () =>
        {
            var set = await BeatmapManager.Import(new ImportTask(copy));
            say($"imported: {set != null}, {clock.ElapsedMilliseconds} ms");
            if (set == null) { Schedule(Exit); return; }
            var beatmap = set.PerformRead(s => s.Beatmaps.Single().Detach());
            var working = BeatmapManager.GetWorkingBeatmap(beatmap);
            say($"lazer's own reader: {working.Beatmap.HitObjects.Count} objects, {clock.ElapsedMilliseconds} ms");
            var playable = working.GetPlayableBeatmap(info);
            say($"ohno ruleset: {playable.HitObjects.Count} objects before the play, {clock.ElapsedMilliseconds} ms");
            var look = skin == null ? null : await SkinManager.Import(new ImportTask(skin));
            // OHNO_OSK=<file.osk>: a skin of a player, imported as lazer does it
            var osk = Environment.GetEnvironmentVariable("OHNO_OSK") is { Length: > 0 } packed ? SkinManager.Import(new osu.Game.Database.ImportTask(packed)).GetAwaiter().GetResult() : null;
            Schedule(() =>
            {
                if (osk != null) SkinManager.CurrentSkinInfo.Value = osk;
                if (look != null) SkinManager.CurrentSkinInfo.Value = look;
                // OHNO_SKIN=Argon, ArgonPro, Triangles, Retro, DefaultLegacy: one of lazer's own skins
                if (Environment.GetEnvironmentVariable("OHNO_SKIN") is { Length: > 0 } own && SkinManager.Query(s => s.InstantiationInfo.Contains("." + own + "Skin,")) is { } builtIn) SkinManager.CurrentSkinInfo.Value = builtIn;
                say("skin: " + SkinManager.CurrentSkinInfo.Value.PerformRead(s => s.Name));
                LocalConfig.SetValue(osu.Game.Configuration.OsuSetting.BeatmapSkins, Environment.GetEnvironmentVariable("OHNO_MAPSKIN") != "0"); // "Beatmap skins"; always set, as it stays saved
                LocalConfig.SetValue(osu.Game.Configuration.OsuSetting.KeyOverlay, Environment.GetEnvironmentVariable("OHNO_KEYS") == "1"); // "Always show key overlay"; always set, as it stays saved
                Beatmap.Value = working; Ruleset.Value = info;
                // OHNO_MODS=HD,DT: mods by their short names; OHNO_STYLE: Auto's cursor dance
                var mods = Asked.Mods(Environment.GetEnvironmentVariable("OHNO_MODS"));
                foreach (var auto in mods.OfType<OhnoAuto>()) if (Enum.TryParse<Ohno.CircleGame.Gameplay.AutoStyle>(Environment.GetEnvironmentVariable("OHNO_STYLE"), out var style)) auto.Style.Value = style;
                // OHNO_RENDERING=Editor: the setting "Rendering method"; OHNO_AXES=Vertical: Mirror's setting
                if (Enum.TryParse<RenderingMethod>(Environment.GetEnvironmentVariable("OHNO_RENDERING") ?? "Gameplay", out var method)) ((OhnoConfig)Dependencies.Get<osu.Game.Rulesets.IRulesetConfigCache>().GetConfigFor(info.CreateInstance())!).SetValue(OhnoSetting.RenderingMethod, method);
                // OHNO_SET="SnakingOutSliders=True;CursorTrail=Smooth": any other setting of the ruleset, as it is stored
                foreach (var pair in (Environment.GetEnvironmentVariable("OHNO_SET") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')))
                {
                    var config = (OhnoConfig)Dependencies.Get<osu.Game.Rulesets.IRulesetConfigCache>().GetConfigFor(info.CreateInstance())!; var setting = Enum.Parse<OhnoSetting>(pair[0]);
                    Console.WriteLine($"setting {setting}: was {config.Text(setting)}"); config.Set(setting, pair[1]); Console.WriteLine($"setting {setting}: now {config.Text(setting)}");
                }
                foreach (var mirror in mods.OfType<OhnoMirror>()) if (Enum.TryParse<MirrorType>(Environment.GetEnvironmentVariable("OHNO_AXES"), out var axes)) mirror.Axes.Value = axes;
                foreach (var pair in (Environment.GetEnvironmentVariable("OHNO_VALUES") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')))
                    foreach (var mod in mods)
                        if (mod.GetType().GetProperty(pair[0])?.GetValue(mod) is osu.Framework.Bindables.IBindable value)
                        { ((osu.Framework.Bindables.IParseable)value).Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture); Console.WriteLine($"mod {mod.Acronym} {pair[0]} = {value}"); }
                SelectedMods.Value = wow ? [.. mods, new WowMod()] : mods;
                var stack = new OsuScreenStack { RelativeSizeAxes = Axes.Both };
                // OHNO_LIVE: a recorded play is typed and moved in as real keys and mouse, at the song's own speed.
                if (LiveInput.File is { } live) Add(input = new LiveInput(live) { UseParentInput = false, Child = stack }); else Add(stack);
                screens = stack; if (LeakTest.Asked != null) { leak = new LeakTest(say, () => Host.IsActive.Value); Host.MaximumInactiveHz = 1000; } // else a window behind others gets 60 updates/s, with any mod
                // OHNO_IMPORT=<file.osr>: schair imports this replay and it is watched; the result should be what the file's header says.
                if (Environment.GetEnvironmentVariable("OHNO_IMPORT") is { Length: > 0 } replay)
                {
                    ReplayFiles.Use(ScoreManager, Dependencies.Get<osu.Game.Database.RealmAccess>(), null);
                    Task.Run(() => { var first = ReplayFiles.Import(replay); return (first, ReplayFiles.Import(replay).Known); }).ContinueWith(t => Schedule(() =>
                    {
                        if (t.Exception != null) { say("import: " + t.Exception.GetBaseException()); Exit(); return; }
                        var (s, known) = t.Result.first; int n(osu.Game.Rulesets.Scoring.HitResult x) => s.Statistics.GetValueOrDefault(x);
                        say($"IMPORTED score={s.TotalScore} combo={s.MaxCombo} 300={n(osu.Game.Rulesets.Scoring.HitResult.Great)} 100={n(osu.Game.Rulesets.Scoring.HitResult.Ok)} 50={n(osu.Game.Rulesets.Scoring.HitResult.Meh)} miss={n(osu.Game.Rulesets.Scoring.HitResult.Miss)} rank={s.Rank} mods={string.Join(",", s.Mods.Select(m => m.Acronym))} by {s.RealmUser.Username}; known before {known}, the second time {t.Result.Known}");
                        SelectedMods.Value = s.Mods; stack.Push(player = new TestPlayer { Watched = ScoreManager.GetScore(s) });
                    }));
                }
                // OHNO_SWAP_LOADING=Argon: the skin changes when the play is loaded but not shown yet, as on lazer's loading screen.
                else if (Environment.GetEnvironmentVariable("OHNO_SWAP_LOADING") is { Length: > 0 } late)
                {
                    var waiting = new TestPlayer();
                    LoadComponentAsync(waiting, _ => { wear(late); Scheduler.AddDelayed(() => stack.Push(player = waiting), 500); });
                }
                else if (Environment.GetEnvironmentVariable("OHNO_BARS") == "1")
                {
                    var shown = working.GetPlayableBeatmap(info, mods); // with OHNO_MODS, as song select asks for it
                    say($"circle size {shown.Difficulty.CircleSize:0.##}, approach rate {shown.Difficulty.ApproachRate:0.##}; " + string.Join(", ", shown.GetStatistics().Select(s => $"{s.Name} {s.Content}")));
                    Add(new BarsScene(shown, info, say));
                    Scheduler.AddDelayed(() => shoot(0), 2500); Scheduler.AddDelayed(() => { stopping = Done = true; Exit(); }, 4000);
                }
                // OHNO_PAGE=1: the end of schair's settings page
                else if (Environment.GetEnvironmentVariable("OHNO_PAGE") == "1")
                {
                    osu.Framework.Graphics.Containers.BasicScrollContainer scroll;
                    Add(new osu.Game.Graphics.Cursor.OsuContextMenuContainer { RelativeSizeAxes = Axes.Y, Width = 440, Child = new PageColours
                    {
                        RelativeSizeAxes = Axes.Both,
                        Child = scroll = new osu.Framework.Graphics.Containers.BasicScrollContainer { RelativeSizeAxes = Axes.Both, Child = info.CreateInstance().CreateSettings() },
                    } });
                    Scheduler.AddDelayed(() => scroll.ScrollToEnd(false), 1500);
                    // The seed is typed and rolled as a player does it.
                    Scheduler.AddDelayed(() =>
                    {
                        string seed() => ((OhnoConfig)Dependencies.Get<osu.Game.Rulesets.IRulesetConfigCache>().GetConfigFor(new OhnoRuleset())!).Get<string>(OhnoSetting.RandomSeed);
                        var box = osu.Framework.Testing.TestingExtensions.ChildrenOfType<osu.Game.Graphics.UserInterfaceV2.FormTextBox>(scroll).Single();
                        osu.Framework.Testing.TestingExtensions.ChildrenOfType<osu.Framework.Graphics.UserInterface.TextBox>(box).Single().Text = "typed"; string first = seed();
                        osu.Framework.Testing.TestingExtensions.ChildrenOfType<osu.Framework.Graphics.UserInterface.Button>(scroll).Last(b => b is osu.Game.Overlays.Settings.SettingsButtonV2).TriggerClick();
                        say($"seed typed: {first}, rolled: {seed()}, the box shows {box.Current.Value}");
                    }, 2000);
                    Scheduler.AddDelayed(() => shoot(0), 3000); Scheduler.AddDelayed(() => { stopping = Done = true; Exit(); }, 4500);
                }
                else stack.Push(player = new TestPlayer());
            });
        }).ContinueWith(t => { if (t.Exception != null) { say(t.Exception.ToString()); Schedule(Exit); } });
    }

    // OHNO_SWAP=3000:Argon,5000:Retro: the skin changes at these song times. The longest frame of the next 1.5 s is told. A setting works too: 4500:RandomSeed=7.
    private readonly Queue<(int At, string Skin)> swaps = new((Environment.GetEnvironmentVariable("OHNO_SWAP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => (int.Parse(x.Split(':')[0]), x.Split(':')[1])));
    private readonly System.Diagnostics.Stopwatch frame = new(); private double longest, since = -1, before; private string swapped = "";

    private void wear(string name)
    {
        if (name.Split('=') is [var setting, var value]) // "RandomSeed=7": a setting of schair instead of a skin
        {
            ((OhnoConfig)Dependencies.Get<osu.Game.Rulesets.IRulesetConfigCache>().GetConfigFor(new OhnoRuleset())!).Set(Enum.Parse<OhnoSetting>(setting), value);
            say("setting changed: " + name); return;
        }
        SkinManager.CurrentSkinInfo.Value = SkinManager.Query(s => s.InstantiationInfo.Contains("." + name + "Skin,"))!;
        say("skin changed to " + SkinManager.CurrentSkinInfo.Value.PerformRead(s => s.Name));
    }

    private void swapSkins()
    {
        double ms = frame.Elapsed.TotalMilliseconds; frame.Restart();
        if (player?.View?.Scene == null || player.LoadState < LoadState.Loaded) return;
        if (since >= 0)
        {
            longest = Math.Max(longest, ms);
            if ((since += ms) < 1500) return;
            say($"swap to {swapped}: longest frame {longest:0.0} ms (before it {before:0.0} ms)"); since = -1; longest = 0; return;
        }
        if (swaps.Count == 0) return;
        if (player.Clocked > 300) longest = Math.Max(longest, ms);
        if (player.Clocked < swaps.Peek().At) return;
        before = longest; longest = 0; since = 0; wear(swapped = swaps.Dequeue().Skin);
    }

    // OHNO_END=1: plays to the end at the song's speed without input and tells whether lazer calls the play finished.
    // OHNO_FROM=ms starts there. OHNO_STALL=3000:4000 holds the program for 4 s at song time 3000, as a heavy map can.
    private static readonly bool toEnd = Environment.GetEnvironmentVariable("OHNO_END") == "1";

    protected override void Update()
    {
        base.Update();
        swapSkins();
        if (BrowseTest.Folder != null) return;
        if (leak != null) { if (!stopping && !leak.Update(ref player, () => screens!.Push(player = new TestPlayer()))) { stopping = Done = true; Exit(); } return; }
        if ((waited += Time.Elapsed) > (Environment.GetEnvironmentVariable("OHNO_REAL") == "1" ? 170000 : 60000)) { if (!stopping) { stopping = true; say($"gave up after 60 s: {player?.State}"); Exit(); } return; }
        if (saving && input == null || player?.View is not { Scene: not null } bodies || player.LoadState < LoadState.Loaded) return;
        if (!told) { told = true; say($"renderer {Host.Renderer.GetType().Name}, notes in the scene: {bodies.Scene!.Objects.Count}, notes lazer will judge: {player.Notes}"); }
        if (step >= times.Length) { sayKeys(); sayHits(); say("lazer shows: " + player.Results); say($"judged so far: {player.Judged}, score {player.Score}, longest picture {bodies.Longest:0} ms"); say($"slowest body: {SliderBodyPainter.Slowest}"); say($"pictures over 12 ms: {bodies.Slow.Count}; " + string.Join(" | ", bodies.Slow.OrderByDescending(x => x.All).Take(10).Select(x => $"t={x.Time} all={x.All:0} bodies={x.Bodies:0} warm={x.Warm:0}"))); Done = true; Exit(); return; }
        if (toEnd) { if (stopping) return; input?.Play(player, int.MaxValue); if (player.RunToEnd(say) && !(keepTest ? keep() : again && playAgain())) { stopping = Done = true; Exit(); } return; }
        int now = times[step];
        if (input != null)
        {
            // typed plays go on while a picture is taken, so its time is the one in its name only to about a frame
            bool over = input.Play(player, times[^1]);
            if (pictures != null && !saving && step < times.Length - 1 && now <= player.Clocked) { step++; shoot((int)player.Clocked); }
            if (!over || saving) return;
            if (pictures != null && !endShown) { if ((overFor += Time.Elapsed) > 1200) { endShown = true; shoot((int)player.Clocked); } return; } // the counters have come to rest
            say($"live input ended at {player.Clocked:0}, lazer failed the play: {player.GameplayState.HasFailed}");
            step = times.Length; return;
        }
        if (!player.HoldAt(now)) return;
        if (++settle < 30 || Math.Abs(Volatile.Read(ref bodies.PaintedAt) - now) > 20) return; // the draw thread may be behind
        settle = 1; saving = true; step++;
        foreach (var (start, progress, box) in bodies.Painted) say($"t={now} slider={start} progress={progress:0.###} box={box}");
        if (bodies.Painted.Count == 0) say($"t={now} no bodies");
        if (pictures == null) { saving = false; return; }
        shoot(now);
    }

    // What the hit error bar and the results screen are given: note time, error, result; "-" marks an entry without a timing.
    private void sayHits() => say("hit events: " + string.Join(" ", player!.GameplayState.ScoreProcessor.HitEvents.Select(e =>
        $"{e.HitObject.StartTime:0}:{e.TimeOffset:0}:{e.Result}{(e.HitObject.HitWindows.WindowFor(osu.Game.Rulesets.Scoring.HitResult.Miss) > 0 ? "" : "-")}")));

    // Every key overlay on the play screen: its kind, place, whether it can be seen, and what it counted.
    private void sayKeys()
    {
        var all = osu.Framework.Testing.TestingExtensions.ChildrenOfType<osu.Game.Screens.Play.HUD.KeyCounterDisplay>(player!).ToList();
        say($"key overlays: {all.Count}");
        foreach (var d in all)
            say($"  {d.GetType().Name} {d.Anchor}/{d.Origin} {d.Position}, visible {d.Children.Count > 0 && d.Children[0].Parent!.Alpha > 0}: "
                + string.Join(" ", osu.Framework.Testing.TestingExtensions.ChildrenOfType<osu.Game.Screens.Play.HUD.KeyCounter>(d).Select(k => $"{k.Trigger.Name}={k.CountPresses.Value}")));
    }

    private void shoot(int now)
    {
        saving = true; Directory.CreateDirectory(pictures!);
        Host.TakeScreenshotAsync().ContinueWith(task =>
        {
            using var image = task.Result;
            image.SaveAsPng(Path.Combine(pictures!, $"{tag}_{now:000000}.png"));
            Schedule(() => saving = false);
        });
    }

    // OHNO_KEEP=1 with OHNO_END=1: the play is stored as lazer stores it, its replay is read back from the database and watched.
    // OHNO_KEEP=broken damages the stored file first. True while there is more to do.
    private static readonly string? keepAsked = Environment.GetEnvironmentVariable("OHNO_KEEP"); private static readonly bool keepTest = keepAsked is { Length: > 0 };
    // OHNO_AGAIN=1 with OHNO_END=1: the map is played a second time in the same start of the program.
    private static bool again = Environment.GetEnvironmentVariable("OHNO_AGAIN") == "1";
    private bool playAgain()
    {
        again = endShown = told = false; overFor = waited = 0; say("PLAY AGAIN"); Ohno.Game.Audio.GameSamples.Heard?.Invoke("play again");
        player!.Exit(); screens!.Push(player = new TestPlayer()); return true;
    }

    private double overFor; private bool endShown;
    private string? firstResults; private double askedAt = -1; private bool imported;
    private bool keep()
    {
        var scores = Dependencies.Get<ScoreManager>(); var play = player!;
        if (firstResults != null && player!.Watched != null)
        {
            say($"REPLAY {(play.Whole == firstResults ? "SAME" : "DIFFERENT")}\n  play   {firstResults}\n  replay {play.Whole}"); return false;
        }
        if (askedAt < 0) { askedAt = waited; firstResults = play.Whole; play.Store().ContinueWith(t => { if (t.Exception != null) say(t.Exception.ToString()); Schedule(() => imported = true); }); return true; }
        if (!imported || waited - askedAt < 1500) return true; // the file follows the score a moment later
        var stored = scores.Query(s => s.ID == play.Kept!.ScoreInfo.ID);
        say($"stored: {stored != null}, hash {(stored?.Hash.Length ?? 0)} letters, files {string.Join(",", stored?.Files.Select(f => f.Filename) ?? [])}");
        if (stored == null || stored.Files.Count == 0) { say("REPLAY NONE"); return false; }
        string at = OriginalMap.PathOf(stored.Files[0].File.Hash)!; byte[] bytes = File.ReadAllBytes(at); say($"file {bytes.Length} bytes");
        if (keepAsked == "broken")
        {
            int refused = 0, read = 0; var dice = new Random(5);
            for (int i = 0; i < 300; i++)
            {
                var bad = (byte[])bytes.Clone(); if (i % 3 == 0) bad = bad[..dice.Next(bad.Length)]; else for (int k = 0; k < 3; k++) bad[dice.Next(i % 3 == 1 ? Math.Min(400, bad.Length) : bad.Length)] = (byte)dice.Next(256);
                try { ReplayFiles.Frames(new MemoryStream(bad)); read++; } catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { refused++; }
            }
            say($"300 damaged files: {refused} refused, {read} read as valid steps, no other error");
            File.WriteAllBytes(at, bytes[..(bytes.Length / 2)]);
        }
        else
        {
            var file = OsrFile.Read(new MemoryStream(bytes)); say($"as .osr: map={file.Map} mods={file.Mods} {file.N300}/{file.N100}/{file.N50}/{file.NMiss} geki={file.Gekis} katu={file.Katus} score={file.Score} combo={file.Combo} perfect={file.Perfect}");
            var again = new Ohno.CircleGame.Gameplay.PlaySession(OriginalMap.Find(stored.BeatmapInfo!, StableMods.Of(stored.Mods), StableMods.MirrorOf(stored.Mods), StableMods.ChangeOf(stored.Mods))!);
            var frames = Ohno.CircleGame.Gameplay.ReplayRun.Parse(file.Frames); var judge = new JudgedOnly(again); again.View = judge;
            Ohno.CircleGame.Gameplay.ReplayRun.Play(again, frames); var l = again.Ledger;
            if (again.Failed || play.GameplayState.HasFailed)
            {
                say($"FAILED at {judge.FailedAt} from the file alone, {player!.Clocked:0} in the play; last frame of the file {frames[^1].Time}");
                var other = judge.Points.Where(x => play.View!.Play!.ResultOf(x.Key, int.MaxValue) is { } was && was != x.Value).Select(x => $"note {x.Key} ({again.Objects[x.Key].Kind} {again.Objects[x.Key].Start}): file {x.Value}, play {play.View!.Play!.ResultOf(x.Key, int.MaxValue)}");
                int first = judge.Points.Where(x => play.View!.Play!.ResultOf(x.Key, int.MaxValue) is { } was && was != x.Value).Select(x => again.Objects[x.Key].Start).DefaultIfEmpty(int.MaxValue).Min();
                if (first < int.MaxValue) say("NEAR " + string.Join(" ", play.View!.Play!.Steps.Where(x => x.Time > first - 450 && x.Time < first + 300).Select(x => $"{x.Time}{(x.Sample ? "s" : "")}{(x.Changed ? "c" : "")}:{x.Buttons}@{x.Cursor.X:0},{x.Cursor.Y:0}")));
                say($"until then {judge.Points.Count} notes judged from the file; other results: " + string.Join("; ", other));
            }
            say($"OSR {(l.Score == file.Score && l.MaximumCombo == file.Combo && l.N300 == file.N300 && l.N100 == file.N100 && l.N50 == file.N50 && l.NMiss == file.NMiss ? "SAME" : "DIFFERENT")}: its frames alone give {l.N300}/{l.N100}/{l.N50}/{l.NMiss} score={l.Score} combo={l.MaximumCombo}");
            say("OSR at frame steps of 1, 2, 3, 6, 10, 16, 25 ms: " + string.Join(" ", new[] { 1, 2, 3, 6, 10, 16, 25 }.Select(gap =>
            {
                var s = new Ohno.CircleGame.Gameplay.PlaySession(OriginalMap.Find(stored.BeatmapInfo!, StableMods.Of(stored.Mods), StableMods.MirrorOf(stored.Mods), StableMods.ChangeOf(stored.Mods))!);
                Ohno.CircleGame.Gameplay.ReplayRun.Play(s, Ohno.CircleGame.Gameplay.ReplayRun.Parse(file.Frames), gap); return $"{s.Ledger.Score}" + (s.Failed ? $" [failed; {string.Join(" ", s.HealthCurve.TakeLast(3).Select(h => $"{h.Item1}:{h.Item2:0.000}"))}]" : "");
            })));
            // the play's own frame times with the file's input: is a difference only the frame rate?
            var own = new Ohno.CircleGame.Gameplay.PlaySession(OriginalMap.Find(stored.BeatmapInfo!, StableMods.Of(stored.Mods), StableMods.MirrorOf(stored.Mods), StableMods.ChangeOf(stored.Mods))!);
            Ohno.CircleGame.Gameplay.ReplayRun.Play(own, frames, 100000); var ol = own.Ledger;
            say($"OSR with no frames filled in: {ol.N300}/{ol.N100}/{ol.N50}/{ol.NMiss} score={ol.Score} combo={ol.MaximumCombo} failed={own.Failed}; stored {file.N300}/{file.N100}/{file.N50}/{file.NMiss} {file.Score} {file.Combo}");
            string copy = Path.Combine(Path.GetTempPath(), $"schair-test-{Environment.ProcessId}.osr"); File.WriteAllBytes(copy, bytes); say("copy: " + copy);
            // the score is thrown away and comes back from the file
            scores.Delete(stored); ReplayFiles.Use(scores, Dependencies.Get<osu.Game.Database.RealmAccess>(), null);
            var (back, known) = Task.Run(() => ReplayFiles.Import(copy)).GetAwaiter().GetResult();
            say($"back from the file: known={known}, score {back.TotalScore} (was {stored.TotalScore}), rank {back.Rank} (was {stored.Rank}), accuracy {back.Accuracy:R} (was {stored.Accuracy:R}), statistics {(back.Statistics.Where(x => x.Value > 0).OrderBy(x => x.Key).SequenceEqual(stored.Statistics.Where(x => x.Value > 0).OrderBy(x => x.Key)) ? "same" : "other: " + string.Join(",", back.Statistics) + " / " + string.Join(",", stored.Statistics))}");
            stored = back;
        }
        var score = scores.GetScore(stored)!; say($"frames before the ruleset reads them: {score.Replay.Frames.Count}");
        waited = 0; play.Exit(); screens!.Push(player = new TestPlayer { Watched = score }); told = false;
        return true;
    }

    private static void say(string text) { Console.WriteLine("TEST " + text); Logger.Log("TEST " + text); }
}

// What each note was worth until the play failed.
public sealed class JudgedOnly(Ohno.CircleGame.Gameplay.PlaySession session) : Ohno.CircleGame.Gameplay.IPlayView
{
    public readonly Dictionary<int, osu.Game.Rulesets.Scoring.HitResult> Points = []; public int FailedAt = -1;
    public void HeadJudged(Ohno.CircleGame.Gameplay.PlayObject o, bool hit) { }
    public void Judged(Ohno.CircleGame.Gameplay.PlayObject o, string name, int points)
    {
        if (FailedAt >= 0) return;
        Points[o.Index] = points switch { 300 => osu.Game.Rulesets.Scoring.HitResult.Great, 100 => osu.Game.Rulesets.Scoring.HitResult.Ok, 50 => osu.Game.Rulesets.Scoring.HitResult.Meh, _ => osu.Game.Rulesets.Scoring.HitResult.Miss };
    }
    public void Settled(Ohno.CircleGame.Gameplay.PlayObject o) { if (session.Failed && FailedAt < 0) FailedAt = session.Now; }
    public void Shaken(Ohno.CircleGame.Gameplay.PlayObject o) { }
    public void TrackingChanged(Ohno.CircleGame.Gameplay.PlayObject o, bool tracking) { }
    public void TickPassed(Ohno.CircleGame.Gameplay.PlayObject o, int time) { }
    public void SpinnerMoved(Ohno.CircleGame.Gameplay.PlayObject o, float turned) { }
    public void SpinnerBonus(Ohno.CircleGame.Gameplay.PlayObject o, int points) { }
    public void ComboBroken(int combo) { if (session.Failed && FailedAt < 0) FailedAt = session.Now; }
    public void HealthGained(double target) { }
}
public partial class TestPlayer() : Player(new PlayerConfiguration { ShowResults = false, AllowPause = false, AllowUserInteraction = false })
{
    // lazer's solo screen brings its own; the score list beside the playfield wants one.
    [Cached(typeof(IGameplayLeaderboardProvider))]
    private readonly EmptyGameplayLeaderboardProvider leaderboard = new();

    public SceneView? View => (DrawableRuleset?.Playfield as OhnoPlayfield)?.View;
    public int Notes => GameplayState.Beatmap.HitObjects.Count;
    public int Judged => ScoreProcessor.JudgedHits;
    public new long Score => ScoreProcessor.TotalScore.Value;
    public string Results
    {
        get
        {
            var s = ScoreProcessor.Statistics; int n(osu.Game.Rulesets.Scoring.HitResult r) => s.GetValueOrDefault(r);
            return $"300={n(osu.Game.Rulesets.Scoring.HitResult.Great)} 100={n(osu.Game.Rulesets.Scoring.HitResult.Ok)} 50={n(osu.Game.Rulesets.Scoring.HitResult.Meh)} miss={n(osu.Game.Rulesets.Scoring.HitResult.Miss)} score={ScoreProcessor.TotalScore.Value} maxcombo={ScoreProcessor.HighestCombo.Value} acc={ScoreProcessor.Accuracy.Value:0.0000} rank={ScoreProcessor.Rank.Value} health={HealthProcessor.Health.Value:0.000} failed={View?.Play?.Session?.Failed}";
        }
    }
    public new string State => $"clock {GameplayClockContainer.CurrentTime} running {GameplayClockContainer.IsRunning}, stable {DrawableRuleset.FrameStableClock.CurrentTime} waiting {DrawableRuleset.FrameStableClock.WaitingOnFrames.Value} catching up {DrawableRuleset.FrameStableClock.IsCatchingUp.Value}, failed {GameplayState.HasFailed}, health {HealthProcessor.Health.Value}, judged {ScoreProcessor.JudgedHits}, screen current {this.IsCurrentScreen()}";
    public Score? Watched, Kept;
    public string Whole => $"{Results} health={HealthProcessor.Health.Value:R}";
    public Task Store()
    {
        Kept = base.Score.DeepClone(); ScoreProcessor.PopulateScore(Kept.ScoreInfo); Kept.ScoreInfo.Hash = base.Score.ScoreInfo.Hash;
        return ImportScore(Kept);
    }
    // As lazer's replay screen does it.
    protected override void PrepareReplay()
    {
        if (Watched != null) { DrawableRuleset.SetReplayScore(Watched); return; }
        string? dumped = Environment.GetEnvironmentVariable("OHNO_REPLAY");
        if (dumped is { Length: > 0 } dump) // a replay unpacked by osr_info.py --dump
        {
            var replay = new osu.Game.Replays.Replay();
            // The original never goes back for a stored frame; lazer would sort such a frame to the front, so it is left out here.
            int latest = int.MinValue;
            foreach (var f in Ohno.CircleGame.Gameplay.ReplayRun.Parse(File.ReadAllLines(dump)[1]).Where(f => f.Time >= latest && (latest = f.Time) == f.Time)) replay.Frames.Add(new OhnoReplayFrame(f.Time, f.Cursor, f.Keys));
            DrawableRuleset.SetReplayScore(new Score { Replay = replay });
        }
        if (GameplayState.Mods.OfType<osu.Game.Rulesets.Mods.ICreateReplayData>().FirstOrDefault() is { } watched) DrawableRuleset.SetReplayScore(new Score { Replay = watched.CreateReplayData(GameplayState.Beatmap, GameplayState.Mods).Replay }); else if (dumped is null or "") base.PrepareReplay();
    }
    protected override bool PauseOnFocusLost => false;
    protected override osu.Game.Screens.Ranking.ResultsScreen CreateResults(ScoreInfo score) => throw new NotSupportedException();

    protected override bool CheckModsAllowFailure() => LiveInput.File != null && base.CheckModsAllowFailure();
    public double Clocked => DrawableRuleset.FrameStableClock.CurrentTime;

    // Brings the song to a time and stops it there; true once it stands. lazer runs nothing while paused and ignores jumps
    // of more than 500 ms, so it goes in short steps with the clock running. It lands within a frame or two of the time.
    public static double Now;
    private (int At, int Ms)? stall = Environment.GetEnvironmentVariable("OHNO_STALL")?.Split(':') is { Length: 2 } s ? (int.Parse(s[0]), int.Parse(s[1])) : null;
    private readonly System.Diagnostics.Stopwatch playing = new();
    private long skipped; private (int From, int To, int Step)? skips = Environment.GetEnvironmentVariable("OHNO_SKIPS")?.Split(':') is { Length: 3 } j ? (int.Parse(j[0]), int.Parse(j[1]), int.Parse(j[2])) : null;
    public void GoTo(double time) => GameplayClockContainer.Seek(time);
    private double failedFor;
    public bool RunToEnd(Action<string> say)
    {
        if (!playing.IsRunning)
        {
            playing.Start();
            if (int.TryParse(Environment.GetEnvironmentVariable("OHNO_FROM"), out int from)) GameplayClockContainer.Seek(from);
            var ends = GameplayState.Beatmap.HitObjects.Cast<OhnoHitObject>().OrderByDescending(h => h.EndTime).Take(6);
            say("last to end: " + string.Join(" | ", ends.Select(h => $"note {h.Index} {h.StartTime:0} -> {h.EndTime:0}")));
        }
        if (stall is { } hold && Clocked >= hold.At) { stall = null; say($"held at {Clocked:0}"); Thread.Sleep(hold.Ms); }
        // OHNO_SKIPS=134847:293053:5000 skips ahead in steps from one time to another, 80 ms apart, as holding the arrow key does.
        if (skips is { } k && Clocked >= k.From && playing.ElapsedMilliseconds - skipped > 80)
        {
            skipped = playing.ElapsedMilliseconds; double to = GameplayClockContainer.CurrentTime + k.Step;
            if (to > k.To) { skips = null; say($"skips done at {Clocked:0}, judged {Judged}, {Results}"); } else GameplayClockContainer.Seek(to);
        }
        double end = GameplayState.Beatmap.HitObjects.Max(h => ((OhnoHitObject)h).EndTime);
        bool complete = ScoreProcessor.HasCompleted.Value;
        if (!complete && !(GameplayState.HasFailed && (failedFor += Time.Elapsed) > 1500) && Clocked < end + 4000 && playing.ElapsedMilliseconds < 55000) return false;
        say($"END finished={complete} failed={GameplayState.HasFailed} judged {Judged}/{Notes} at {Clocked:0} (last note ends {end:0}, song {GameplayClockContainer.CurrentTime:0}) {Results}");
        foreach (var d in DrawableRuleset.Playfield.AllHitObjects.Where(d => !d.Judged).Take(8)) say($"  no result: note {((OhnoHitObject)d.HitObject).Index} at {d.HitObject.StartTime}, rules say {View?.Play?.ResultOf(((OhnoHitObject)d.HitObject).Index, double.MaxValue)?.ToString() ?? "nothing"}");
        return true;
    }
    private static readonly bool real = Environment.GetEnvironmentVariable("OHNO_REAL") == "1"; // the song at its own speed, no jumps
    protected override void Update() { Now = DrawableRuleset?.FrameStableClock.CurrentTime ?? 0; base.Update(); }
    public bool HoldAt(int time)
    {
        if (real && DrawableRuleset.FrameStableClock.CurrentTime < time) { if (!GameplayClockContainer.IsRunning) GameplayClockContainer.Start(); return false; }
        double at = DrawableRuleset.FrameStableClock.CurrentTime, clock = GameplayClockContainer.CurrentTime;
        if (Math.Abs(at - time) <= 20) { if (GameplayClockContainer.IsRunning) GameplayClockContainer.Stop(); return true; }
        if (!GameplayClockContainer.IsRunning) GameplayClockContainer.Start();
        if (Math.Abs(at - clock) < 40) GameplayClockContainer.Seek(Math.Clamp(time, at - 400, at + 400));
        return false;
    }
}

public partial class LiveInput(string dump) : osu.Framework.Testing.Input.ManualInputManager
{
    public static string? File => Environment.GetEnvironmentVariable("OHNO_LIVE") is { Length: > 0 } f ? f : null;
    private readonly Ohno.CircleGame.Gameplay.ReplayFrame[] frames = Ohno.CircleGame.Gameplay.ReplayRun.Parse(System.IO.File.ReadAllText(dump)).ToArray();
    private int next, held;
    private static readonly int late = int.Parse(Environment.GetEnvironmentVariable("OHNO_LATE") ?? "0"); // every key and move this many ms later (negative: earlier)
    private readonly SpeedLog speed = new();
    private static readonly bool mouse = Environment.GetEnvironmentVariable("OHNO_BUTTONS") == "mouse";

    // True once the song is at the end time or lazer has failed the play.
    public bool Play(TestPlayer player, int end)
    {
        double now = player.Clocked;
        if (now >= end || player.GameplayState.HasFailed) return true;
        if (speed.Of(player) is { } told) Console.WriteLine(told);
        now -= late;
        for (; next < frames.Length && frames[next].Time <= now; next++)
        {
            var f = frames[next];
            var at = new Ohno.CircleGame.Rendering.WindowMapping((int)DrawWidth, (int)DrawHeight).ToWindow(f.Cursor);
            MoveMouseTo(ToScreenSpace(new osuTK.Vector2(at.X, at.Y)));
            int want = ((f.Keys & 5) != 0 ? 1 : 0) | ((f.Keys & 10) != 0 ? 2 : 0) | ((f.Keys & 16) != 0 ? 4 : 0);
            if (((want ^ held) & 4) != 0) { if ((want & 4) != 0) PressKey(osuTK.Input.Key.C); else ReleaseKey(osuTK.Input.Key.C); }
            for (int bit = 1; bit <= 2; bit++)
            {
                if (((want ^ held) & bit) == 0) continue;
                bool down = (want & bit) != 0;
                if (mouse) { var b = bit == 1 ? osuTK.Input.MouseButton.Left : osuTK.Input.MouseButton.Right; if (down) PressButton(b); else ReleaseButton(b); }
                else { var k = bit == 1 ? osuTK.Input.Key.Z : osuTK.Input.Key.X; if (down) PressKey(k); else ReleaseKey(k); }
            }
            held = want;
        }
        return false;
    }
}

sealed class NoteLog : Ohno.CircleGame.Gameplay.IPlayView
{
    public readonly HashSet<int> Done = [];
    public void Judged(Ohno.CircleGame.Gameplay.PlayObject o, string name, int points) => Done.Add(o.Index);
    public void HeadJudged(Ohno.CircleGame.Gameplay.PlayObject o, bool hit) { } public void Settled(Ohno.CircleGame.Gameplay.PlayObject o) { }
    public void Shaken(Ohno.CircleGame.Gameplay.PlayObject o) { } public void TrackingChanged(Ohno.CircleGame.Gameplay.PlayObject o, bool tracking) { }
    public void TickPassed(Ohno.CircleGame.Gameplay.PlayObject o, int time) { } public void SpinnerMoved(Ohno.CircleGame.Gameplay.PlayObject o, float turned) { }
    public void SpinnerBonus(Ohno.CircleGame.Gameplay.PlayObject o, int points) { } public void ComboBroken(int combo) { } public void HealthGained(double target) { }
}

// The song's speed every two seconds, for the mod Adaptive Speed.
sealed class SpeedLog
{
    private double next = double.MinValue;
    public string? Of(TestPlayer player)
    {
        if (player.Clocked < next || player.GameplayState.Mods.OfType<OhnoAdaptiveSpeed>().FirstOrDefault() is not { } mod) return null;
        next = player.Clocked + 2000;
        return $"TEST SPEED at {player.Clocked:0}: {mod.SpeedChange.Value:0.000}";
    }
}
