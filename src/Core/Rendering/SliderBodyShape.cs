using System.Numerics;

namespace Ohno.CircleGame.Rendering;

// How the original shapes a slider body: which pieces it draws, the drawing area, the strips and
// round joins, and the colour gradient. No graphics calls, so it can be checked without a window.
// Precision: the original is 32-bit .NET, so sums of products are formed in double and rounded when stored as float.

public readonly record struct BodyPiece(Vector2 From, Vector2 To, bool IsLinear, bool ForceEnd);

// A slider's own pieces as body pieces, without a copy: the copies of a picture map took 0.2 GB for every scene.
public sealed class BodyPath(IReadOnlyList<Gameplay.SliderSegment> pieces) : IReadOnlyList<BodyPiece>
{
    public int Count => pieces.Count;
    public BodyPiece this[int i] { get { var s = pieces[i]; return new(s.From, s.To, s.IsLinear, s.IsSubcurveEnd); } }
    public IEnumerator<BodyPiece> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
public readonly record struct BodyVertex(Vector3 Position, float U);

// The drawing area in window pixels. Left/Top are the raw corner; OverLeft/OverTop are the parts outside the window.
public readonly record struct BodyBox(int Left, int Top, int Width, int Height)
{
    public int OverLeft => Math.Max(-Left, 0);
    public int OverTop => Math.Max(-Top, 0);
    // Only the height shrinks by the overhang; the width does not.
    public int ViewWidth => Width;
    public int ViewHeight => Height - OverTop;
    public int ScreenX => Left + OverLeft;
    public int ScreenY => Top + OverTop;
}

public static class SliderBodyShape
{
    public const float RadiusFactor = 1.00041f;
    public static float OsuRadius(float circleSize) => (54.4f - 4.48f * circleSize) * RadiusFactor;

    // Cumulative piece lengths, as the original keeps them (float lengths added in double).
    public static double[] Cumulative(IReadOnlyList<BodyPiece> path)
    {
        var sums = new double[path.Count]; double sum = 0;
        for (int i = 0; i < sums.Length; i++) sums[i] = sum += Length(path[i].From, path[i].To);
        return sums;
    }

    internal static float Length(Vector2 a, Vector2 b)
    {
        float x = (float)((double)b.X - a.X), y = (float)((double)b.Y - a.Y);
        return (float)Math.Sqrt((double)x * x + (double)y * y);
    }

    // The pieces drawn at a snaking progress, moved to window pixels. Short neighbours are merged (6 osu px, 32 on straight
    // paths) except at forced ends; the piece holding the snaking end is cut.
    public static List<BodyPiece> Visible(IReadOnlyList<BodyPiece> path, double[] cumulative, double pathLength, float progress, WindowMapping window)
    {
        var result = new List<BodyPiece>();
        double reach = progress * pathLength;
        int count = path.Count;
        if (progress < 1)
        {
            int at = Array.FindIndex(cumulative, c => c >= reach);
            count = at < 0 ? path.Count : at + 1;
        }
        float rest = progress >= 1 ? 0 : (float)reach - (count <= 1 ? 0f : (float)cumulative[count - 2]);
        int first = 0; bool merging = false;
        for (int i = 0; i < count; i++)
        {
            if (!merging) first = i;
            bool last = i == count - 1;
            Vector2 from = path[first].From, to = path[i].To;
            bool draw = last || path[i].ForceEnd || i == count - 2 || Length(from, to) > (path[i].IsLinear ? 32 : 6);
            merging = !draw;
            if (!draw) continue;
            if (last && rest > 0) to = from + Vector2.Normalize(to - from) * rest;
            result.Add(new(window.ToWindow(from), window.ToWindow(to), path[i].IsLinear, path[i].ForceEnd));
        }
        return result;
    }

    public static BodyBox Box(IReadOnlyList<BodyPiece> pieces, float radius)
    {
        if (pieces.Count == 0) return new(0, 0, (int)(radius * 2.2), (int)(radius * 2.2));
        Vector2 min = pieces[0].From, max = min;
        foreach (var piece in pieces)
        {
            // Quirk kept from the original: one point can move only one side of each axis.
            Vector2 p = piece.To;
            if (p.X < min.X) min.X = p.X; else if (p.X > max.X) max.X = p.X;
            if (p.Y < min.Y) min.Y = p.Y; else if (p.Y > max.Y) max.Y = p.Y;
        }
        return new((int)((double)min.X - radius * 1.15), (int)((double)min.Y - radius * 1.15),
            (int)((double)(max.X - min.X) + radius * 2.3), (int)((double)(max.Y - min.Y) + radius * 2.3));
    }

    // Scale and shift of one axis of the drawing area's projection, from the edge drawn at -1 to the edge drawn at +1.
    // The original is 32-bit: its FPU keeps the steps unrounded until the matrix is stored. Rounding each step to float
    // (what .NET 10 does) moves the rows of aspire picture sliders by up to ~4 osu units.
    public static (float Scale, float Shift) ProjectionAxis(int low, int high)
    {
        float a = low, b = high; double inverse = 1.0 / ((double)b - a);
        return ((float)(2 * inverse), (float)(-((double)b + a) * inverse));
    }

    public const int QuadChunk = 200 * 4, FanChunk = 7200, Divisions = 24;
    public const int GradientSize = 128;
    internal const float centreU = 1f - 1f / GradientSize;

    public delegate void Draw(ReadOnlySpan<BodyVertex> vertices, bool quads);

    // Emits the body in the original's order: each piece is a tent (centre line raised to depth 1, edges at 0), with round
    // fans filling the turns and the free ends. Two buffers, each drawn when full, so overlaps resolve the same way.
    public static void Build(IReadOnlyList<BodyPiece> pieces, float radius, Draw draw)
    {
        var quads = new BodyVertex[QuadChunk]; var fans = new BodyVertex[FanChunk]; int q = 0, f = 0;
        void Quad(Vector3 p, float u) { quads[q++] = new(p, u); if (q == QuadChunk) { draw(quads, true); q = 0; } }
        void Fan(Vector3 p, float u) { fans[f++] = new(p, u); if (f == FanChunk) { draw(fans, false); f = 0; } }

        for (int i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            float angle = Angle(piece);
            float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle), length = Length(piece.From, piece.To);
            var strip = new Frame(length, radius, cos, sin, piece.From);
            Vector3 centreEnd = strip.At(1.0003f, 0.0001f, 1), centreStart = strip.At(-0.0003f, 0.0001f, 1);
            Quad(strip.At(-0.0003f, -1, 0), 0); Quad(strip.At(1.0003f, -1, 0), 0);
            for (int k = 0; k < 2; k++) { Quad(centreEnd, centreU); Quad(centreStart, centreU); }
            Quad(strip.At(-0.0003f, 1, 0), 0); Quad(strip.At(1.0003f, 1, 0), 0);

            int steps = Divisions; bool flip = false;
            if (i + 1 < pieces.Count)
            {
                float turn = Angle(pieces[i + 1]) - angle;
                if (turn > Math.PI) turn -= (float)Math.PI * 2f;
                if (turn < -Math.PI) turn += (float)Math.PI * 2f;
                flip = turn < 0;
                steps = turn == 0 ? 0 : Math.Min((int)Math.Ceiling(Math.Abs(turn) * 24f / Math.PI), Divisions);
            }
            Cap(new Frame(radius, flip ? -radius : radius, cos, sin, piece.To), steps);
            if (i == 0 || piece.From != pieces[i - 1].To) Cap(new Frame(-radius, -radius, cos, sin, piece.From), Divisions);
        }
        if (q > 0) draw(quads.AsSpan(0, q), true);
        if (f > 0) draw(fans.AsSpan(0, f), false);

        void Cap(Frame frame, int steps)
        {
            if (steps == 0) return;
            Vector3 centre = frame.At(0, 0, 1), edge = frame.At(rim[0].X, rim[0].Y, 0);
            for (int k = 1; k <= steps; k++)
            {
                Fan(centre, centreU); Fan(edge, 0);
                Fan(edge = frame.At(rim[k].X, rim[k].Y, 0), 0);
            }
        }
    }

    internal static float Angle(BodyPiece p) => (float)Math.Atan2((float)((double)p.To.Y - p.From.Y), (float)((double)p.To.X - p.From.X));

    internal static readonly Vector2[] rim = Enumerable.Range(0, Divisions + 1).Select(k =>
        k == 0 ? new Vector2(0, -1) : k == Divisions ? new Vector2(0, 1)
        : new Vector2((float)Math.Sin(k * ((float)Math.PI / 24f)), -(float)Math.Cos(k * ((float)Math.PI / 24f)))).ToArray();

    // Scale, then rotate, then move: the products are stored as floats, as in the original's matrices.
    internal readonly struct Frame(float sx, float sy, float cos, float sin, Vector2 origin)
    {
        private readonly float m11 = sx * cos, m12 = sx * sin, m21 = -(sy * sin), m22 = sy * cos;
        public Vector3 At(float x, float y, float z) => new(
            (float)((double)x * m11 + (double)y * m21 + origin.X), (float)((double)x * m12 + (double)y * m22 + origin.Y), z);
    }

    // The 128 colours from the edge (0) to the centre (1) as RGBA bytes.
    // radius: in window pixels (the original multiplies by the window ratio first), so the blends get finer on larger windows.
    public static byte[] Gradient((byte R, byte G, byte B) track, (byte R, byte G, byte B) border, float radius)
    {
        static Vector4 Inner(byte r, byte g, byte b) => Vector4.Min(new(r * 1.125f + 63.75f, g * 1.125f + 63.75f, b * 1.125f + 63.75f, 180), new(255));
        float blend = Math.Min(Math.Max(0.5f / radius, 3f / 256f), 1f / 16f);
        Vector4 clear = default, shadow = new(0, 0, 0, 64), edge = new(border.R, border.G, border.B, 255);
        Vector4 outer = new(MathF.Truncate(track.R / 1.1f), MathF.Truncate(track.G / 1.1f), MathF.Truncate(track.B / 1.1f), 180);
        Vector4 inner = Inner(track.R, track.G, track.B);
        inner = new(MathF.Truncate(inner.X), MathF.Truncate(inner.Y), MathF.Truncate(inner.Z), 180);
        (float At, Vector4 Colour)[] stops = [(0, clear), (5f / 64f - blend, shadow), (5f / 64f + blend, edge), (12f / 64f - blend, edge), (12f / 64f + blend, outer), (1, inner)];
        var data = new byte[GradientSize * 4];
        for (int i = 0; i < GradientSize; i++)
        {
            float x = (i + 0.5f) / GradientSize; int s = 1;
            while (s < stops.Length - 1 && x > stops[s].At) s++;
            Vector4 c = Vector4.Lerp(stops[s - 1].Colour, stops[s].Colour, (x - stops[s - 1].At) / (stops[s].At - stops[s - 1].At));
            for (int k = 0; k < 4; k++) data[i * 4 + k] = (byte)MathF.Round(c[k]);
        }
        return data;
    }
}

// The drawing area after the graphics driver has cut it down to its limit: window pixels to the pixels really painted.
public readonly record struct PaintedArea(double ScaleX, double ShiftX, double ScaleY, double ShiftY, int Width, int Height)
{
    // Everything left of 0 and right of the window is cut away by the buffer; the height is not used for that, because
    // which end of it is kept depends on the driver.
    public static PaintedArea Of((float Scale, float Shift) x, (float Scale, float Shift) y, int width, int height, int windowWidth) =>
        new(x.Scale * 0.5 * width, (x.Shift + 1) * 0.5 * width, y.Scale * 0.5 * height, (y.Shift + 1) * 0.5 * height, Math.Min(width, windowWidth), height);
}

// The same body as SliderBodyShape.Visible/Box/Build, for a slider that grows from frame to frame. Maps with
// picture sliders have paths of 300,000 points; building those anew for every step took 0.1 s a frame.
// - Pieces that a longer body keeps unchanged are kept, with their angles.
// - In a drawing area far over the driver's limit nearly every triangle is smaller than a pixel and lies between pixel
//   centres, where it paints nothing: such pieces are only counted, so that the two buffers still change at the same places.
public sealed class BodyGeometry(IReadOnlyList<BodyPiece> path, WindowMapping window, float radius)
{
    private const double margin = 1 / 16.0; // painted pixels; the driver places corners to about 1/256
    private readonly double[] cumulative = SliderBodyShape.Cumulative(path);
    private readonly List<BodyPiece> pieces = [];
    private readonly List<float> angles = []; // of the pieces before the last settled one
    private int settled, next, first; private bool merging;
    private Vector2 min, max; private int measured; // extent of the settled pieces

    public IReadOnlyList<BodyPiece> Pieces => pieces;
    public int Settled => settled; // pieces that stay as they are when the body grows
    public int Emitted { get; private set; } // corner points handed out by the last Build

    public BodyBox Update(float progress)
    {
        double reach = progress * cumulative[^1];
        int count = path.Count;
        if (progress < 1)
        {
            int low = 0, high = cumulative.Length; // first sum at or over the reach
            while (low < high) { int middle = low + (high - low) / 2; if (cumulative[middle] >= reach) high = middle; else low = middle + 1; }
            count = low == cumulative.Length ? path.Count : low + 1;
        }
        if (count - 2 < next) { settled = next = first = measured = 0; merging = false; angles.Clear(); } // shorter than before
        pieces.RemoveRange(settled, pieces.Count - settled);
        for (; next < count - 2; next++) add(next, false, ref first, ref merging);
        settled = pieces.Count;
        int from = first; bool open = merging;
        for (int i = next; i < count; i++) add(i, true, ref from, ref open);
        if (pieces.Count > 0 && progress < 1)
        {
            float rest = (float)reach - (count <= 1 ? 0f : (float)cumulative[count - 2]);
            if (rest > 0)
            {
                Vector2 start = path[from].From, end = path[count - 1].To;
                end = start + Vector2.Normalize(end - start) * rest;
                pieces[^1] = pieces[^1] with { To = window.ToWindow(end) };
            }
        }
        return box();

        void add(int i, bool tail, ref int start, ref bool waiting)
        {
            if (!waiting) start = i;
            Vector2 a = path[start].From, b = path[i].To;
            bool draw = tail && i >= count - 2 || path[i].ForceEnd || SliderBodyShape.Length(a, b) > (path[i].IsLinear ? 32 : 6);
            waiting = !draw;
            if (draw) pieces.Add(new(window.ToWindow(a), window.ToWindow(b), path[i].IsLinear, path[i].ForceEnd));
        }
    }

    private BodyBox box()
    {
        if (pieces.Count == 0) return SliderBodyShape.Box(pieces, radius);
        if (settled == 0) return SliderBodyShape.Box(pieces, radius);
        if (measured == 0) min = max = pieces[0].From;
        for (; measured < settled; measured++) grow(pieces[measured].To, ref min, ref max);
        Vector2 low = min, high = max;
        for (int i = settled; i < pieces.Count; i++) grow(pieces[i].To, ref low, ref high);
        return SliderBodyShape.Box([new(low, low, true, true), new(low, high, true, true)], radius);
    }

    // The original's quirk (see SliderBodyShape.Box): one point moves only one side of each axis.
    private static void grow(Vector2 p, ref Vector2 min, ref Vector2 max)
    {
        if (p.X < min.X) min.X = p.X; else if (p.X > max.X) max.X = p.X;
        if (p.Y < min.Y) min.Y = p.Y; else if (p.Y > max.Y) max.Y = p.Y;
    }

    private readonly BodyVertex[] quads = new BodyVertex[SliderBodyShape.QuadChunk], fans = new BodyVertex[SliderBodyShape.FanChunk];

    // Where a body starts whose first part is gone: the first piece left and the point on it. Only for the whole path.
    private double[]? sums;
    public (int Piece, Vector2 At) CutAt(float share)
    {
        if (pieces.Count == 0) return default;
        if (sums?.Length != pieces.Count) { sums = new double[pieces.Count]; double sum = 0; for (int i = 0; i < sums.Length; i++) sums[i] = sum += Vector2.Distance(pieces[i].From, pieces[i].To); }
        double reach = share * sums[^1]; int at = Array.BinarySearch(sums, reach);
        at = Math.Min(at < 0 ? ~at : at, pieces.Count - 1);
        double before = at == 0 ? 0 : sums[at - 1], own = sums[at] - before;
        return (at, Vector2.Lerp(pieces[at].From, pieces[at].To, own > 0 ? (float)((reach - before) / own) : 0));
    }

    // area: null paints every corner point. from: the first piece to paint. cut: that piece starts here, with a round end.
    public void Build(PaintedArea? area, SliderBodyShape.Draw draw, int from = 0, Vector2? cut = null)
    {
        int q = 0, f = 0, countQ = 0, countF = 0; Emitted = 0; // q, f: in the buffer; countQ, countF: with the skipped ones
        double reachX = 0, reachY = 0;
        if (area is { } a) { reachX = Math.Abs(a.ScaleX) * radius * 1.001 + margin; reachY = Math.Abs(a.ScaleY) * radius * 1.001 + margin; }
        for (int i = from; i < pieces.Count; i++)
        {
            var piece = pieces[i]; bool opens = i == from && cut != null;
            if (opens) piece = piece with { From = cut!.Value };
            float angle = angleOf(i); int steps = SliderBodyShape.Divisions; bool flip = false;
            if (i + 1 < pieces.Count)
            {
                float turn = angleOf(i + 1) - angle;
                if (turn > Math.PI) turn -= (float)Math.PI * 2f;
                if (turn < -Math.PI) turn += (float)Math.PI * 2f;
                flip = turn < 0;
                steps = turn == 0 ? 0 : Math.Min((int)Math.Ceiling(Math.Abs(turn) * 24f / Math.PI), SliderBodyShape.Divisions);
            }
            bool alone = i == 0 || opens || piece.From != pieces[i - 1].To, strip = true, end = steps > 0, start = alone;
            if (area is { } on)
            {
                double x1 = piece.From.X * on.ScaleX + on.ShiftX, x2 = piece.To.X * on.ScaleX + on.ShiftX, y1 = piece.From.Y * on.ScaleY + on.ShiftY, y2 = piece.To.Y * on.ScaleY + on.ShiftY;
                double longer = 0.0004 * (Math.Abs(x2 - x1) + Math.Abs(y2 - y1)); // strips reach a little over their ends
                strip = paints(Math.Min(x1, x2) - longer, Math.Max(x1, x2) + longer, reachX, on.Width) && paints(Math.Min(y1, y2) - longer, Math.Max(y1, y2) + longer, reachY, on.Height);
                if (!strip) end = start = false; // the ends lie inside the strip's surroundings
                else { end = end && paints(x2, x2, reachX, on.Width) && paints(y2, y2, reachY, on.Height); start = start && paints(x1, x1, reachX, on.Width) && paints(y1, y1, reachY, on.Height); }
            }
            float cos = 0, sin = 0;
            if (strip)
            {
                cos = (float)Math.Cos(angle); sin = (float)Math.Sin(angle);
                var shape = new SliderBodyShape.Frame(SliderBodyShape.Length(piece.From, piece.To), radius, cos, sin, piece.From);
                Vector3 centreEnd = shape.At(1.0003f, 0.0001f, 1), centreStart = shape.At(-0.0003f, 0.0001f, 1);
                quads[q++] = new(shape.At(-0.0003f, -1, 0), 0); quads[q++] = new(shape.At(1.0003f, -1, 0), 0);
                for (int k = 0; k < 2; k++) { quads[q++] = new(centreEnd, SliderBodyShape.centreU); quads[q++] = new(centreStart, SliderBodyShape.centreU); }
                quads[q++] = new(shape.At(-0.0003f, 1, 0), 0); quads[q++] = new(shape.At(1.0003f, 1, 0), 0);
            }
            if ((countQ += 8) == SliderBodyShape.QuadChunk) { flush(quads, ref q, true); countQ = 0; }
            if (steps > 0) cap(end, flip ? -radius : radius, radius, piece.To, steps);
            if (alone) cap(start, -radius, -radius, piece.From, SliderBodyShape.Divisions);

            void cap(bool shown, float sy, float sx, Vector2 at, int parts)
            {
                if (!shown) { for (int left = parts * 3; left > 0;) { int room = Math.Min(left, SliderBodyShape.FanChunk - countF); countF += room; left -= room; if (countF == SliderBodyShape.FanChunk) { flush(fans, ref f, false); countF = 0; } } return; }
                var shape = new SliderBodyShape.Frame(sx, sy, cos, sin, at); var rim = SliderBodyShape.rim;
                Vector3 centre = shape.At(0, 0, 1), edge = shape.At(rim[0].X, rim[0].Y, 0);
                for (int k = 1; k <= parts; k++)
                {
                    fans[f++] = new(centre, SliderBodyShape.centreU); fans[f++] = new(edge, 0); fans[f++] = new(edge = shape.At(rim[k].X, rim[k].Y, 0), 0);
                    if ((countF += 3) == SliderBodyShape.FanChunk) { flush(fans, ref f, false); countF = 0; }
                }
            }
        }
        flush(quads, ref q, true); flush(fans, ref f, false);

        void flush(BodyVertex[] points, ref int count, bool isQuads) { if (count > 0) draw(points.AsSpan(0, count), isQuads); Emitted += count; count = 0; }
    }

    // Is there the centre of a visible pixel between the two, with the reach added on both sides?
    private static bool paints(double low, double high, double reach, int size)
    {
        double at = Math.Ceiling(low - reach - 0.5); // number of the first pixel whose centre is not before it
        return Math.Max(at, 0) <= Math.Min(high + reach - 0.5, size - 1);
    }

    private float angleOf(int i)
    {
        if (i >= settled) return SliderBodyShape.Angle(pieces[i]);
        while (angles.Count <= i) angles.Add(SliderBodyShape.Angle(pieces[angles.Count]));
        return angles[i];
    }
}
