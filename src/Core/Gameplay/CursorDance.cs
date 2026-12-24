// Cursor dances for Auto. The shapes and their numbers are translated from danser-go (app/dance/movers, spinners, schedulers),
// Copyright (c) 2018-2026 Sebastian Krajewski, GNU General Public License version 3.
// THIS FILE IS THEREFORE UNDER THE GPL VERSION 3: a program handed out to others with it has to follow that licence as a whole.
// Changed from danser (December 2026): keys and their times are those of schair's own Auto, the dance only moves the cursor between and on the
// notes; notes at the same time are not moved apart by a ms; way points of huge pauses are spread; long pauses count as at most one
// second in some shapes; a spinner can keep osu!'s own circle. Left out: danser's TAG and battle settings. Not part of the original osu!.
using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

// Danced: between the head, ticks, repeats and end of a slider the cursor moves as if they were notes, instead of following the ball.
public enum SliderDance { Off, Always, Random }

// What the cursor draws on a spinner. Original: Auto's own circle.
public enum SpinnerDance { Circle, Heart, Triangle, Square, Cube, Original }

// danser's settings of each dance, with its default numbers. Angles in degrees.
public sealed record DanceOptions(AutoStyle Style = AutoStyle.Original, SliderDance Sliders = SliderDance.Off)
{
    public SpinnerDance Spinners { get; init; } = SpinnerDance.Circle; public double SpinnerRadius { get; init; } = 100; public double SpinnerX { get; init; } public double SpinnerY { get; init; }
    public double FlowerAngle { get; init; } = 90; public double FlowerReach { get; init; } = 0.666; public double FlowerStreamAngle { get; init; } = 90;
    public int FlowerLongJump { get; init; } = -1; public double FlowerLongReach { get; init; } = 0.7; public bool FlowerLongOnStack { get; init; } // LongJump: pauses longer than this many ms swing by their length; -1 = never
    public double BezierPull { get; init; } = 60; public double BezierSliderPull { get; init; } = 3;
    public double CircularRadius { get; init; } = 1; public int CircularStream { get; init; } = 130;
    public bool MomentumStream { get; init; } = true; public double MomentumStreamReach { get; init; } = 0.7; public double MomentumAngle { get; init; } = 90; public double MomentumArea { get; init; } = 40; public bool MomentumInvert { get; init; } = true;
    public double MomentumReach { get; init; } = 0.6; public double MomentumOut { get; init; } = 0.45; public double MomentumLong { get; init; } = 2; public int MomentumTrigger { get; init; } = 500; public bool MomentumSkipStacks { get; init; }
    public bool LinearWait { get; init; } = true; public int LinearReaction { get; init; } = 100; public bool LinearChoppy { get; init; }
    public bool SplineTurns { get; init; } public bool SplineHalfCircles { get; init; } = true; public bool SplineWobble { get; init; } = true; public double SplineWobbleScale { get; init; } = 0.67;
    public int ExGonDelay { get; init; } = 50;
    public double PippiSpeed { get; init; } = 1.6; public double PippiRadius { get; init; } = 0.98; public double PippiSpinnerRadius { get; init; } = 100;
}

public static class CursorDance
{
    private const int step = 4;
    private const float pi = MathF.PI;

    // A note as the dances see it. Long: slider or spinner; In and Out: the direction against its first and along its last movement.
    // Danced: a point inside a slider. Other: the place of the second note when one double tap takes two. Raw: without the stack's shift.
    private readonly record struct Stop(int Start, int End, Vector2 From, Vector2 To, PlayObject? Held = null, float In = 0, float Out = 0, float InSpeed = 0, float OutSpeed = 0)
    {
        public bool Long => Held != null;
        public bool Spins => Held?.Kind == ScoreObjectKind.Spinner;
        public bool Danced { get; init; }
        public Vector2 Own { get; init; } = From;
        public Vector2? Other { get; init; }
        public Vector2 Raw { get; init; } = From;
        public bool Part { get; init; } // a piece of a spinner with notes inside
    }

    // When keys go up and down stays Auto's. The cursor is the dance's, and is on every note when Auto presses it.
    public static IReadOnlyList<ReplayFrame> Frames(PlaySession play, IReadOnlyList<ReplayFrame> auto, DanceOptions options, Random? random = null)
    {
        var mover = new Mover(options, play); var stops = queue(play, auto, options, mover, random ?? Random.Shared);
        var all = new List<ReplayFrame>(auto.Count * 4); int next = 0, keys = 0;
        void add(long t, Vector2 p, int k) { int time = all.Count > 0 ? Math.Max(all[^1].Time, (int)t) : (int)t; all.Add(new(time, p, keys = k)); }
        // Auto's key changes before this time, at the place the dance is at.
        void press(long until, Func<long, Vector2> place) { for (; next < auto.Count && auto[next].Time < until; next++) if (auto[next].Keys != keys) add(auto[next].Time, place(auto[next].Time), auto[next].Keys); }
        void move(long from, long to, int fine, Func<long, Vector2> place)
        {
            int wide = (int)Math.Max(fine, (to - from) / 15000);
            for (long t = from + wide; t < to; t += wide) { press(t, place); add(t, place(t), keys); }
            press(to, place);
        }
        while (next < auto.Count && auto[next].Time < stops[0].Start) all.Add(auto[next++]);

        for (int i = 0; i < stops.Count;)
        {
            var s = stops[i]; int end = s.End, first = i++; Vector2 here = all.Count > 0 ? all[^1].Cursor : s.From;
            if (s.Long)
            {
                Vector2 on(long t) => mover.On(s, t, auto) + mover.Shift(s, t);
                press(s.Start, _ => here); bool any = false;
                for (; next < auto.Count && auto[next].Time == s.Start; next++) { any = true; add(s.Start, on(s.Start), auto[next].Keys); }
                if (!any) add(s.Start, on(s.Start), keys);
                move(s.Start, s.End, !s.Spins ? step : options.Spinners == SpinnerDance.Cube ? 1 : 2, on);
                add(s.End, on(s.End), keys);
                for (; next < auto.Count && auto[next].Time == s.End; next++) add(s.End, on(s.End), auto[next].Keys);
            }
            else
            {
                while (i < stops.Count && !stops[i].Long && stops[i].Start <= end) end = Math.Max(end, stops[i++].End);
                for (int t = s.Start; t <= end; t++)
                {
                    press(t, _ => here); int from = next; while (next < auto.Count && auto[next].Time == t) next++;
                    bool met(Stop o, ReplayFrame f) => near(f.Cursor, o.Own) || o.Other is { } other && near(f.Cursor, other);
                    bool now(Stop o) => o.Start == t || o.Other != null && o.End == t;
                    for (int k = first; k < i; k++)
                    {
                        if (!now(stops[k])) continue;
                        bool pressed = false; for (int f = from; f < next && !pressed; f++) pressed = met(stops[k], auto[f]);
                        here = stops[k].From + mover.Shift(stops[k], t); if (!pressed) add(t, here, keys);
                    }
                    for (int f = from; f < next; f++)
                    {
                        int k = first; while (k < i && !(now(stops[k]) && met(stops[k], auto[f]))) k++;
                        if (k < i) add(t, here = stops[k].From + mover.Shift(stops[k], t), auto[f].Keys); else if (auto[f].Keys != keys) add(t, here, auto[f].Keys);
                    }
                }
            }
            if (i == stops.Count || stops[i].Start <= end) continue;
            var a = stops[i - 1]; var way = mover.Way(stops, i - 1); float gap = (float)((double)stops[i].Start - a.End);
            move(end, stops[i].Start, step, t => way((t - a.End) / gap));
        }
        Vector2 last = all[^1].Cursor; press(long.MaxValue, _ => last);
        return spinning(play, auto, all);
    }

    // The original takes every stored step on a spinner as a sixtieth of a second, so fine steps would count as slow turning. While a
    // spinner runs the rules therefore get Auto's own frames, and the dance is only drawn.
    private static List<ReplayFrame> spinning(PlaySession play, IReadOnlyList<ReplayFrame> auto, List<ReplayFrame> dance)
    {
        var spans = new List<(int From, int To)>();
        foreach (var o in play.Objects)
        {
            if (o.Kind != ScoreObjectKind.Spinner || o.End <= o.Start) continue;
            int to = o.End == int.MaxValue ? o.End : o.End + 1;
            if (spans.Count > 0 && o.Start <= spans[^1].To) spans[^1] = (spans[^1].From, Math.Max(spans[^1].To, to)); else spans.Add((o.Start, to));
        }
        if (spans.Count == 0) return dance;
        var all = new List<ReplayFrame>(dance.Count + auto.Count); int d = 0, a = 0;
        foreach (var (from, to) in spans)
        {
            while (d < dance.Count && dance[d].Time < from) all.Add(dance[d++]);
            while (a < auto.Count && auto[a].Time < from) a++;
            for (; a < auto.Count && auto[a].Time <= to; a++)
            {
                while (d < dance.Count && dance[d].Time <= auto[a].Time) all.Add(dance[d++] with { DrawnOnly = true });
                all.Add(auto[a] with { Drawn = d > 0 && dance[d - 1].Time == auto[a].Time ? dance[d - 1].Cursor : at(dance, auto[a].Time) });
            }
            while (d < dance.Count && dance[d].Time <= to) all.Add(dance[d++] with { DrawnOnly = true });
        }
        while (d < dance.Count) all.Add(dance[d++]);
        return all;
    }

    private static bool near(Vector2 a, Vector2 b) => Vector2.DistanceSquared(a, b) < 1;

    // danser's order of work: sliders that share their time with other notes become points, spinners keep the time around the notes
    // inside them, then the slider dance, then two notes at nearly the same time and place become one double tap between them.
    private static List<Stop> queue(PlaySession play, IReadOnlyList<ReplayFrame> auto, DanceOptions options, Mover mover, Random random)
    {
        var list = new List<Stop>(play.Objects.Count + 1); int over = int.MinValue;
        for (int n = 0; n < play.Objects.Count; n++)
        {
            var o = play.Objects[n]; int end = Math.Max(o.Start, o.End); bool spins = o.Kind == ScoreObjectKind.Spinner;
            bool alone = o.Start > over && (n + 1 == play.Objects.Count || play.Objects[n + 1].Start > end); over = Math.Max(over, end);
            Vector2 raw = o.Position + new Vector2(o.Stack * (float)play.HitRadius / 10);
            if (end == o.Start) { if (!spins) list.Add(new(o.Start, o.Start, o.Position, o.Position) { Raw = raw }); }
            else if (spins) list.Add(mover.Spin(o, o.Start, end, !alone, auto));
            else if (!alone || options.Sliders == SliderDance.Always || options.Sliders == SliderDance.Random && random.Next(2) == 0) points(list, o, raw);
            else
            {
                int close = Math.Min(10, end - o.Start); Vector2 from = o.Position, to = o.Slider!.Definition.EndPosition, into = from - at(auto, o.Start + close), outOf = to - at(auto, end - close);
                list.Add(new(o.Start, end, from, to, o, angle(into), angle(outOf), into.Length(), outOf.Length()) { Raw = raw });
            }
        }
        list = [.. list.OrderBy(s => s.Start)];

        if (list.Any(s => s.Part))
        {
            var whole = new List<Stop>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i]; if (!s.Part) { whole.Add(s); continue; }
                long start = s.Start; if (i > 0 && Math.Abs((long)s.Start - list[i - 1].End) <= 1) start += 30;
                void piece(long until) { if (until > start) whole.Add(mover.Spin(s.Held!, (int)start, (int)until, true, auto)); }
                for (int k = i + 1; k < list.Count && list[k].Start < s.End; k++) { piece(list[k].Start - 30L); start = Math.Max(start, list[k].End + 30L); }
                piece(s.End);
            }
            list = [.. whole.OrderBy(s => s.Start)];
        }

        var stops = new List<Stop>(list.Count + 1); int first = play.Objects.Min(o => o.Start); Vector2 middle = new(256, 192);
        stops.Add(new(first - 1000, first - 1000, middle, middle));
        for (int i = 0; i < list.Count; i++)
        {
            var a = list[i];
            if (i + 1 < list.Count && list[i + 1] is { Long: false, Danced: false } b && a is { Long: false, Danced: false } && b.Start - a.End <= 3 && Vector2.Distance(a.To, b.From) <= play.HitRadius * 1.995)
            {
                Vector2 between = (a.To + b.From) / 2; stops.Add(new(a.Start, b.Start, between, between) { Own = a.Own, Other = b.Own }); i++;
            }
            else stops.Add(a);
        }
        return stops;
    }

    // A slider cut into its scoring points. They count at whole milliseconds, where the ball may already be a little away from the point itself.
    private static void points(List<Stop> list, PlayObject o, Vector2 raw)
    {
        var slider = o.Slider!.Definition; int before = o.Start; list.Add(new(o.Start, o.Start, o.Position, o.Position) { Raw = raw });
        foreach (var c in slider.Checkpoints)
        {
            if (c.Time <= before || c.Time > o.End) continue;
            var ball = slider.RequiredPosition(c.Time); if (!float.IsFinite(ball.X + ball.Y)) continue;
            list.Add(new(before = c.Time, c.Time, ball, ball) { Danced = true });
        }
    }

    private static Vector2 at(IReadOnlyList<ReplayFrame> frames, int time)
    {
        int low = 0, high = frames.Count; while (low < high) { int mid = (low + high) / 2; if (frames[mid].Time <= time) low = mid + 1; else high = mid; }
        if (low == 0) return frames[0].Cursor;
        var a = frames[low - 1]; if (low == frames.Count || a.Time == time) return a.Cursor;
        return Vector2.Lerp(a.Cursor, frames[low].Cursor, (time - a.Time) / (float)(frames[low].Time - a.Time));
    }

    private static float angle(Vector2 v) => MathF.Atan2(v.Y, v.X);
    private static Vector2 ray(float angle, float length) => new(MathF.Cos(angle) * length, MathF.Sin(angle) * length);

    private static Func<float, Vector2> curve(params Vector2[] points) => t =>
    {
        var p = (Vector2[])points.Clone();
        for (int n = p.Length - 1; n > 0; n--) for (int k = 0; k < n; k++) p[k] = Vector2.Lerp(p[k], p[k + 1], t);
        return p[0];
    };

    // A way along straight lines, by length.
    private static Func<float, Vector2> along(List<Vector2> points, Func<float, float> ease)
    {
        var length = new float[points.Count]; for (int i = 1; i < points.Count; i++) length[i] = length[i - 1] + Vector2.Distance(points[i - 1], points[i]);
        return t =>
        {
            float far = ease(Math.Clamp(t, 0, 1)) * length[^1]; int i = Array.BinarySearch(length, far); if (i < 0) i = ~i; i = Math.Clamp(i, 1, length.Length - 1);
            float part = length[i] - length[i - 1]; return part <= 0 ? points[i] : Vector2.Lerp(points[i - 1], points[i], (far - length[i - 1]) / part);
        };
    }

    private sealed class Mover(DanceOptions set, PlaySession play)
    {
        private readonly AutoStyle style = set.Style;
        private readonly double rate = play.Map.ClockRate;
        private float lastAngle, side = set.Style == AutoStyle.Circular ? -1 : 1, speed = -1;
        private Vector2 last = set.Style == AutoStyle.Bezier ? new(256, 192) : default;
        private bool stream, begun;
        private static float rad(double degrees) => (float)(degrees * Math.PI / 180);

        public Func<float, Vector2> Way(List<Stop> stops, int i) => style switch
        {
            AutoStyle.Flower => flower(stops[i], stops[i + 1]), AutoStyle.Bezier => bezier(stops[i], stops[i + 1]), AutoStyle.Circular => circular(stops[i], stops[i + 1]),
            AutoStyle.Aggressive => aggressive(stops[i], stops[i + 1]), AutoStyle.Momentum => momentum(stops, i), AutoStyle.Spline => spline(stops, i), AutoStyle.Axis => axis(stops[i], stops[i + 1]),
            AutoStyle.ExGon => exgon(stops[i], stops[i + 1]), AutoStyle.Pippi => pippi(stops[i], stops[i + 1]), _ => linear(stops[i], stops[i + 1]),
        };

        // ---- on a note ----

        public Vector2 On(Stop s, long time, IReadOnlyList<ReplayFrame> auto)
        {
            if (s.Spins) return set.Spinners == SpinnerDance.Original && !s.Part ? at(auto, (int)time) : spin(time - s.Start);
            if (style == AutoStyle.Linear && set.LinearChoppy) return at(auto, (int)time); // Auto's own frames are 16.67 ms apart
            var ball = time == s.Start ? s.From : time == s.End ? s.To : s.Held!.Slider!.Definition.RequiredPosition((int)time);
            return float.IsFinite(ball.X + ball.Y) ? ball : at(auto, (int)time);
        }

        public Stop Spin(PlayObject o, int start, int end, bool part, IReadOnlyList<ReplayFrame> auto)
        {
            var s = new Stop(start, end, default, default, o) { Part = part }; int close = Math.Min(10, end - start);
            Vector2 from = On(s, start, auto), to = On(s, end, auto), into = from - On(s, start + close, auto), outOf = to - On(s, end - close, auto);
            return s with { From = from, To = to, Own = from, Raw = from, In = angle(into), Out = angle(outOf), InSpeed = into.Length(), OutSpeed = outOf.Length() };
        }

        private static readonly Vector3[] cube = [new(-1, -1, -1), new(-1, 1, -1), new(1, 1, -1), new(1, -1, -1), new(-1, -1, 1), new(-1, 1, 1), new(1, 1, 1), new(1, -1, 1)];
        private static readonly int[] edges = [0, 1, 2, 3, 0, 4, 5, 1, 5, 6, 2, 6, 7, 3, 7, 4];
        private static readonly Vector2[] square = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)], triangle = [new(-0.866f, -0.5f), new(0.866f, -0.5f), new(0, 1)];

        // Slower songs turn as fast as normal ones in real time; faster ones do not slow down.
        private Vector2 spin(double time)
        {
            time /= Math.Min(1, rate); bool own = set.Spinners == SpinnerDance.Original; float radius = own ? 50 : (float)set.SpinnerRadius, turn = (float)(0.00795 * time * 2 * Math.PI % (2 * Math.PI));
            float wave(double ms) => (float)Math.Sin(time / ms * 2 * Math.PI);
            Vector2 corner(Vector2[] shape)
            {
                long n = (long)(time / 10); var p = Vector2.Lerp(shape[n % shape.Length], shape[(n + 1) % shape.Length], (long)time % 10 / 10f);
                return Vector2.Transform(p, Matrix3x2.CreateRotation((float)(time / 2000 * 2 * Math.PI % (2 * Math.PI)))) * radius;
            }
            Vector2 heart() { var (s, c) = MathF.SinCos(turn); return new(s * s * s * radius, -(13 * c - 5 * MathF.Cos(2 * turn) - 2 * MathF.Cos(3 * turn) - MathF.Cos(4 * turn)) / 16 * radius); }
            Vector2 box()
            {
                long n = (long)(time / 4); float size = (1 + wave(4500) * 0.3f) * radius; var (sy, cy) = MathF.SinCos(wave(9000) * pi / 6); var (sx, cx) = MathF.SinCos(wave(5000) * pi / 6);
                Vector3 p = Vector3.Lerp(cube[edges[n % 16]], cube[edges[(n + 1) % 16]], (long)time % 4 / 4f) * size;
                float y = p.Y * cx - p.Z * sx, z = p.Y * sx + p.Z * cx, x = p.X * cy + z * sy; z = z * cy - p.X * sy;
                return size == 0 ? default : new Vector2(x, y) * (1 + z / size / 10);
            }
            return new Vector2(256, 192) + (own ? default : new Vector2((float)set.SpinnerX, (float)set.SpinnerY)) + set.Spinners switch
            {
                SpinnerDance.Heart => heart(), SpinnerDance.Square => corner(square), SpinnerDance.Triangle => corner(triangle), SpinnerDance.Cube => box(), _ => ray(turn, radius),
            };
        }

        // Pippi circles round the place she should be at, also on the notes; only a double tap is taken in its middle.
        public Vector2 Shift(Stop s, long time) => style != AutoStyle.Pippi || s.Other != null ? default : circling(time, s.Spins);
        private Vector2 circling(double time, bool spins) => ray((float)(time / 1000 * set.PippiSpeed % 1 * 2 * Math.PI), (float)(spins ? set.PippiSpinnerRadius : play.HitRadius * Math.Clamp(set.PippiRadius, 0, 1)));

        // ---- between notes ----

        private Func<float, Vector2> pippi(Stop a, Stop b)
        {
            double leave = Math.Max(a.End, b.Start - (play.Preempt - 100 * rate)), length = b.Start - leave, all = (double)b.Start - a.End; float rest = (float)((leave - a.End) / all);
            var line = new List<Vector2> { a.To + Shift(a, a.End) };
            for (double t = 1000 / 60.0; t < length; t += 1000 / 60.0)
            {
                float f = (float)(t / length); Vector2 p = Vector2.Lerp(a.To, b.From, f) + circling(leave + t, false);
                if (a.Other != null) p = Vector2.Lerp(a.To, p, f);
                if (b.Other != null) p = Vector2.Lerp(p, b.From, f);
                line.Add(p);
            }
            line.Add(b.From + Shift(b, b.Start)); var way = along(line, p => p * (2 - p));
            return t => way(rest >= 1 ? 1 : (t - rest) / (1 - rest));
        }

        private static Func<float, Vector2> axis(Stop a, Stop b) => along([a.To, new(b.From.X, a.To.Y), b.From], p => MathF.Sin(p * pi / 2));

        // Jumps to random places. Asked for rising times.
        private Random? dice;
        private Func<float, Vector2> exgon(Stop a, Stop b)
        {
            dice ??= new Random(unchecked(((int)play.Objects[0].Position.X + 1000 * (int)play.Objects[0].Position.Y) * 100 + play.Objects[0].Start));
            double all = (double)b.Start - a.End, delay = Math.Max(1, set.ExGonDelay), next = delay; Vector2 here = a.To;
            static float cubic(double p) => (float)(p < 0.5 ? 4 * p * p * p : 1 + 4 * (p - 1) * (p - 1) * (p - 1));
            return t =>
            {
                double time = t * all; if (all - time < delay) return b.From;
                for (; time >= next; next += delay) here = new Vector2(568 * cubic(dice.NextDouble()), 426 * cubic(dice.NextDouble())) - new Vector2(28, 21);
                return here;
            };
        }

        // One smooth curve through all notes up to the next slider or spinner.
        private int splineEnd = -1; private readonly List<Vector2> knots = []; private readonly List<double> times = [];
        private Func<float, Vector2> spline(List<Stop> stops, int i)
        {
            if (i >= splineEnd || splineEnd < 0) solve(stops, i);
            double from = stops[i].End, all = stops[i + 1].Start - from;
            return t =>
            {
                double time = from + t * all; int k = times.BinarySearch(time); if (k < 0) k = ~k;
                // With equal times the first piece that ends then counts, as in danser.
                while (k > 1 && times[k - 1] >= time) k--;
                k = Math.Clamp(k, 1, times.Count - 1) - 1; double length = times[k + 1] - times[k]; float p = length > 0 ? (float)Math.Clamp((time - times[k]) / length, 0, 1) : 0, q = 1 - p;
                return knots[k * 3] * (q * q * q) + knots[k * 3 + 1] * (3 * q * q * p) + knots[k * 3 + 2] * (3 * q * p * p) + knots[k * 3 + 3] * (p * p * p);
            };
        }

        private void solve(List<Stop> stops, int i)
        {
            var a = stops[i]; var through = new List<Vector2> { a.To }; times.Clear(); times.Add(a.End); float turn = 0; bool flow = false; int k = i + 1;
            void pass(Vector2 p, double time) { through.Add(p); times.Add(Math.Max(time, times[^1])); }
            for (; k < stops.Count - 1 && !stops[k].Long; k++)
            {
                var o = stops[k];
                if (k > i + 1)
                {
                    var before = stops[k - 1]; Vector2 p1 = before.From, p2 = o.From, p3 = stops[k + 1].From; float most = flow ? 8000 : 4000, sq1 = Vector2.DistanceSquared(p1, p2), sq2 = Vector2.DistanceSquared(p2, p3);
                    if (sq1 > most && sq2 > most && set.SplineTurns)
                    {
                        if (flow) { turn = 0; flow = false; }
                        else { int by = (int)MathF.Abs(angle(p1 - p2) - angle(p1 - p3)); turn = by == 0 ? -turn : by * 90 / 180f * pi; }
                    }
                    else if (sq1 >= 25 && sq1 <= most && sq2 >= 25 && sq2 <= most && (set.SplineWobble || set.SplineHalfCircles))
                    {
                        if (!flow) flow = true;
                        else
                        {
                            turn = -turn;
                            if (MathF.Abs(turn) < 0.01f) { Vector2 p0 = through[^1]; turn = p0.X * p2.Y + p2.X * p3.Y + p3.X * p0.Y - (p0.Y * p2.X + p2.Y * p3.X + p3.Y * p0.X) > 0 ? -pi / 2 : pi / 2; }
                        }
                    }
                    else { flow = false; turn = 0; }
                    if (MathF.Abs(turn) > 0.01f)
                    {
                        Vector2 middle = (p1 + p2) / 2, arm = middle - p1; double gap = (double)o.Start - before.Start;
                        Vector2 beside(float by, float size) => middle + Vector2.Transform(arm * size, Matrix3x2.CreateRotation(by));
                        if (flow && set.SplineHalfCircles) for (int t = -2; t <= 2; t++) pass(beside(turn + (turn < 0 ? t : -t) * pi / 6, 1), before.Start + gap * (3 + t) / 6);
                        else pass(beside(turn, flow ? (float)set.SplineWobbleScale : 1), before.Start + gap / 2);
                    }
                }
                pass(o.To, o.Start);
            }
            var b = stops[k]; Vector2 near = stops[k - 1].To, next = stops[i + 1].From; pass(b.From, b.Start); splineEnd = k;
            Vector2 first = a.Long ? ray(a.Out, Vector2.Distance(a.To, next) * 0.7f) : (next - a.To) * 0.333f, end = b.Long ? -ray(b.In, Vector2.Distance(b.From, near) * 0.7f) : (b.From - near) * 0.333f;

            // Tangents that make the curve smooth to the second degree (a tridiagonal system).
            int n = through.Count; var d = new Vector2[n]; var u = new Vector2[n]; var w = new float[n]; d[0] = first; d[n - 1] = end;
            for (int m = 1; m < n - 1; m++)
            {
                w[m] = m == 1 ? -0.25f : -1 / (4 + w[m - 1]);
                u[m] = (through[m + 1] - through[m - 1] - (m == 1 ? d[0] : u[m - 1])) * -w[m];
            }
            for (int m = n - 2; m > 0; m--) d[m] = u[m] + d[m + 1] * w[m];
            knots.Clear(); knots.Add(through[0]);
            for (int m = 0; m + 1 < n; m++)
            {
                Vector2 one = d[m], two = d[m + 1]; float ms = (float)(times[m + 1] - times[m]);
                if (ms > 600) { float far = Math.Min(ms, 2000) / 2; one = unit(one) * far; two = unit(two) * far; }
                knots.Add(through[m] + one); knots.Add(through[m + 1] - two); knots.Add(through[m + 1]);
            }
            static Vector2 unit(Vector2 v) => v.LengthSquared() > 0 ? Vector2.Normalize(v) : default;
        }

        private static float time(Stop a, Stop b) => Math.Min(1000, b.Start - a.End);

        private Func<float, Vector2> flower(Stop a, Stop b)
        {
            Vector2 from = a.To, to = b.From; float ms = time(a, b), far = Vector2.Distance(from, to) * (float)set.FlowerReach, turn = rad(set.FlowerAngle);
            if (set.FlowerLongJump >= 0 && a.Start > 0 && ms > set.FlowerLongJump) far = ms * (float)set.FlowerLongReach;
            Vector2 before = last; last = from; float one, two;
            if (from == to)
            {
                if (!set.FlowerLongOnStack) return curve(from, to);
                far = ms * (float)set.FlowerLongReach; lastAngle += pi; one = a.Long ? a.Out : lastAngle;
                two = b.Long ? b.In : lastAngle -= turn * side;
            }
            else if (a.Long && b.Long) { side = -side; one = a.Out; two = b.In; }
            else if (a.Long) { side = -side; one = a.Out; two = lastAngle = angle(from - to) - turn * side; }
            else if (b.Long) { one = lastAngle += pi; two = b.In; }
            else
            {
                // The bend changes sides when the cursor turns by that angle or more.
                float p = Vector2.Distance(from, before), q = Vector2.Distance(from, to), r = Vector2.Distance(before, to);
                if (MathF.Acos((p * p + q * q - r * r) / (2 * p * q)) >= turn) { side = -side; turn = rad(set.FlowerStreamAngle); }
                one = lastAngle + pi; two = lastAngle = angle(from - to) - turn * side;
            }
            return curve(from, from + ray(one, far), to + ray(two, far), to);
        }

        private Func<float, Vector2> bezier(Stop a, Stop b)
        {
            float pull = (float)set.BezierPull, sliderPull = pull * (float)set.BezierSliderPull / 10; Vector2 from = a.To, to = b.From; float far = Vector2.Distance(from, to), ms = b.Start - a.End;
            if (speed < 0) speed = far / ms;
            Func<float, Vector2> way;
            if (from == to) way = curve(from, to);
            else if (a.Long && b.Long) way = curve(from, last = from + ray(a.Out, a.OutSpeed * sliderPull), to + ray(b.In, b.InSpeed * sliderPull), to);
            else if (a.Long) way = curve(from, from + ray(a.Out, a.OutSpeed * sliderPull), last = to + ray(angle(to - last), speed * pull), to);
            else if (b.Long) way = curve(from, last = from + ray(angle(from - last), speed * pull), to + ray(b.In, b.InSpeed * sliderPull), to);
            else way = curve(from, last = from + ray(angle(from - last), speed * pull), to);
            speed = (far + 1) / ms;
            return way;
        }

        // An arc through a point beside the middle of the way. As far from it as the notes are: half a circle.
        private Func<float, Vector2> circular(Stop a, Stop b)
        {
            if (set.CircularStream < 0 || b.Start - a.End < set.CircularStream) side = -side; // streams wave from side to side
            Vector2 from = a.To, middle = (a.To + b.From) / 2, half = middle - from; float h = half.Length(), high = h * (float)set.CircularRadius;
            if (h < 0.01f || high < 0.01f) return curve(from, b.From);
            float radius = (h * h + high * high) / (2 * high), sweep = -side * 4 * MathF.Atan(high / h);
            Vector2 up = new Vector2(-half.Y, half.X) * side / h, centre = middle + up * (high - radius), arm = from - centre;
            return t => { var (sin, cos) = MathF.SinCos(sweep * t); return centre + new Vector2(arm.X * cos - arm.Y * sin, arm.X * sin + arm.Y * cos); };
        }

        // Straight, easing out; with "wait" it leaves only when the next note has been visible for the reaction time.
        private Func<float, Vector2> linear(Stop a, Stop b)
        {
            double gap = (double)b.Start - a.End, wait = set.LinearWait ? Math.Clamp(gap - (play.Preempt - set.LinearReaction * rate), 0, gap) : 0; float rest = (float)(wait / gap);
            return t => { float p = rest >= 1 ? 1 : Math.Clamp((t - rest) / (1 - rest), 0, 1); return Vector2.Lerp(a.To, b.From, p * (2 - p)); };
        }

        private Func<float, Vector2> aggressive(Stop a, Stop b)
        {
            Vector2 from = a.To, to = b.From; float far = time(a, b); Vector2 one = from + ray(a.Long ? a.Out : lastAngle + pi, far);
            if (far > 1) lastAngle = angle(one - to);
            return b.Long ? curve(from, one, to + ray(b.In, far), to) : curve(from, one, to);
        }

        private Func<float, Vector2> momentum(List<Stop> stops, int i)
        {
            var (a, b) = (stops[i], stops[i + 1]); Stop? next = i + 2 < stops.Count ? stops[i + 2] : null;
            Vector2 from = a.To, to = b.From; float far = Vector2.Distance(from, to), two = 0, sq1 = 0, sq2 = 0; bool toLong = false;
            for (int k = i + 1; k < stops.Count; k++)
            {
                if (stops[k].Long) { two = stops[k].In; toLong = true; break; }
                if (k == stops.Count - 1) { two = angle(last - from); break; }
                if (!same(stops[k], stops[k + 1])) { two = angle(stops[k].From - stops[k + 1].From); break; }
            }
            if (next is { } c) { sq1 = Vector2.DistanceSquared(from, to); sq2 = Vector2.DistanceSquared(to, c.From); }
            static bool close(float sq) => sq is >= 25 and <= 10000;
            stream = set.MomentumStream && next is { Long: false } && !toLong && (close(sq1) && stream || close(sq2));
            float one = a.Long ? a.Out : !begun ? two + pi : angle(from - last), straight = angle(from - to), bend = two - angle(to - from), mult = (float)set.MomentumOut;
            float area = rad(set.MomentumArea), off = rad(set.MomentumAngle);
            if (area > 0 && stream && round(bend) < round(2 * pi - area)) { two = round(one - straight) > pi ? straight - pi / 2 : straight + pi / 2; mult = (float)set.MomentumStreamReach; }
            else if (!toLong && area > 0 && MathF.Abs(half(bend)) < area)
            {
                float back = angle(to - from);
                two = round(two - back) < off != set.MomentumInvert ? back + off : back - off; mult = (float)set.MomentumReach;
            }
            else if (next != null && !toLong) two = straight + (sq1 + sq2 > 0 ? sq1 / (sq1 + sq2) : 0) * half(two - straight);
            float ms = time(a, b); if (set.MomentumTrigger > 0 && ms >= set.MomentumTrigger) mult *= (float)set.MomentumLong * (ms / set.MomentumTrigger);
            begun = true;
            if (same(a, b)) return curve(from, to);
            last = to + ray(two, far * mult);
            return curve(from, from + ray(one, far * mult), last, to);
        }

        private bool same(Stop a, Stop b) => a.From == b.From || set.MomentumSkipStacks && !a.Danced && !b.Danced && near(a.Raw, b.Raw);

        private static float round(float a) { a %= 2 * pi; return a < 0 ? a + 2 * pi : a; }
        private static float half(float a) { a = round(a); return a > pi ? a - 2 * pi : a; }
    }
}
