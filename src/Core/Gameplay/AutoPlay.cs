using System.Numerics;
using Ohno.CircleGame.Rendering;

namespace Ohno.CircleGame.Gameplay;

// How Auto moves the cursor. Original is osu!'s own way and the default; the others are cursor dances(CursorDance.cs).
public enum AutoStyle { Original, Flower, Bezier, Circular, Aggressive, Momentum, Linear, Spline, Axis, ExGon, Pippi }

// The frames of the Auto and Autopilot mods, made like the original makes them when a play starts:
// the cursor goes from object to object in 60 Hz steps, easing out, starting one approach time minus 100 ms before each object.
// The play then runs as a replay of these frames; Autopilot takes only the places.
public static class AutoPlay
{
    private const int left = 1, right = 2; // mouse buttons as stored in replays

    public static IReadOnlyList<ReplayFrame> Frames(PlaySession play, DanceOptions? dance = null)
    {
        var frames = original(play);
        // Autopilot always moves osu!'s way: there the cursor has to wait on each note for the player's click.
        return dance == null || dance.Style == AutoStyle.Original || (play.Map.Mods & GameMods.Autopilot) != 0 ? frames : CursorDance.Frames(play, frames, dance);
    }

    private static List<ReplayFrame> original(PlaySession play)
    {
        var mods = play.Map.Mods; bool pilot = (mods & GameMods.Autopilot) != 0; var ease = pilot ? Ease.InOutCubic : Ease.Out;
        double rate = play.Map.ClockRate;
        double real(double song) => song / rate;
        float step = (float)(16.666666666666668 * rate); int reaction = (int)(100.0 * rate);
        Vector2 middle = new(256, 192);
        var all = new List<ReplayFrame>(); int presses = 0; // presses in a row without a move of its own
        var objects = play.Objects; int first = objects[0].Start;
        put(new(-100000, new(256, 500), 0)); put(new(first - 1500, new(256, 500), 0)); put(new(first - 1000, middle, 0));

        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i]; bool spins = o.Kind == ScoreObjectKind.Spinner;
            if (pilot && i > 0) wait(objects[i - 1], o);
            Vector2 goal = o.Position, last = all[^1].Cursor; var way = ease; float turn = -1;
            if (spins)
            {
                // To the edge of a circle of 50 round the middle, along its tangent.
                goal = last; Vector2 to = middle - goal; float far = to.Length();
                if (far > 50)
                {
                    float along = (float)Math.Sqrt(far * far - 2500f), angle = (float)Math.Asin(50f / far);
                    turn = angle > 0 ? -1 : 1;
                    to.X = to.X * (float)Math.Cos(angle) - to.Y * (float)Math.Sin(angle);
                    to.Y = to.X * (float)Math.Sin(angle) + to.Y * (float)Math.Cos(angle); // with the new X: the original's own slip
                    goal += Vector2.Normalize(to) * along; way = Ease.In;
                }
                else goal = far > 0 ? middle - to * (50f / far) : middle + new Vector2(0, -50);
            }

            var rest = all[^1];
            int leave = o.Start - (int)Math.Max(0.0, play.Preempt - reaction);
            if (leave > rest.Time) put(rest = rest with { Time = leave });
            double gap = real(o.Start - rest.Time);
            if (gap > 0 && ((rest.Cursor - goal).Length() > play.HitRadius * (1.5 + 100.0 / gap) || gap >= 266))
            {
                for (float t = rest.Time + step; t < o.Start; t += step) put(new((int)t, between(rest.Cursor, goal, t, rest.Time, o.Start, way), rest.Keys));
                presses = 0;
            }
            else presses++;

            int hand = presses % 2 == 0 ? left : right;
            Vector2 end = o.Slider?.Definition.EndPosition ?? goal;
            if (spins) end = o.Position;
            var press = new ReplayFrame(o.Start, goal, hand); var release = new ReplayFrame(o.End + (spins ? 1 : 0), end, 0);
            int before = place(press.Time) - 1;
            if (before >= 0 && all[before].Keys is var held && held != 0)
            {
                // The button before is still down: the other hand takes this one, and nothing lets go in between.
                if (held == hand) press = press with { Keys = hand = (left | right) & ~hand };
                int until = place(release.Time);
                if (before < all.Count - 1) all.RemoveRange(before + 1, Math.Max(0, until - (before + 1)));
                for (int k = before + 1; k < all.Count; k++) if (k < all.Count - 1 || all[k].Keys == held) all[k] = all[k] with { Keys = hand };
            }
            put(press);
            if (spins)
            {
                Vector2 away = goal - middle; float start = away.Length() == 0 ? 0 : (float)Math.Atan2(away.Y, away.X);
                Vector2 round(double time) { float a = (float)real(time) * turn / 20f + start; return middle + new Vector2((float)(Math.Cos(a) * 50), (float)(Math.Sin(a) * 50)); }
                for (float t = o.Start + step; t < o.End; t += step) put(new((int)t, round(t - (float)o.Start), hand));
                put(new(o.End, round(o.End - o.Start), hand)); release = release with { Cursor = round(o.End - o.Start) };
            }
            else if (o.Slider is { } slider)
            {
                int shown = 0;
                foreach (var m in slider.Definition.Movements)
                {
                    if (shown != 0 && m.EndTime - shown < step) continue;
                    if (m.EndTime - m.StartTime > step * 2f) for (float t = m.StartTime + step; t < m.EndTime; t += step) put(new((int)t, between(m.From, m.To, t, m.StartTime, m.EndTime, Ease.None), hand));
                    else { put(new(m.StartTime, m.From, hand)); shown = m.StartTime; }
                }
                put(new(o.End, end, hand));
            }
            if (all[^1].Time <= release.Time) put(release);
        }
        return all;

        // Autopilot rests on an object for its hit window and is early at the next one.
        void wait(PlayObject a, PlayObject b)
        {
            foreach (var (after, early) in new[] { (play.Window50, 400), (play.Window50, play.Window50), (play.Window100, play.Window100) })
            {
                if (b.Start - early <= a.End + after + 50) continue;
                if (a.Kind != ScoreObjectKind.Spinner && b.Start - a.End < 1000) put(new(a.End + after, a.Slider?.Definition.EndPosition ?? a.Position, 0));
                if (b.Kind != ScoreObjectKind.Spinner) put(new(b.Start - early, b.Position, 0));
                return;
            }
        }
        // Behind all frames of the same time.
        int place(int time) { int low = 0, high = all.Count; while (low < high) { int mid = (low + high) / 2; if (all[mid].Time <= time) low = mid + 1; else high = mid; } return low; }
        void put(ReplayFrame f) { if (all.Count == 0 || all[^1].Time <= f.Time) all.Add(f); else all.Insert(place(f.Time), f); }
    }

    private static Vector2 between(Vector2 a, Vector2 b, double now, double start, float end, Ease ease)
    {
        float t = (float)(now - start), length = (float)(end - start);
        if (t == 0 || length == 0) return a;
        double p = ease switch { Ease.Out => 1 - (1 - (double)t / length) * (1 - (double)t / length), Ease.In => (double)t / length * t / length, Ease.InOutCubic => cubic((double)t / length * 2), _ => (double)t / length };
        return new((float)((b.X - a.X) * p + a.X), (float)((b.Y - a.Y) * p + a.Y));
        static double cubic(double p) => p < 1 ? p * p * p / 2 : ((p - 2) * (p - 2) * (p - 2) + 2) / 2;
    }
}
