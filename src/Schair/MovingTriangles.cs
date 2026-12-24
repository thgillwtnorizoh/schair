namespace Ohno.Ruleset;

// The triangles in one note of lazer's Triangles skin: sizes, speed and shades from the numbers in lazer's source.
// Places are parts of the circle's box (0..1), sizes are parts of a triangle of 100 units.
internal sealed class MovingTriangles
{
    public const float Height = 86.6f;
    private const int Count = 11;
    private readonly (float Size, float X, float Y, float Shade)[] parts = new (float, float, float, float)[Count];
    private readonly int origin;

    public MovingTriangles(int start)
    {
        origin = start; var random = new Random(start);
        for (int i = 0; i < Count; i++)
        {
            float u1 = 1 - random.NextSingle(), u2 = 1 - random.NextSingle();
            float size = Math.Max(1.2f * (0.5f + 0.16f * MathF.Sqrt(-2 * MathF.Log(u1)) * MathF.Sin(MathF.Tau * u2)), 0.1f), above = Height * size / 128;
            float y = -above + (1 + above) * random.NextSingle(), x = random.NextSingle();
            parts[i] = (size, x, y, random.NextSingle());
        }
        Array.Sort(parts, (a, b) => a.Size.CompareTo(b.Size));
    }

    public IEnumerable<(float Size, float X, float Y, float Shade)> At(int time)
    {
        float seconds = Math.Max(time - (long)origin, 0) / 1000f;
        foreach (var p in parts)
        {
            float y = p.Y - seconds * Math.Max(0.5f, p.Size) * 50 / (128 * 1.2f);
            if (y + Height * p.Size / 128 > 0) yield return p with { Y = y };
        }
    }
}
