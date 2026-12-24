using System.Runtime;
using Ohno.Ruleset;
using osu.Framework.Screens;

// OHNO_PLAYS=<plays>,<seconds each>: enters and leaves the same map several times. lazer switches .NET to LowLatency during a
// play, so this does too. After each play everything unused is cleaned up; what of the old play is still there is a leak.
public class LeakTest(Action<string> say, Func<bool> inFront)
{
    public static readonly int[]? Asked = Environment.GetEnvironmentVariable("OHNO_PLAYS")?.Split(',').Select(int.Parse).ToArray();
    private readonly List<(string Name, WeakReference Thing)> seen = [];
    private readonly System.Diagnostics.Stopwatch clock = new();
    // OHNO_REWINDS=<n>: in every play the song goes back to its start n times, one second apart, which starts new scenes.
    private static readonly int rewinds = int.TryParse(Environment.GetEnvironmentVariable("OHNO_REWINDS"), out int n) ? n : 0;
    private int back; private double nextBack;
    private static string used() { using var p = System.Diagnostics.Process.GetCurrentProcess(); return $"{p.PrivateMemorySize64 / 1e6:0} MB private, heap {GC.GetTotalMemory(false) / 1e6:0} MB"; }
    // OHNO_ALLOC=1: also which kinds of objects are made most (.NET tells one for about every 100 KB).
    private readonly Made? told = Environment.GetEnvironmentVariable("OHNO_ALLOC") == "1" ? new Made() : null;
    private static string sizes() { var g = GC.GetGCMemoryInfo(GCKind.Any).GenerationInfo; return ", gen0/1/2/large MB: " + string.Join("/", g.ToArray().Take(4).Select(x => $"{x.SizeAfterBytes / 1e6:0}")); }
    private sealed class Made : System.Diagnostics.Tracing.EventListener
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> kinds = new();
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource s)
        { if (s.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(s, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)1); }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (kinds == null || e.EventName?.StartsWith("GCAllocationTick") != true || e.PayloadNames is not { } names || e.Payload is not { } load) return;
            string type = load[names.IndexOf("TypeName")] as string ?? "?"; bool large = Convert.ToInt32(load[names.IndexOf("AllocationKind")]) == 1;
            kinds.AddOrUpdate((large ? "LARGE " : "") + type, 1, (_, n) => n + 1);
        }
        public void Tell(Action<string> say)
        {
            var now = kinds.ToArray(); kinds.Clear();
            foreach (var k in now.OrderByDescending(k => k.Value).Take(7)) say($"      {k.Value,6} MBtick {k.Key}");
        }
    }
    private int play, second, frames, front; private long made; private bool left; private GCLatencyMode before;

    // True while the game should go on. "next" enters the map again.
    public bool Update(ref TestPlayer? player, Action next)
    {
        if (!left)
        {
            if (player?.View is not { Scene: not null } view || !player.IsCurrentScreen()) return true;
            if (!clock.IsRunning)
            {
                before = GCSettings.LatencyMode; GCSettings.LatencyMode = GCLatencyMode.LowLatency; GC.Collect(0);
                clock.Restart(); second = 0; frames = 0; front = 0; back = 0; nextBack = 2; say($"play {play + 1} entered: {used()}"); made = GC.GetTotalAllocatedBytes(); play++;
                seen.Add(("Player", new(player))); seen.Add(("SceneView", new(view))); seen.Add(("Scene", new(view.Scene))); seen.Add(("Play", new(view.Play)));
            }
            frames++; if (inFront()) front++;
            if (rewinds == 0 && clock.Elapsed.TotalSeconds >= second + 10) { second += 10; say($"  {second} s: {used()}, at {player.Clocked:0}{sizes()}"); told?.Tell(say); }
            if (back < rewinds)
            {
                if (clock.Elapsed.TotalSeconds < nextBack) return true;
                if (back > 0) say($"  rewind {back}: {used()}");
                back++; player.GoTo(back % 2 == 1 ? 3000 : 1000); nextBack = clock.Elapsed.TotalSeconds + 1; return true;
            }
            if (clock.Elapsed.TotalSeconds < Math.Max(Asked![1], nextBack)) return true;
            if (rewinds > 0) say($"  rewind {back}: {used()}");
            double s = clock.Elapsed.TotalSeconds; long all = GC.GetTotalAllocatedBytes() - made;
            say($"play {play}: {frames / s:0} updates/s (window in front {100 * front / frames} %), {all / 1e6 / s:0.0} MB made per second, {all / 1e3 / frames:0.0} KB per update, heap {GC.GetTotalMemory(false) / 1e6:0} MB, clean-ups so far {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            GCSettings.LatencyMode = before; player.ValidForResume = false; player.Exit(); player = null; left = true; clock.Restart(); return true;
        }
        if (clock.Elapsed.TotalSeconds < 3) return true;
        say($"left play {play}, before the test cleans up: {used()}");
        for (int i = 0; i < 3; i++) { GC.Collect(2, GCCollectionMode.Forced, true); GC.WaitForPendingFinalizers(); }
        say($"after play {play}: {GC.GetTotalMemory(true) / 1e6:0} MB in use; still there: " + string.Join(", ", seen.GroupBy(x => x.Name).Select(g => $"{g.Key} {g.Count(x => x.Thing.IsAlive)} of {play}")));
        clock.Reset(); left = false;
        if (play >= Asked![0]) return false;
        next(); return true;
    }
}
