using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

// Notes that are somewhere else than the map says: lazer's mods Magnetised, Repel (they glide to or from the cursor) and Depth
// (seen from a camera, so far ones are small and near the middle). They are hit where they are drawn. Stable has nothing like it.
public sealed class Drift
{
    private static readonly Vector2 centre = new(256, 192);
    private readonly IReadOnlyList<PlayObject> objects;
    private readonly int preempt;
    private readonly double? depth, magnet, repel;
    private readonly Vector2[] shifts;
    private readonly (Vector2 Min, Vector2 Max)?[] rooms; // Repel: where a slider's head may go

    public static Drift? Of(Beatmap map, IReadOnlyList<PlayObject> objects, int preempt, float radius) =>
        map.Change is { } c && (c.Depth ?? c.Magnet ?? c.Repel) != null ? new(c, objects, preempt, radius) : null;

    private Drift(MapChange change, IReadOnlyList<PlayObject> objects, int preempt, float radius)
    {
        (depth, magnet, repel, this.objects, this.preempt) = (change.Depth, change.Magnet, change.Repel, objects, preempt);
        shifts = new Vector2[objects.Count]; rooms = new (Vector2, Vector2)?[objects.Count];
        if (repel != null) for (int i = 0; i < objects.Count; i++) rooms[i] = room(objects[i], radius);
    }

    private static (Vector2, Vector2)? room(PlayObject o, float radius)
    {
        if (o.Slider == null) return null;
        Vector2 low = default, high = default;
        for (int i = 0; i <= 32; i++)
        {
            var at = ball(o, (int)(o.Start + (o.End - (double)o.Start) * i / 32));
            if (!float.IsFinite(at.X + at.Y)) continue;
            low = Vector2.Min(low, at); high = Vector2.Max(high, at);
        }
        low -= new Vector2(radius); high += new Vector2(radius);
        (float, float) side(float min, float max, float size)
        {
            float from = Math.Max(-min, 0), to = size - Math.Max(max, 0);
            return from <= to ? (from, to) : (to, from);
        }
        var (left, right) = side(low.X, high.X, 512); var (top, bottom) = side(low.Y, high.Y, 384);
        return (new(left, top), new(right, bottom));
    }

    private static Vector2 ball(PlayObject o, int time) => o.Slider!.Definition.BallPosition(time) - o.Position;

    // from, to: the notes that are being played
    public void Move(int now, int elapsed, Vector2 cursor, int from, int to)
    {
        if (depth != null || elapsed <= 0 || !float.IsFinite(cursor.X + cursor.Y)) return;
        for (int i = from; i <= to; i++)
        {
            var o = objects[i];
            if (o.Done || o.Kind == ScoreObjectKind.Spinner || o.Start - preempt > now) continue;
            var at = o.Position + shifts[i]; double half; Vector2 goal;
            if (magnet is { } pull) { goal = cursor; half = 3000 + (40 - 3000) * pull; }
            else
            {
                goal = 2 * at - cursor;
                goal = rooms[i] is { } r ? Vector2.Clamp(goal, r.Min, r.Max) : Vector2.Clamp(goal, default, new(512, 384));
                half = Vector2.Distance(at, cursor) / (0.04 * repel!.Value + 0.04);
            }
            if (o.Slider is { } slider && slider.Head.Result != Judgement.Pending && ball(o, now) is var rolled && float.IsFinite(rolled.X + rolled.Y)) goal -= rolled;
            var next = Vector2.Lerp(at, goal, half <= 0 ? 1 : (float)(1 - Math.Pow(0.5, elapsed / half)));
            if (float.IsFinite(next.X + next.Y)) shifts[i] = next - o.Position;
        }
    }

    public readonly record struct Place(Vector2 Shift, float Scale)
    {
        public Vector2 Of(Vector2 mapped) => (mapped + Shift - centre) * Scale + centre;
        public Vector2 Back(Vector2 shown) => (shown - centre) / Scale + centre - Shift;
    }

    public Place At(int index, int now)
    {
        var o = objects[index];
        if (o.Kind == ScoreObjectKind.Spinner) return new(default, 1);
        return new(shifts[index], depth is { } d ? Scale(d, now, o.Start, o.Slider == null ? null : o.End, preempt) : 1);
    }

    /// <summary>Depth: how large a note looks. end: only of a slider. A slider slows down before it starts, so that it stays in front of the camera.</summary>
    public static float Scale(double depth, int now, int start, int? end, int preempt)
    {
        const double camera = 200, nearest = -200 / 3.0, after = 500;
        double appear = start - (double)preempt, speed = depth / preempt, t = Math.Max(now, appear), z;
        if (end is not { } last || depth - (Math.Max(last, appear) - appear) * speed > nearest) z = depth - (t - appear) * speed;
        else
        {
            double length = Math.Max(0, last - (double)start), slow = Math.Min(-nearest / (length + after), speed), braking = preempt * 0.2, brakingWay = braking * (speed + slow) / 2;
            if (t < start - braking) z = brakingWay + speed * (preempt - braking) - (t - appear) * speed;
            else if (t < start) { double u = t - (start - braking); z = brakingWay - (speed * u + 0.5 * (slow - speed) / braking * u * u); }
            else z = -(Math.Min(t, start + length + after) - start) * slow;
        }
        return (float)(camera / Math.Max(1, Math.Max(z, -150) + camera));
    }
}
