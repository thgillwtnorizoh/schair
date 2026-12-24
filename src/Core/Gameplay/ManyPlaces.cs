using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

// A replay that no hand can play, for the "wow!" mod: the original takes stored frames of the same time one after the other,
// so one cursor can be on every note that is due. The frames are tried on a session of their own while they are made: it tells which
// note a click would hit and which slider or spinner takes the input. Only one of those does at a time, so of sliders that
// overlap the later one gets nothing until the earlier one is over: this no replay can change.
public static class ManyPlaces
{
    private static readonly Vector2 middle = SpinnerState.DisplayCenter;

    public static IReadOnlyList<ReplayFrame> Frames(PlaySession play)
    {
        var all = new List<ReplayFrame>(); var objects = play.Objects;
        int step = Math.Max(1, (int)(16.666666666666668 * play.Map.ClockRate)); // spinners want 60 Hz
        int first = objects.Min(o => o.Start), last = objects.Max(o => Math.Max(o.Start, o.End)) + play.Window50 + 2;

        // The moments that count: each start, each point of a slider, and each end with the moment after it, when the next one is let in.
        var moments = new SortedSet<int>();
        foreach (var o in objects)
        {
            moments.Add(from(o)); moments.Add(o.Start); moments.Add(o.End); moments.Add(o.End + 1);
            if (o.Slider != null) foreach (var c in o.Slider.Checkpoints) if (c.Definition.Time > o.Start && c.Definition.Time < o.End) moments.Add((int)c.Definition.Time);
        }
        int[] times = [.. moments]; int next = 0;
        var notes = objects.Where(o => o.Head != null).OrderBy(from).ThenBy(o => o.Index).ToArray(); int seen = 0;
        var due = new List<PlayObject>();

        // A button stays down from before the first note to the end, the left and the right side in turn: letting go would make the
        // next hold a click too, which could hit a note far too early.
        int keys = 5; Vector2 at = new(256, 500);
        all.Add(new(-100000, at, 0)); all.Add(new(first - 1500, at, 0));
        int now = first - 1000; put(at);

        while (now < last && !play.Failed)
        {
            while (next < times.Length && times[next] <= now) next++;
            int before = now; now = Math.Min(now + step, next < times.Length ? times[next] : int.MaxValue);
            int made = all.Count;

            // 1. The held slider first: every frame takes one due point, wherever the cursor is.
            if (play.Holder(now) is { Done: false } held)
            {
                if (held.Slider is { } slider)
                    do put(ball(slider)); while (!held.Done && !play.Failed && slider.ProcessedCheckpoints < slider.Checkpoints.Count && slider.Checkpoints[slider.ProcessedCheckpoints].Definition.Time <= now);
                else if (held.Spinner is { } spinner) put(turn(spinner));
            }

            // 2. Every note that is due, each with a click of its own. One hit can make way for another.
            while (seen < notes.Length && from(notes[seen]) <= now) due.Add(notes[seen++]);
            bool clicked = false;
            for (bool again = due.Count > 0; again && !play.Failed;)
            {
                again = false;
                due.RemoveAll(o => o.Done || o.Head!.Result != Judgement.Pending || o.Start + play.Window50 < now);
                foreach (var o in due)
                {
                    if (o.Done || o.Head!.Result != Judgement.Pending || place(o) is not { } spot) continue;
                    keys = 15 - keys; put(spot); again = clicked = true;
                    if (play.Failed) break;
                }
            }

            // 3. Back to what is held, or on the way to the next note.
            if (play.Failed) break;
            if (play.Holder(now) is { Done: false } still && (clicked || all.Count == made))
                put(still.Slider is { } s ? ball(s) : turn(still.Spinner!));
            else if (all.Count == made)
            {
                if (seen < notes.Length && notes[seen] is var goal && finite(goal.Position)) at = Vector2.Lerp(at, goal.Position, Math.Clamp((now - before) / (float)Math.Max(1, from(goal) - before), 0, 1));
                put(at);
            }
        }
        all.Add(new(now + 1, at, 0));
        return all;

        // When a note is clicked: on its time, but a slider without length a little before, as the first frame at its time ends it.
        static int from(PlayObject o) => o.Slider != null && o.End <= o.Start ? o.Start - 8 : o.Start;

        void put(Vector2 cursor)
        {
            at = new(Math.Clamp(cursor.X, -500, 1000), Math.Clamp(cursor.Y, -500, 1000));
            var f = new ReplayFrame(now, at, keys);
            play.Frame(now, at, f.Buttons, true, all[^1].Time < first - 1000 ? 0 : now - all[^1].Time); all.Add(f);
        }

        Vector2 ball(SliderState slider) => slider.Definition.RequiredPosition(now) is var p && finite(p) ? p : at;

        // A little more than the 477 turns a minute that count, from where the last frame left the angle.
        Vector2 turn(SpinnerState spinner)
        {
            double angle = (spinner.PreviousAngle ?? -Math.PI / 2 - 0.9) + 0.9;
            return middle + new Vector2((float)(Math.Cos(angle) * 50), (float)(Math.Sin(angle) * 50));
        }

        // Where a click hits this note and not one that lies over it: its middle, or somewhere near its edge.
        Vector2? place(PlayObject o)
        {
            if (!finite(o.Position)) return null;
            if (hits(o.Position)) return o.Position;
            foreach (float far in new[] { 0.95f, 0.6f })
                for (int i = 0; i < 16; i++)
                {
                    var (y, x) = Math.SinCos(i * Math.PI / 8); var spot = o.Position + new Vector2((float)x, (float)y) * (play.HitRadius * far);
                    if (hits(spot)) return spot;
                }
            return null;
            bool hits(Vector2 spot) => spot.X is >= -500 and <= 1000 && spot.Y is >= -500 and <= 1000 && play.Target(spot, now) == o;
        }
    }

    private static bool finite(Vector2 p) => float.IsFinite(p.X + p.Y);
}
