using System.Collections;
using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

// Small forms of the long lists of a slider. Picture sliders have hundreds of thousands of pieces, and one map
// kept in full lists took 0.7 GB. They give back exactly the values that went in.

// Most pieces start where the one before ends: the points once, and the marks of each piece. Rounding leaves a gap before
// some straight pieces; those (mark 4) have their own start, found by the piece's number.
public sealed class PackedSegments : IReadOnlyList<SliderSegment>
{
    private readonly Vector2[] points, starts; private readonly byte[] marks; private readonly int[] gaps;
    private PackedSegments(Vector2[] points, byte[] marks, int[] gaps, Vector2[] starts) { this.points = points; this.marks = marks; this.gaps = gaps; this.starts = starts; }

    public static IReadOnlyList<SliderSegment> Pack(IReadOnlyList<SliderSegment> from)
    {
        if (from.Count < 16 || from is PackedSegments) return from;
        var points = new Vector2[from.Count + 1]; var marks = new byte[from.Count];
        var gaps = new List<int>(); var starts = new List<Vector2>();
        points[0] = from[0].From;
        for (int i = 0; i < marks.Length; i++)
        {
            var s = from[i];
            bool gap = !same(points[i], s.From);
            if (gap) { gaps.Add(i); starts.Add(s.From); }
            points[i + 1] = s.To; marks[i] = (byte)((s.IsSubcurveEnd ? 1 : 0) | (s.IsLinear ? 2 : 0) | (gap ? 4 : 0));
        }
        return new PackedSegments(points, marks, gaps.ToArray(), starts.ToArray());
    }

    private static bool same(Vector2 a, Vector2 b) => BitConverter.SingleToInt32Bits(a.X) == BitConverter.SingleToInt32Bits(b.X)
        && BitConverter.SingleToInt32Bits(a.Y) == BitConverter.SingleToInt32Bits(b.Y);

    public int Count => marks.Length;
    public SliderSegment this[int i] { get { byte m = marks[i]; return new((m & 4) == 0 ? points[i] : starts[Array.BinarySearch(gaps, i)], points[i + 1], (m & 1) != 0, (m & 2) != 0); } }
    public IEnumerator<SliderSegment> GetEnumerator() { for (int i = 0; i < marks.Length; i++) yield return this[i]; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

// The ball's way: the pieces forwards, backwards, forwards ... One movement ends when the next one starts, so only the times are kept.
public sealed class PathMovements(IReadOnlyList<SliderSegment> pieces, int[] times) : IReadOnlyList<SliderMovement>
{
    public int Count => times.Length - 1;
    public SliderMovement this[int i]
    {
        get
        {
            int pass = Math.DivRem(i, pieces.Count, out int step);
            bool back = pass % 2 == 1;
            var s = pieces[back ? pieces.Count - 1 - step : step];
            return back ? new(s.To, s.From, times[i], times[i + 1]) : new(s.From, s.To, times[i], times[i + 1]);
        }
    }
    public PathMovements On(IReadOnlyList<SliderSegment> same) => new(same, times);
    public IEnumerator<SliderMovement> GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
