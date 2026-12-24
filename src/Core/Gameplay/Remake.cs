using System.Globalization;
using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

// lazer's mods Random and Target Practice: the map gets other places, or other notes, while it is read. Everything after that
// (stacking, ticks, judgement, Auto) then works on the new map as on any other. Coordinates here are those of the map file,
// before Hard Rock or Mirror turn it.
public static class Remake
{
    private static readonly Vector2 field = new(512, 384), centre = field / 2;

    /// <summary>Where a line of the map goes: a slider's points are first mirrored, then turned around its head.</summary>
    public readonly record struct Moved(Vector2 Old, Vector2 New, bool Mirror, float Turn)
    {
        public Vector2 Of(Vector2 p) { var v = p - Old; if (Mirror) v.X = -v.X; return New + (Turn == 0 ? v : turned(v, Turn)); }
    }

    private sealed record Line(int Start, double Beat, int Meter, bool Base, bool Kiai);

    private static List<string[]> notes(OsuDocument document, CancellationToken token)
        => document.ReadStage(OsuReadStage.RuntimeObjects, token).Where(e => e.Section == "[HitObjects]").Select(e => e.Text.Split(',')).ToList();

    private static List<Line> lines(OsuDocument document, CancellationToken token)
    {
        var all = new List<Line>();
        foreach (var e in document.ReadStage(OsuReadStage.RuntimeObjects, token))
        {
            if (e.Section != "[TimingPoints]") continue;
            var c = e.Text.Split(',');
            if (c.Length < 2 || !number(c[0], out double time) || !number(c[1], out double beat) || Math.Abs(time) > int.MaxValue) continue;
            int cell(int i, int other) => c.Length > i && int.TryParse(c[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : other;
            all.Add(new((int)time, beat, Math.Max(1, cell(2, 4)), cell(6, 1) != 0 && beat > 0, (cell(7, 0) & 1) != 0));
        }
        return all.OrderBy(l => l.Start).ToList();
    }

    private static bool number(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    private static Vector2 headOf(string[] row)
    {
        float cell(int i) => number(row[i], out double v) ? (int)Math.Clamp(v, 0, 512) : 0;
        return new(cell(0), cell(1));
    }

    /// <summary>The map's own beats (start, length), as lazer bounds them.</summary>
    public static (int Start, double Length)[] Beats(Beatmap map)
        => map.Document is { } d ? lines(d, default).Where(l => l.Base).Select(l => (l.Start, Math.Clamp(l.Beat, 6, 60000))).ToArray() : [];

    // ---- Random ----

    private sealed class Note
    {
        public required MapObject Object; public required int Row;
        public Vector2 Old, New; public Vector2[] Points = []; public float Length;  // points: one pass of a slider, from its head
        public Vector2 Ends;                                                          // the slider's end from its head
        public float Angle, Distance, Rotation, Turn; public bool Mirror; public int InCombo;
        public bool IsSlider => Object.Kind == ScoreObjectKind.Slider;
        public Vector2 End => New + Ends;
        public float Facing => Points.Length == 0 ? 0 : angle(Points[^1]);
        public void Turned(float by)
        {
            if (by == 0) return;
            for (int i = 0; i < Points.Length; i++) Points[i] = turned(Points[i], by);
            Ends = turned(Ends, by); Turn += by;
        }
    }

    public static Moved[] Random(Beatmap plain, OsuDocument document, int seed, double sharpness, CancellationToken token)
    {
        var rows = notes(document, token); var timing = lines(document, token);
        var source = plain.HealthSource!.Rows; var order = Enumerable.Range(0, source.Count).OrderBy(i => source[i].Start).ToArray();
        var objects = MapObject.Build(plain); float radius = Ohno.CircleGame.Rendering.SliderBodyShape.OsuRadius(plain.CircleSize);
        var all = new List<Note>(objects.Count); int inCombo = 0;
        foreach (var o in objects)
        {
            inCombo = o.NewCombo ? 0 : inCombo + 1;
            var n = new Note { Object = o, Row = order[o.Index], InCombo = inCombo };
            n.Old = n.New = o.Kind == ScoreObjectKind.Spinner ? centre : headOf(rows[n.Row]);
            if (o.Slider is { } s)
            {
                int each = Math.Max(1, s.Movements.Count / Math.Max(1, s.Traversals));
                n.Points = s.Movements.Take(each).Select(m => m.To - s.Head.Position).Where(finite).ToArray();
                if (s.Movements.Count > 0 && finite(s.Movements[^1].To)) n.Ends = s.Movements[^1].To - s.Head.Position;
                var from = Vector2.Zero; foreach (var p in n.Points) { n.Length += Vector2.Distance(from, p); from = p; }
            }
            all.Add(n);
        }

        // How the notes lie to each other in the map.
        var at = centre; float facing = 0;
        foreach (var n in all)
        {
            var step = n.Old - at; float absolute = angle(step);
            n.Angle = absolute - facing; n.Distance = step.Length();
            if (n.IsSlider) { float along = n.Facing; n.Rotation = along - absolute; absolute = along; }
            at = n.Old + n.Ends; facing = absolute;
        }

        // Other angles, the same distances.
        var random = new Random(seed); float section = 0; bool flow = false;
        float gauss(float width)
        {
            double a = 1 - random.NextDouble(), b = 1 - random.NextDouble();
            return (float)(width * (15 - sharpness) / 8 * Math.Sqrt(-2 * Math.Log(a)) * Math.Sin(2 * Math.PI * b));
        }
        for (int i = 0; i < all.Count; i++)
        {
            var n = all[i];
            bool combo = i > 0 && all[Math.Max(0, i - 2)].InCombo > 1 && all[i - 1].Object.NewCombo;
            if (i == 0 || (combo && random.NextDouble() < 0.6) || onBeat(all[i - 1].Object.Start, true) || (onBeat(all[i - 1].Object.Start, false) && random.NextDouble() < 0.4))
            {
                section = gauss(0.0008f); flow = !flow;
            }
            if (n.IsSlider && random.NextDouble() < 0.5)
            {
                n.Mirror = true; n.Ends.X = -n.Ends.X;
                for (int k = 0; k < n.Points.Length; k++) n.Points[k].X = -n.Points[k].X;
            }
            if (i == 0) { n.Distance = (float)(random.NextDouble() * 192); n.Angle = (float)(random.NextDouble() * 2 * Math.PI - Math.PI); continue; }
            float change = 0, once = gauss(0.002f);
            if (combo && random.NextDouble() < 0.6) { change = gauss(0.002f); flow = !flow; }
            float offset = (section + once) * n.Distance + change * (640 - n.Distance);
            float s = (float)(sharpness / 10), cx = s * 100 - 70, cy = (1 - s) * 0.25f - 0.075f, d = n.Distance + cx;
            float bend = (float)(2.16 / (1 + 200 * Math.Exp(0.036 * (d - 310 + cx))) + 0.5) + offset + cy;
            n.Angle = flow ? bend - MathF.PI : MathF.PI - bend;
        }

        // Place them one after the other, kept inside the field.
        for (int i = 0; i < all.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var n = all[i]; if (n.Object.Kind == ScoreObjectKind.Spinner) continue;
            Note? last = i > 0 ? all[i - 1] : null;
            float before = last == null ? 0 : last.IsSlider ? last.Facing : angle(last.New - (i > 1 ? all[i - 2].End : centre));
            float absolute = before + n.Angle; var from = last?.End ?? centre;
            var step = inwards(from, new Vector2(MathF.Cos(absolute), MathF.Sin(absolute)) * n.Distance, 0.5f);
            n.New = from + step; Vector2 wanted;
            if (!n.IsSlider) { wanted = n.New; n.New = Vector2.Clamp(n.New, new(radius), field - new Vector2(radius)); }
            else
            {
                absolute = angle(step); var middle = massOf(n);
                var aim = inwards(n.New, turned(middle, n.Rotation + absolute - n.Facing), 0.5f);
                n.Turned(angle(aim) - angle(middle)); wanted = n.New;
                var (low, high) = room(n, radius);
                if (high.X < low.X || high.Y < low.Y)
                {
                    // Too large when turned like this: back to how the map has it, or half around, whichever is nearer.
                    n.Turned(MathF.Abs(wrap(n.Turn)) < MathF.PI / 2 ? -n.Turn : MathF.PI - n.Turn); (low, high) = room(n, radius);
                }
                n.New = new(high.X < low.X ? Math.Clamp(low.X, 0, 512) : Math.Clamp(n.New.X, low.X, high.X), high.Y < low.Y ? Math.Clamp(low.Y, 0, 384) : Math.Clamp(n.New.Y, low.Y, high.Y));
            }
            var shift = n.New - wanted; if (shift == Vector2.Zero) continue;
            int count = 0; while (count < 10 && i - 1 - count >= 0 && all[i - 1 - count].Object.Kind == ScoreObjectKind.Circle) count++;
            for (int k = 0; k < count; k++)
            {
                var earlier = all[i - 1 - k];
                earlier.New = Vector2.Clamp(earlier.New + shift * ((count - k) / (count + 1f)), new(radius), field - new Vector2(radius));
            }
        }
        var moved = new Moved[rows.Count];
        foreach (var n in all) moved[n.Row] = new(n.Old, new(MathF.Round(n.New.X), MathF.Round(n.New.Y)), n.Mirror, n.Turn);
        return moved;

        bool onBeat(int time, bool first)
        {
            Line? point = null; foreach (var l in timing) if (l.Base && (point == null || l.Start <= time)) point = l;
            if (point == null) return false;
            double length = Math.Clamp(point.Beat, 6, 60000) * (first ? point.Meter : 1);
            return Math.Abs(time - point.Start + 1) % length < 2;
        }
    }

    private static (Vector2 Low, Vector2 High) room(Note n, float radius)
    {
        Vector2 min = default, max = default; foreach (var p in n.Points) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
        return (new Vector2(radius) - min, field - new Vector2(radius) - max);
    }

    private static Vector2 massOf(Note n)
    {
        if (n.Points.Length == 0) return default;
        if (n.Length <= 50) return n.Points[^1] / 2;
        // A look every 50 pixels; a path of millions of pixels is looked at 10000 times.
        double every = Math.Max(50, n.Length / 10000d), next = 0, gone = 0; Vector2 sum = default, from = default; int count = 0;
        foreach (var p in n.Points)
        {
            double part = Vector2.Distance(from, p);
            while (next < gone + part) { sum += Vector2.Lerp(from, p, (float)((next - gone) / part)); count++; next += every; }
            gone += part; from = p;
        }
        return count == 0 ? n.Points[^1] / 2 : sum / count;
    }

    // A step from a place near the edge is turned towards the middle, the more the nearer the edge is.
    private static Vector2 inwards(Vector2 from, Vector2 step, float ratio)
    {
        var border = field * 0.375f; float near = 0;
        near = from.X < centre.X ? Math.Max(near, (border.X - from.X) / border.X) : Math.Max(near, (from.X - (field.X - border.X)) / border.X);
        near = from.Y < centre.Y ? Math.Max(near, (border.Y - from.Y) / border.Y) : Math.Max(near, (from.Y - (field.Y - border.Y)) / border.Y);
        if (near <= 0) return step;
        float now = angle(step), to = now + Math.Min(1, near * ratio) * wrap(angle(centre - from) - now);
        return new Vector2(MathF.Cos(to), MathF.Sin(to)) * step.Length();
    }

    private static bool finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    private static float angle(Vector2 v) => MathF.Atan2(v.Y, v.X);
    private static float wrap(float a) => MathF.IEEERemainder(a, 2 * MathF.PI);
    private static Vector2 turned(Vector2 v, float by) { var (s, c) = MathF.SinCos(by); return new(v.X * c - v.Y * s, v.X * s + v.Y * c); }

    // ---- Target Practice ----

    /// <summary>A circle on every beat, with the sounds of the map's own notes. Returns lines like those of a map file.</summary>
    public static List<string> Targets(Beatmap plain, OsuDocument document, int seed, CancellationToken token)
    {
        var rows = notes(document, token); var timing = lines(document, token); var bases = timing.Where(l => l.Base).ToArray();
        var source = plain.HealthSource!.Rows; var order = Enumerable.Range(0, source.Count).OrderBy(i => source[i].Start).ToArray();
        var objects = MapObject.Build(plain); float radius = Ohno.CircleGame.Rendering.SliderBodyShape.OsuRadius(plain.CircleSize);
        int first = objects[0].Start, last = objects.Max(o => o.End);
        static string cell(string[] row, int i, string other) => row.Length > i && row[i].Length > 0 ? row[i] : other;

        // The sound of every note and of a slider's every turn.
        var sounds = new List<(double Time, string Sound, string Sample)>();
        foreach (var o in objects)
        {
            var row = rows[order[o.Index]];
            if (o.Slider is not { } s) { sounds.Add((o.Kind == ScoreObjectKind.Spinner ? o.End : o.Start, row[4], cell(row, o.Kind == ScoreObjectKind.Spinner ? 6 : 5, "0:0:0:0:"))); continue; }
            var edge = cell(row, 8, "").Split('|'); var sets = cell(row, 9, "").Split('|'); var own = cell(row, 10, "0:0:0:0:").Split(':');
            for (int k = 0; k <= s.Traversals; k++)
            {
                string pair = k < sets.Length && sets[k].Count(c => c == ':') == 1 ? sets[k] : own.Length > 1 ? own[0] + ":" + own[1] : "0:0";
                sounds.Add((o.Start + (o.End - (double)o.Start) * k / s.Traversals, k < edge.Length && edge[k].Length > 0 ? edge[k] : row[4], $"{pair}:{(own.Length > 2 ? own[2] : "0")}:{(own.Length > 3 ? own[3] : "0")}:"));
            }
        }
        sounds = sounds.OrderBy(s => s.Time).ToList();
        (string, string) soundAt(int time)
        {
            var near = sounds[0]; foreach (var s in sounds) { if (Math.Abs(s.Time - time) < Math.Abs(near.Time - time)) near = s; if (s.Time > time + 1e5) break; }
            return Math.Abs(near.Time - time) < 1.5 ? (near.Sound, near.Sample) : ("0", near.Sample);
        }

        // The beats.
        var beats = new List<(int Time, double Length)>();
        for (int i = 0; i < bases.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            double length = Math.Clamp(bases[i].Beat, 6, 60000), end = i + 1 < bases.Length ? bases[i + 1].Start : last + 1d;
            double k = Math.Max(0, Math.Floor((first - (double)bases[i].Start) / length) - 1);
            for (double t = bases[i].Start + k * length; t < end && t <= last; t = bases[i].Start + ++k * length)
                if (Math.Floor(t) >= first && beats.Count < 200_000) beats.Add(((int)Math.Floor(t), length));
        }
        var breaks = plain.HealthSource.Breaks;
        beats.RemoveAll(b => breaks.Any(p => b.Time >= p.Start && b.Time < (objects.FirstOrDefault(o => o.Start >= p.End)?.Start ?? int.MaxValue)));
        for (int i = beats.Count - 2; i >= 0; i--) if (beats[i + 1].Time - beats[i].Time <= beats[i].Length / 2) beats.RemoveAt(i);
        if (beats.Count == 0) beats.Add((first, 1000));
        if (beats.Count > 10000) beats.RemoveRange(10000, beats.Count - 10000);

        // The combo of the map's note at that moment.
        var combos = new int[beats.Count]; int note = 0, combo = 0;
        for (int i = 0; i < beats.Count; i++)
        {
            while (note < objects.Count && objects[note].Start <= beats[i].Time) { if (objects[note].NewCombo && note > 0) combo++; note++; }
            combos[i] = combo;
        }

        var random = new Random(seed); double direction = random.NextDouble() * 2 * Math.PI; var places = new List<Vector2>(); var into = new List<string>();
        for (int i = 0; i < beats.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            bool fresh = i == 0 || combos[i] != combos[i - 1], closes = i + 1 == beats.Count || combos[i + 1] != combos[i];
            float far = combos[^1] == 0 ? radius : radius + (333 - radius) * combos[i] / combos[^1];
            if (fresh) far *= 1.5f;
            if (timing.LastOrDefault(l => l.Start <= beats[i].Time) is { Kiai: true }) far *= 1.2f;
            far = Math.Min(far, 380); var from = i == 0 ? centre : places[^1]; Vector2 place; int tries = 0; float now = far;
            do
            {
                if (tries > 0) direction = random.NextDouble() * 2 * Math.PI;
                var step = inwards(from, new Vector2((float)Math.Cos(direction), (float)Math.Sin(direction)) * now, 0.75f);
                direction = angle(step); place = Vector2.Clamp(from + step, new(radius), field - new Vector2(radius));
                place = new(MathF.Round(place.X), MathF.Round(place.Y));
                if (++tries % 10 == 0) now *= 0.9f;
            } while (now >= radius * 2 && places.TakeLast(5).Any(p => Vector2.Distance(p, place) < radius * 2));
            places.Add(place);
            direction = closes ? random.NextDouble() * 2 * Math.PI : direction + far / 380 * (random.NextDouble() * 2 * Math.PI - Math.PI);
            var (sound, sample) = soundAt(beats[i].Time);
            into.Add(FormattableString.Invariant($"{(int)place.X},{(int)place.Y},{beats[i].Time},{(fresh ? 5 : 1)},{sound},{sample}"));
        }
        return into;
    }
}
