using System.Runtime;

namespace Ohno.Ruleset;

// lazer reads a giant map anew for nearly every screen: each time about 1 GB of leavings that .NET keeps for itself.
// This gives them back. Ordinary maps never get near the limits. It must not wait for quiet: a real lazer is never
// quiet (library, chat, panels), and an earlier version that did wait never ran there at all.
internal static class Housekeeper
{
    private const long much = 400L << 20, busy = 100L << 20;
    private const int every = 1500, patience = 3; // looks to wait for a quiet moment before it is done anyway
    private static Timer? timer;
    private static long kept, made, madeAtLight, toldAt, tidiedAt;
    private static int working, again, waited;
    public static int Playing; // plays on the screen or behind the results
    public static bool Off; // only for lazer's own rulesets in the memory test

    public static void Install()
    {
        if (timer != null || Off) return;
        kept = GC.GetGCMemoryInfo().TotalCommittedBytes; made = GC.GetTotalAllocatedBytes();
        timer = new Timer(_ => look(), null, every, every);
    }

    private static long held() => Math.Max(GC.GetGCMemoryInfo().TotalCommittedBytes, GC.GetTotalMemory(false));

    private static void look()
    {
        if (Interlocked.Exchange(ref working, 1) == 1) return;
        try
        {
            long now = GC.GetTotalAllocatedBytes(), lately = now - made; made = now;
            bool inPlay = Playing > 0 || GCSettings.LatencyMode == GCLatencyMode.LowLatency;
            long before = held();
            // For the log of a game that grows: what it holds and what kind of moment this is, at most twice a minute.
            if (before - kept >= much && Environment.TickCount64 - toldAt > 30000)
            {
                toldAt = Environment.TickCount64;
                osu.Framework.Logging.Logger.Log($"schair: .NET holds {before >> 20} MB, {(before - kept) >> 20} more than after the last clean-up; {(lately >> 20) * 1000 / every} MB made a second, plays {Playing}, {GCSettings.LatencyMode}");
            }
            if (inPlay)
            {
                // A play: only the kind that works beside it. The room is used again instead of growing.
                // Its count is its own: the full clean-up stays due for when the play is over.
                waited = 0;
                if (now - madeAtLight < much) return;
                madeAtLight = now;
                GC.Collect(2, GCCollectionMode.Forced, false, false);
                return;
            }
            // What a screen held is often let go only a little later, so a clean-up is followed by one more.
            if (again > 0 && --again == 0) { tidy(before, true); return; }
            if (before - kept < much) { waited = 0; return; }
            // It stops the game for a moment, so not again and again when something keeps making that much.
            if (before - kept < 3 * much && Environment.TickCount64 - tidiedAt < 20000) return;
            // Something is loading: better wait a little, but not for ever.
            if (lately > busy && ++waited < patience) return;
            tidy(before, false);
        }
        finally { Volatile.Write(ref working, 0); }
    }

    private static void tidy(long before, bool second)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        waited = 0; tidiedAt = Environment.TickCount64; again = second ? 0 : 5;
        kept = GC.GetGCMemoryInfo().TotalCommittedBytes; made = madeAtLight = GC.GetTotalAllocatedBytes();
        osu.Framework.Logging.Logger.Log($"schair: gave back {before - kept >> 20} MB of memory in {clock.ElapsedMilliseconds} ms, {kept >> 20} MB left");
    }
}
