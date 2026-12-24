using System.Globalization;
using System.IO;
using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

// One line of the map file, kept as it was read. The original does not use every section or key that is kept here.
public sealed record OsuEntry(int LineNumber, string Section, string Text, string? Key, string? Value);
public enum OsuReadStage { MetadataRefresh, RuntimeObjects }
[Flags]
public enum OsuFileSection { Unknown = 0, General = 1, Colours = 2, Editor = 4, Metadata = 8,
    TimingPoints = 16, Events = 32, HitObjects = 64, Difficulty = 128, Variables = 256, All = 511 }
public sealed class OsuDocument
{
    public int FormatVersion { get; }
    public string Header { get; }
    public string FirstLine { get; }
    public IReadOnlyList<string> SourceLines { get; }
    public IReadOnlyList<OsuEntry> Entries { get; }
    private OsuDocument(int version, string header, string first, List<string> lines,
        List<OsuEntry> entries)
    {
        FormatVersion = version; Header = header; FirstLine = first;
        SourceLines = lines.AsReadOnly(); Entries = entries.AsReadOnly();
    }
    // For a play: straight from the file, without a copy of its bytes.
    public static OsuDocument ReadForPlay(string path, CancellationToken token = default)
    {
        using var reader = new StreamReader(path, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var lines = new List<string>(); var entries = new List<OsuEntry>();
        string section = "", header = ""; int version = 14;
        while (reader.ReadLine() is { } source)
        {
            token.ThrowIfCancellationRequested(); lines.Add(source);
            string line = source.Trim();
            if (lines.Count == 1)
            {
                // The original reads only the very first line as the header. "osu file format" at column 0 gives
                // the version (any integer after the last 'v'); otherwise the version stays 14. Either way line 1 is consumed.
                string first = source.TrimStart('\uFEFF');
                if (first.StartsWith("osu file format", StringComparison.Ordinal))
                {
                    header = first;
                    if (!int.TryParse(first[(first.LastIndexOf('v') + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out version))
                        throw new InvalidDataException("Unreadable osu format version.");
                }
                continue;
            }
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line; continue; }
            int colon = section == "[HitObjects]" ? -1 : line.IndexOf(':'); // hit object lines have no key; a path may be huge
            entries.Add(new(lines.Count, section, line,
                colon < 0 ? null : line[..colon].Trim(), colon < 0 ? null : line[(colon + 1)..].Trim()));
        }
        token.ThrowIfCancellationRequested();
        if (lines.Count == 0) throw new InvalidDataException("Empty beatmap file.");
        return new(version, header, lines[0], lines, entries);
    }
    // Everything but the hit object lines, which can hold hundreds of megabytes and are not read again after loading.
    public OsuDocument WithoutObjects() => new(FormatVersion, Header, FirstLine, [], Entries.Where(e => e.Section != "[HitObjects]").ToList());
    // Duplicate keys and registration order remain visible through Entries.
    public IEnumerable<OsuEntry> Section(string name) => Entries.Where(e => e.Section == name);

    // The original goes through a map file twice, with two readers that treat blank lines and comments differently. This gives the
    // lines as either of them sees them, from the untouched source lines.
    public IEnumerable<OsuEntry> ReadStage(OsuReadStage stage, CancellationToken token = default)
    {
        OsuFileSection section = OsuFileSection.Unknown;
        for (int i = 1; i < SourceLines.Count; i++) // line 1 is always taken as the header
        {
            token.ThrowIfCancellationRequested(); string raw = SourceLines[i];
            if (stage == OsuReadStage.RuntimeObjects && (raw.Length == 0 || raw[0] is ' ' or '_' || raw.StartsWith("//", StringComparison.Ordinal))) continue;
            string line = raw.Trim();
            if (line.Length == 0) continue;
            int colon = line.IndexOf(':');
            string sectionOperand = stage == OsuReadStage.MetadataRefresh && section != OsuFileSection.HitObjects && colon >= 0 ? line[..colon] :
                stage == OsuReadStage.RuntimeObjects ? raw : line;
            if (sectionOperand.StartsWith('['))
            {
                try { section = Enum.Parse<OsuFileSection>(sectionOperand.Trim('[', ']'), ignoreCase: false); }
                catch (Exception e) when (e is ArgumentException or OverflowException) { /* Original retains previous section. */ }
                continue;
            }
            string? value = colon < 0 || section == OsuFileSection.HitObjects ? null : line[(colon + 1)..];
            if (stage == OsuReadStage.RuntimeObjects && value is not null)
            {
                int next = value.IndexOf(':'); if (next >= 0) value = value[..next];
            }
            if (section == OsuFileSection.HitObjects) { yield return new(i + 1, "[HitObjects]", line, null, null); continue; }
            yield return new(i + 1, "[" + section + "]", line,
                colon < 0 ? null : line[..colon].Trim(), value?.Trim());
        }
    }
}

// What the lazer ruleset's mods change that the original can not: values in the place of the map file's own (null keeps the map's)
// and a few rules. A map without it plays by the original's rules only.
public sealed record MapChange(float? Hp = null, float? Cs = null, float? Od = null, float? Ar = null)
{
    public double? Speed { get; init; }    // song speed, instead of 1.5 or 0.75
    public int? Lives { get; init; }       // Easy's extra chances, instead of 2
    public bool FailOnTail { get; init; }  // Sudden Death also ends at a slider end that was let go
    // Mods of lazer; without them everything goes as in stable.
    public bool LateFade { get; init; }    // an untouched circle fades only after its last moment
    public bool LazerHealth { get; init; } // lazer's health instead of stable's
    public bool HeadCounts { get; init; }  // a slider is worth what its head was
    public bool LazerOrder { get; init; }  // lazer's note lock
    public bool TailSound { get; init; }   // a slider's end is only heard when it was hit
    public bool Strict { get; init; }      // letting go of a slider misses its end at once
    public double? Depth { get; init; }
    public double? Magnet { get; init; }
    public double? Repel { get; init; }
    public int? RandomSeed { get; init; }  // Random: the notes in other places (Remake.cs)
    public double Sharpness { get; init; }
    public int? TargetSeed { get; init; }  // Target Practice: a circle on every beat instead of the map's notes; a miss ends the play
}

public sealed record OsuMetadataSettings(int Mode, float Hp, float Cs, float Od, float Ar,
    bool ExplicitAr, float StackLeniency, double SliderMultiplier, double SliderTickRate,
    int? ErrorLine, string? Error)
{
    public static OsuMetadataSettings Prepare(OsuDocument document, CancellationToken token = default)
    {
        int mode = 0; float hp = 5, cs = 5, od = 5, ar = 5, stack = .7f;
        bool explicitAr = false; double multiplier = 1.4, tickRate = 1;
        foreach (var entry in document.ReadStage(OsuReadStage.MetadataRefresh, token))
        {
            if (entry.Key is null || entry.Value is null) continue;
            try
            {
                if (entry.Section == "[General]")
                {
                    if (entry.Key == "Mode") { int value = int.Parse(entry.Value, NumberStyles.Integer, CultureInfo.InvariantCulture); mode = value is >= 0 and <= 3 ? value : 0; }
                    else if (entry.Key == "StackLeniency") stack = Math.Clamp(Single(entry.Value), 0, 1);
                }
                else if (entry.Section == "[Difficulty]")
                {
                    switch (entry.Key)
                    {
                        case "HPDrainRate": hp = Difficulty(entry.Value, 0, 10); break;
                        case "CircleSize": cs = Difficulty(entry.Value, document.FormatVersion >= 13 && mode == 3 ? 1 : 0, document.FormatVersion >= 13 && mode == 3 ? 18 : 10); break;
                        case "OverallDifficulty": od = Difficulty(entry.Value, 0, 10); if (!explicitAr) ar = od; break;
                        case "ApproachRate": ar = Difficulty(entry.Value, 0, 10); explicitAr = true; break;
                        case "SliderMultiplier": multiplier = Math.Clamp(Double(entry.Value), .4, 3.6); break;
                        case "SliderTickRate": tickRate = Math.Clamp(Double(entry.Value), .5, 8); break;
                    }
                }
            }
            catch (Exception e) when (e is FormatException or OverflowException or InvalidDataException)
            { return new(mode, hp, cs, od, ar, explicitAr, stack, multiplier, tickRate, entry.LineNumber, e.Message); }
        }
        return new(mode, hp, cs, od, ar, explicitAr, stack, multiplier, tickRate, null, null);
        float Difficulty(string value, float min, float max) => Math.Clamp(document.FormatVersion < 13 ?
            byte.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture) : Single(value), min, max);
        static float Single(string value)
        {
            float v = float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            return float.IsFinite(v) ? v : throw new InvalidDataException("A setting of the map is not a finite number.");
        }
        static double Double(string value)
        {
            double v = double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.IsFinite(v) ? v : throw new InvalidDataException("A setting of the map is not a finite number.");
        }
    }
}

public sealed record CircleDefinition(Vector2 Position, int StartTime)
{
    // Stack height from the stacking pass; the click rule for stacked circles reads it.
    public int StackHeight { get; init; }
}
public sealed record SpinnerDefinition(int StartTime, int EndTime, int HitSound, string? HitSample)
{
    public Vector2 Center => new(256, 192);
}

public readonly record struct SliderSegment(Vector2 From, Vector2 To, bool IsSubcurveEnd, bool IsLinear);
public enum SliderPathKind { Catmull = 0, Bezier = 1, Linear = 2, Perfect = 3 }
public sealed record PerfectCircleSource(Vector2 Center, float Radius, double StartAngle, double EndAngle, int SamplingCount);

public sealed record SliderGeometry(IReadOnlyList<Vector2> Controls, IReadOnlyList<SliderSegment> RawSegments,
    IReadOnlyList<SliderSegment> Segments, IReadOnlyList<double> CumulativeLengths,
    double UnadjustedLength, double RequestedLength)
{
    public SliderPathKind SourceKind { get; init; }
    public SliderPathKind PreparedKind { get; init; }
    public IReadOnlyList<Vector2> SourceControls { get; init; } = Array.Empty<Vector2>();
    // The path as the file gives it, not moved by stacking.
    public PerfectCircleSource? SourcePerfectCircle { get; init; }
    // No path left (negative or tiny length, zero drawn length, no control points). The original keeps the
    // slider with end = start, no checkpoints and the ball fixed at the head.
    public bool Degenerate { get; init; }
}

// From a slider's control points to its path: the drawn line first, then cut or stretched to the length in the file.
public static class SliderGeometryPreparation
{
    // Safety limits of our own, not the original's: some Aspire maps have sliders with 342,322 points.
    public const int MaxControls = 2_000_000, MaxSegments = 4_000_000, MaxSubdivisionWork = 5_000_000;
    private const long max_curve_steps = 4_000_000_000; // a curve of n controls costs n*n per split

    // One zero-length segment at the head stands in for the original's missing segment list.
    private static SliderGeometry Degenerate(Vector2 head, List<Vector2> controls, SliderPathKind kind, double requested)
    {
        var point = new[] { new SliderSegment(head, head, true, true) };
        return new SliderGeometry(controls.AsReadOnly(), point, point, new[] { 0.0 }, 0, requested)
            { SourceKind = kind, PreparedKind = kind, SourceControls = controls.ToArray(), Degenerate = true };
    }

    public static SliderGeometry Prepare(Vector2 head, IReadOnlyList<Vector2> supplied, bool bezier, double requested, int format = 14)
        => Prepare(head, supplied, bezier ? SliderPathKind.Bezier : SliderPathKind.Linear, requested, format);

    public static SliderGeometry Prepare(Vector2 head, IReadOnlyList<Vector2> supplied, SliderPathKind kind,
        double requested, int format = 14, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(kind)) throw new InvalidDataException("Unsupported slider path kind.");
        // Length 0 means "use the drawn length" (resolved below). Negative or tiny lengths leave no path.
        if (!double.IsFinite(requested)) throw new InvalidDataException("A slider's length is not a finite number.");
        if (supplied.Count > MaxControls) throw new InvalidDataException("Path exceeds the control point bound.");
        var controls = new List<Vector2>(supplied.Count + 1); controls.AddRange(supplied);
        if (controls.Count == 0 || controls[0] != head) controls.Insert(0, head);
        if (controls.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y))) throw new InvalidDataException("Finite path controls required.");
        if (requested < 0 || (requested > 0 && requested <= 0.0001) || controls.Count < 2)
            return Degenerate(head, controls, kind, requested);
        var raw = new List<SliderSegment>();
        SliderPathKind preparedKind = kind;
        PerfectCircleSource? circle = null;
        bool bezier = kind == SliderPathKind.Bezier;
        if (kind == SliderPathKind.Perfect)
        {
            if (controls.Count < 3) preparedKind = SliderPathKind.Linear;
            else if (controls.Count > 3) { preparedKind = SliderPathKind.Bezier; bezier = true; }
            else
            {
                Vector2 a = controls[0], b = controls[1], c = controls[2];
                float left = (b.X - a.X) * (c.Y - a.Y), right = (c.X - a.X) * (b.Y - a.Y);
                // The original compares exactly here: three points that are almost on a line still make a circle.
                if (left - right != 0f) circle = EmitPerfect(a, b, c, raw, token);
            }
        }
        int work = 0;
        if (kind == SliderPathKind.Catmull) EmitCatmull(controls, raw, token);
        else if (circle is null && !bezier) Emit(controls, true);
        else if (bezier)
        {
            // Two equal points in a row start a new curve. Up to version 6 the second of them still belongs to the curve before;
            // later versions compare forwards and begin the new curve at the second one.
            int start = 0;
            for (int i = 0; i < controls.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                bool separator = format <= 6 ? i > 0 && controls[i] == controls[i - 1] :
                    i < controls.Count - 2 && controls[i] == controls[i + 1];
                if (!separator && i != controls.Count - 1) continue;
                var range = controls.GetRange(start, i - start + 1);
                bool linear = format > 8 && range.Count == 2;
                Emit(linear ? range : format == 9 ? Uniform(range) : Flatten(range, ref work), linear);
                start = format <= 6 ? i : ++i;
            }
        }
        double originalLength = 0;
        foreach (var s in raw) originalLength += Length(s);
        if (!double.IsFinite(originalLength)) throw new InvalidDataException("A slider's curve has no finite length.");
        if (originalLength <= 0) return Degenerate(head, controls, kind, requested);
        if (requested == 0) requested = originalLength; // length 0 -> drawn length
        var prepared = raw.ToList();
        double excess = originalLength - requested;
        while (prepared.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var s = prepared[^1];
            float d = Length(s);
            if (d <= excess + 0.0001)
            {
                prepared.RemoveAt(prepared.Count - 1); excess -= d; continue;
            }
            // A last piece without a direction can not be made longer; it is not skipped to find one that can.
            if (s.To != s.From)
                prepared[^1] = s with { To = s.From + X87Normalize(s.To - s.From) * (d - (float)excess) };
            break;
        }
        if (prepared.Count == 0) throw new InvalidDataException("Slider geometry vanished during requested-length adjustment.");
        var cumulative = new List<double>(prepared.Count);
        double total = 0;
        foreach (var s in prepared) { total += Length(s); cumulative.Add(total); }
        if (!double.IsFinite(total) || total <= 0) throw new InvalidDataException("Unsupported adjusted slider geometry.");
        return new(controls.AsReadOnly(), raw.AsReadOnly(), prepared.AsReadOnly(), cumulative.AsReadOnly(), originalLength, requested)
            { SourceKind = kind, PreparedKind = preparedKind, SourceControls = controls.AsReadOnly(), SourcePerfectCircle = circle };

        void Emit(IReadOnlyList<Vector2> points, bool linear)
        {
            for (int j = 1; j < points.Count; j++)
            {
                token.ThrowIfCancellationRequested();
                if (raw.Count >= MaxSegments) throw new InvalidDataException("Slider has too many pieces.");
                Vector2 a = points[j - 1], b = points[j];
                raw.Add(linear ? new(a + (b - a) * 0f, a + (b - a) * 1f, true, true) :
                    new(a, b, j == points.Count - 1, false));
            }
        }
    }

    // Our own limit: beyond it, coordinates are too large for the curve to be exact.
    private static void EmitCatmull(IReadOnlyList<Vector2> p, List<SliderSegment> output, CancellationToken token)
    {
        if (p.Any(v => Math.Abs(v.X) > 131072f || Math.Abs(v.Y) > 131072f))
            throw new InvalidDataException("A Catmull slider has points too far away (more than 131072).");
        for (int i = 0; i < p.Count - 1; i++)
        {
            Vector2 p0 = p[Math.Max(0, i - 1)], p1 = p[i], p2 = p[i + 1];
            Vector2 p3 = i + 2 < p.Count ? p[i + 2] : p2 + (p2 - p1);
            for (int j = 0; j < 50; j++)
            {
                token.ThrowIfCancellationRequested();
                if (output.Count >= MaxSegments) throw new InvalidDataException("A Catmull slider has too many pieces.");
                output.Add(new(Catmull(p0, p1, p2, p3, (float)j / 50f),
                    Catmull(p0, p1, p2, p3, (float)(j + 1) / 50f), j == 49, false));
            }
        }
    }

    // The original calls the framework's Vector2.CatmullRom. Checked against 300 recorded results:
    // the whole cubic, t^2 and t^3 included, is evaluated at higher precision and rounded to float once.
    private static Vector2 Catmull(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        double td = t, t2 = td * td, t3 = td * t2;
        static float Coordinate(double a, double b, double c, double d, double t, double t2, double t3)
            => (float)(.5 * (((2 * b + (-a + c) * t) + (((2 * a - 5 * b) + 4 * c) - d) * t2)
                + (((-a + 3 * b) - 3 * c) + d) * t3));
        return new(Coordinate(p0.X, p1.X, p2.X, p3.X, td, t2, t3),
            Coordinate(p0.Y, p1.Y, p2.Y, p3.Y, td, t2, t3));
    }

    // The original's own circle through three points, as it is in a play (its editor adds limits that are not here).
    public const double PerfectAngleWrap = 6.2831854820251465;
    private static PerfectCircleSource EmitPerfect(Vector2 a, Vector2 b, Vector2 c,
        List<SliderSegment> raw, CancellationToken token)
    {
        // Each statement of the original is evaluated at higher precision and rounded once where it is stored
        // (checked against 200 recorded results for centre, radius, angles and points).
        double ax = a.X, ay = a.Y, bx = b.X, by = b.Y, cx = c.X, cy = c.Y;
        float denominator = (float)(2.0 * (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by)));
        double aa = (float)(ax * ax + ay * ay), bb = (float)(bx * bx + by * by), cc = (float)(cx * cx + cy * cy);
        float x = (float)((aa * (by - cy) + bb * (cy - ay) + cc * (ay - by)) / denominator);
        float y = (float)((aa * (cx - bx) + bb * (ax - cx) + cc * (bx - ax)) / denominator);
        var center = new Vector2(x, y);
        float radius = (float)Math.Sqrt(((double)x - ax) * ((double)x - ax) + ((double)y - ay) * ((double)y - ay));
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(radius) || radius <= 0)
            throw new InvalidDataException("A circular slider has a centre or radius that is too large.");
        double Angle(Vector2 point) => X87Math.Atan2((double)point.Y - y, (double)point.X - x);
        double start = Angle(a), middle = Angle(b), end = Angle(c);
        while (middle < start) middle += PerfectAngleWrap;
        while (end < start) end += PerfectAngleWrap;
        if (middle > end) end -= PerfectAngleWrap;
        double sampling = Math.Abs((end - start) * (double)radius) * .125;
        // Our own limit on the number of steps; what the original does beyond it is not known.
        if (!double.IsFinite(sampling) || sampling >= MaxSegments + 1.0)
            throw new InvalidDataException("Perfect circle has too many pieces.");
        int count = (int)sampling;
        Vector2 previous = a;
        for (int i = 1; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            double t = (double)i / (double)count, theta = end * t + start * (1.0 - t);
            var point = new Vector2(x + (float)(Math.Cos(theta) * (double)radius), y + (float)(Math.Sin(theta) * (double)radius));
            raw.Add(new(previous, point, false, false)); previous = point;
        }
        raw.Add(new(previous, c, false, false)); // With 0 or 1 steps the original draws a straight line to the last point.
        return new(center, radius, start, end, count);
    }

    // Only versions up to 9: 50 samples for each control point, and the end of the curve (t = 1) is deliberately not among them.
    private static IReadOnlyList<Vector2> Uniform(IReadOnlyList<Vector2> controls)
    {
        int steps = checked(50 * controls.Count);
        var output = new List<Vector2>(steps);
        for (int s = 0; s < steps; s++)
        {
            float t = (float)s / steps;
            Vector2[] scratch = controls.ToArray();
            for (int level = controls.Count - 1; level > 0; level--)
                for (int j = 0; j < level; j++) // the framework's Lerp: one rounding per component
                    scratch[j] = new((float)(scratch[j].X + ((double)scratch[j + 1].X - scratch[j].X) * t),
                        (float)(scratch[j].Y + ((double)scratch[j + 1].Y - scratch[j].Y) * t));
            output.Add(scratch[0]);
        }
        return output;
    }

    private static List<Vector2> Flatten(IReadOnlyList<Vector2> source, ref int work)
    {
        if (source.Count == 0 || source.Count > MaxControls)
            throw new InvalidDataException("Curve without controls or with too many.");
        if (source.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y)))
            throw new InvalidDataException("Bézier controls must be finite.");
        var output = new List<Vector2>();
        var pending = new Stack<Vector2[]>();
        pending.Push(source.ToArray());
        long steps = 0;
        while (pending.Count > 0)
        {
            steps += (long)pending.Peek().Length * pending.Peek().Length;
            if (++work > MaxSubdivisionWork || steps > max_curve_steps) throw new InvalidDataException("Curve needs too much work.");
            Vector2[] p = pending.Pop();
            bool flat = true;
            for (int i = 1; i < p.Length - 1; i++)
            {
                // One expression in the original, so it keeps its higher precision until the end.
                double dx = ((double)p[i - 1].X - 2.0 * p[i].X) + p[i + 1].X, dy = ((double)p[i - 1].Y - 2.0 * p[i].Y) + p[i + 1].Y;
                double squared = dx * dx + dy * dy;
                if (!double.IsFinite(squared)) throw new InvalidDataException("A Bézier slider has points too far apart.");
                if (squared > 0.25) { flat = false; break; }
            }
            var (left, right) = Split(p);
            if (!flat) { pending.Push(right); pending.Push(left); continue; }
            // The points of both halves, then a weighted average of neighbours; this is not the same as even steps of t.
            var buffer = new Vector2[2 * p.Length - 1];
            Array.Copy(left, buffer, p.Length);
            Array.Copy(right, 1, buffer, p.Length, p.Length - 1);
            Append(p[0]);
            for (int i = 1; i < p.Length - 1; i++)
                Append(Quarter(buffer[2 * i - 1], buffer[2 * i], buffer[2 * i + 1]));
        }
        Append(source[^1]); // Only the traversal appends the source endpoint.
        return output;

        // 0.25 * (a + 2b + c) is one statement in the original: rounded to float once.
        static Vector2 Quarter(Vector2 a, Vector2 b, Vector2 c) =>
            new((float)(.25 * ((double)a.X + 2.0 * b.X + c.X)), (float)(.25 * ((double)a.Y + 2.0 * b.Y + c.Y)));

        void Append(Vector2 p)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || output.Count >= MaxSegments + 1)
                throw new InvalidDataException("Curve leaves the finite range or has too many pieces.");
            output.Add(p);
        }
    }

    private static (Vector2[] Left, Vector2[] Right) Split(Vector2[] source)
    {
        var scratch = (Vector2[])source.Clone();
        var left = new Vector2[source.Length];
        var right = new Vector2[source.Length];
        for (int level = 0; level < source.Length; level++)
        {
            left[level] = scratch[0]; right[source.Length - level - 1] = scratch[source.Length - level - 1];
            for (int j = 0; j < source.Length - level - 1; j++) scratch[j] = (scratch[j] + scratch[j + 1]) * (1f / 2f);
        }
        return (left, right);
    }

    // The original runs on the 32-bit .NET Framework, whose numbers are 80 bits wide (x87). Values stored to float variables are
    // rounded to float, but intermediates inside one expression keep higher precision. X87 helpers below emulate
    // that by evaluating such expressions in double and rounding once where the original stores the result.
    // The framework's Vector2.Normalize as observed (300 recorded results): the length is rounded to float,
    // then each component is divided by it with a single rounding.
    public static Vector2 X87Normalize(Vector2 v)
    {
        float length = (float)Math.Sqrt((double)v.X * v.X + (double)v.Y * v.Y);
        return new((float)(v.X / (double)length), (float)(v.Y / (double)length));
    }

    public static float Length(SliderSegment s)
    {
        Vector2 d = s.To - s.From; // stored vector: float components
        return (float)Math.Sqrt((double)d.X * d.X + (double)d.Y * d.Y);
    }
}

public readonly record struct SliderMovement(Vector2 From, Vector2 To, int StartTime, int EndTime)
{
    // Both ends count. The place is interpolated in float; a movement without duration gives its end point.
    public Vector2 Position(int time) => EndTime == StartTime ? To : From + (To - From) *
        (1f - (float)(EndTime - time) / (EndTime - StartTime));
}

// What a checkpoint is, for showing it. The judgement does not use this: it goes by the checkpoint's place in the list.
public enum SliderCheckpointKind { Interior, Repeat, Final }
public sealed record SliderCheckpoint(int Time, SliderCheckpointKind Kind, int Traversal, Vector2 Position);

public sealed record SliderDefinition(CircleDefinition Head, Vector2 Tail,
    int EndTime, double TravelRate, double PixelLength, IReadOnlyList<Vector2> ControlPoints,
    int Traversals, IReadOnlyList<SliderMovement> Movements, IReadOnlyList<SliderCheckpoint> Checkpoints)
{
    public SliderSoundMetadata? Samples { get; init; }
    public SliderGeometry Geometry { get; init; } = null!; // Always supplied by the parser.
    // Tick spacing before the gameplay cap to the slider length (v < 8: base spacing; else divided by the
    // inherited speed factor). The original's star calculator generates its slider sub-objects from this value.
    public double TickSpacing { get; init; }
    public Vector2 EndPosition => Movements[^1].To;
    public int TraversalIndex(int time) => MovementIndex(time) / Geometry.Segments.Count;
    public SliderMovement TraversalEndMovement(int traversal) => Movements[(traversal + 1) * Geometry.Segments.Count - 1];

    // Where two movements meet, the first one counts. A time after the end goes on past the last movement.
    // A time before the start gives the head, only for drawing.
    public int MovementIndex(int time)
    {
        // Movements follow each other without gaps, so the first one ending at or after the time is the first match.
        if (time < Movements[0].StartTime) return 0;
        int low = 0, high = Movements.Count - 1;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (Movements[mid].EndTime >= time) high = mid; else low = mid + 1;
        }
        return low;
    }
    public Vector2 RequiredPosition(int time) => Movements[MovementIndex(time)].Position(time);
    public Vector2 BallPosition(int time)
    {
        if (EndTime >= Head.StartTime) return RequiredPosition(Math.Clamp(time, Head.StartTime, EndTime));
        // A slider whose end lies before its start (its length overflowed): the original's ball follows the movement
        // that is running, if any; otherwise its last movement counts as over and leaves the ball at that movement's end.
        foreach (var movement in Movements)
            if (movement.StartTime <= time && time <= movement.EndTime) return movement.Position(time);
        return EndPosition;
    }
}

public sealed record TimingPoint(double Time, double BeatLength, bool IsBase);

// One line of [TimingPoints] as the original reads it (checked against 25 lines read by the original's own reader).
public readonly record struct TimingLine(double Time, double BeatLength, int Meter, int Set, int Index, int Volume, bool Uninherited, int Effects)
{
    // null = the line is dropped (too short, or a number that is none). An empty third cell and too large numbers throw.
    public static TimingLine? Parse(string line, int defaultSet = 1, int defaultIndex = 0, int defaultVolume = 100)
    {
        string[] c = line.Split(',');
        if (c.Length < 2) return null;
        try
        {
            int effects = c.Length > 7 ? whole(c[7]) : 0;
            double time = number(c[0]), beat = number(c[1]);
            int meter = 4, set = defaultSet, index = defaultIndex, volume = 100; bool own = true;
            if (c.Length > 2)
            {
                meter = c[2][0] == '0' ? 4 : whole(c[2]); set = whole(c[3]);
                index = c.Length > 4 ? whole(c[4]) : 0; volume = c.Length > 5 ? whole(c[5]) : defaultVolume;
                own = c.Length <= 6 || c[6][0] == '1';
            }
            return new(time, !own && beat >= 0 ? -100 : beat, meter, set == 0 ? 2 : set, index, Math.Clamp(volume, 0, 100), own, effects);
        }
        catch (FormatException) { return null; }
    }
    private static int whole(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
    private static double number(string text)
    {
        double v = double.Parse(text.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
        return double.IsInfinity(v) && !text.Contains("Infinity", StringComparison.Ordinal) ? throw new OverflowException() : v; // .NET Framework refuses 1e400
    }
}

// What the score multiplier needs, counted from the lines of the file as the original does it: not from the sorted objects
// or their prepared ends.
public sealed record LegacyScoreMetadata(int FormatVersion, int RowCount, int FirstStart, int LastStart,
    int LastEnd, int BreakMilliseconds, int WholeSeconds, ushort Circles, ushort Sliders, ushort Spinners,
    float Hp, float Od, float Cs)
{
    public int? PartialErrorLine { get; init; }
    public string? PartialError { get; init; }
    public LegacyScoreMultiplier Prepare()
    {
        if (!float.IsFinite(Hp) || !float.IsFinite(Od) || !float.IsFinite(Cs) ||
            Hp < 0 || Hp > 10 || Od < 0 || Od > 10 || Cs < 0 || Cs > 10)
            throw new InvalidDataException("The score multiplier needs HP, OD and CS from 0 to 10.");
        // Every step is rounded to float, as in the original. Objects in 0 seconds give infinity.
        float density = (float)RowCount / (float)WholeSeconds;
        density *= 8f;
        // Infinity is brought to the nearest limit, NaN stays NaN.
        if (density > 16f) density = 16f;
        else if (density < 0f) density = 0f;
        float u = Hp + Od;
        u += Cs;
        u += density;
        u /= 38f;
        u *= 5f;
        double rounded = Math.Round((double)u); // to the even number at .5, as in the original
        // 0 objects with 0 seconds give 0/0 = NaN, and the
        // original's x86 double-to-int conversion yields int.MinValue. Inputs are clamped, so only NaN reaches here.
        if (double.IsNaN(rounded)) return new(this, density, u, int.MinValue);
        return new(this, density, u, (int)rounded);
    }

    // Wrong lines are refused here instead of inventing a value the original would not have.
    public static LegacyScoreMetadata Read(OsuDocument document, int cutBefore)
    {
        var entries = document.ReadStage(OsuReadStage.MetadataRefresh).Where(e => e.LineNumber < cutBefore); int version = document.FormatVersion;
        // Every format version loads; versions below 5 follow the same rules as 5 (their shifted clock is up to the caller).
        int count = 0, first = -1, breaks = 0;
        ushort circles = 0, sliders = 0, spinners = 0;
        float hp = 5, od = 5, cs = 5; // what counts when the file does not say
        string lastStart = "", lastEnd = ""; int? partialLine = null; string? partialError = null;
        foreach (var entry in entries)
        {
            try
            {
            string line = entry.Text, section = entry.Section;
            if (section == "[HitObjects]")
            {
                string[] row = line.Split(',', 7);
                if (row.Length < 4) throw new InvalidDataException("Invalid automatic score metadata hit-object row.");
                if (first == -1) first = Stamp(row[2]); // before the kind of object is looked at, in file order
                int type = Integer(row[3]) & 139;
                switch (type)
                {
                    case 1: circles = unchecked((ushort)(circles + 1)); lastStart = lastEnd = row[2]; break;
                    case 2: sliders = unchecked((ushort)(sliders + 1)); lastStart = lastEnd = row[2]; break;
                    case 8:
                        if (row.Length < 6) throw new InvalidDataException("Spinner metadata needs an end field.");
                        spinners = unchecked((ushort)(spinners + 1)); lastStart = row[2]; lastEnd = row[5]; break;
                    case 128:
                        if (row.Length < 6) throw new InvalidDataException("Hold metadata needs an end field.");
                        sliders = unchecked((ushort)(sliders + 1)); lastStart = lastEnd = row[5].Split(':')[0]; break;
                }
                count = unchecked(count + 1); // lines of an unknown kind count too, so this is not the sum of the three
            }
            else if (section == "[Events]" && line[0] == '2')
            {
                string[] row = line.Split(',');
                if (row.Length < 3) throw new InvalidDataException("Numeric event2 needs start/end break fields.");
                int duration = unchecked(Integer(row[2]) - Integer(row[1]));
                breaks = unchecked(breaks + duration); // as written in the file: overlapping breaks count twice
            }
            else if (section == "[Difficulty]")
            {
                int colon = line.IndexOf(':');
                if (colon < 0) continue;
                string key = line[..colon].Trim(), value = line[(colon + 1)..].Trim();
                if (key is not ("HPDrainRate" or "OverallDifficulty" or "CircleSize")) continue;
                float difficulty;
                if (version < 13)
                {
                    if (!byte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b))
                        throw new InvalidDataException("Pre-v13 score difficulty requires Byte syntax.");
                    difficulty = b;
                }
                else if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out difficulty) || !float.IsFinite(difficulty))
                    throw new InvalidDataException("A difficulty setting is not a finite number.");
                difficulty = Math.Clamp(difficulty, 0f, 10f);
                switch (key) { case "HPDrainRate": hp = difficulty; break; case "OverallDifficulty": od = difficulty; break; case "CircleSize": cs = difficulty; break; }
            }
            }
            catch (Exception e) when (e is InvalidDataException or FormatException or OverflowException)
            { partialLine = entry.LineNumber; partialError = e.Message; break; }
        }
        int last = lastStart.Length == 0 ? -1 : Stamp(lastStart);
        int end = lastEnd.Length == 0 ? -1 : Stamp(lastEnd);
        int seconds = unchecked(unchecked(last - first) - breaks) / 1000;
        return new(version, count, first, last, end, breaks, seconds, circles, sliders, spinners, hp, od, cs) { PartialErrorLine = partialLine, PartialError = partialError };

        static int Integer(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n :
            throw new InvalidDataException("Invalid Int32 score metadata operand.");
        static int Stamp(string text)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ||
                !double.IsFinite(n) || n < int.MinValue || n > int.MaxValue)
                throw new InvalidDataException("A time in the map does not fit a whole number.");
            return (int)n;
        }
    }
}

public sealed record LegacyScoreMultiplier(LegacyScoreMetadata Metadata, float DensityTerm, float BeforeRounding, int K);

// What the health calibration needs of a hit object line. It comes from the file, not from the judgements.
public sealed record HealthObjectSource(int Start, int RawType)
{
    public OriginalRegisteredType? RegisteredType { get; init; }
}
public sealed record HealthBreak(int Start, int End);
public sealed record HealthMapSource(int Version, IReadOnlyList<HealthObjectSource> Rows, IReadOnlyList<HealthBreak> Breaks);

public enum OriginalRegisteredType { Circle, Slider, Spinner, Unknown }
public static class OriginalObjectClassification
{
    // Which kind wins when a line has several kind bits set. The original's two readers do not agree; this is the one that makes the objects.
    public static OriginalRegisteredType Runtime(int raw) => (raw & 1) != 0 ? OriginalRegisteredType.Circle :
        (raw & 2) != 0 ? OriginalRegisteredType.Slider : (raw & 8) != 0 ? OriginalRegisteredType.Spinner : OriginalRegisteredType.Unknown;
}
// The sound part of a hit object line.
public sealed record CircleSampleMetadata(CircleDefinition Object, int RawSound, int StoredMask,
    int BaseSet, int AdditionSet, int Index, int Volume, string Filename, string? RawPayload, string? Error)
{
    public static CircleSampleMetadata Parse(CircleDefinition circle, int raw, string? payload)
    {
        int baseSet = 0, addition = 0, index = 0, volume = 0; string filename = "";
        string? error = null;
        if (!string.IsNullOrEmpty(payload))
        {
            try
            {
                string[] parts = payload.Split(':');
                if (parts.Length < 2) throw new FormatException("Sample payload needs base and addition selectors.");
                baseSet = Convert.ToInt32(parts[0], CultureInfo.InvariantCulture);
                addition = Convert.ToInt32(parts[1], CultureInfo.InvariantCulture);
                if (parts.Length > 2) index = Convert.ToInt32(parts[2], CultureInfo.InvariantCulture);
                if (parts.Length > 3) volume = Math.Clamp(Convert.ToInt32(parts[3], CultureInfo.InvariantCulture), 0, 100);
                if (parts.Length > 4) filename = parts[4];
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            { error = "Malformed circle sample metadata: " + e.Message; }
        }
        return new(circle, raw, raw & 14, baseSet, addition, index, volume, filename, payload, error);
    }
}
// Spinners keep their sound bits as written; those of circles are cleaned up first.
public sealed record SpinnerSampleMetadata(SpinnerDefinition Object, int SourceOrder, CircleSampleMetadata Payload);
// A slider's own sound values, apart from those of its head.
public sealed record SliderSoundMetadata(int RawSound, int RawTraversals, int EffectiveTraversals,
    int Format, int SourceOrder, string? RawEdgeSounds, string? RawEdgeSets, string? RawPayload,
    bool Simple, IReadOnlyList<int> EdgeSounds, IReadOnlyList<int> Bases, IReadOnlyList<int> Additions,
    int BaseSet, int AdditionSet, int Index, int Volume, string Filename, string? Error)
{
    public IReadOnlyList<int> Schedule { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> EdgeSubset { get; init; } = Array.Empty<int>();
    public static SliderSoundMetadata Parse(int sound, int rawTraversals, int format, int sourceOrder,
        string? edgeSounds, string? edgeSets, string? payload)
    {
        if (rawTraversals is < 1 or > 9000) throw new InvalidDataException("Slider repeat count must be 1 to 9000.");
        var sounds = new List<int>(); var bases = new List<int>(); var additions = new List<int>();
        int baseSet = 0, addition = 0, index = 0, volume = 0; string filename = ""; string? error = null;
        bool simple = string.IsNullOrEmpty(edgeSounds);
        try
        {
            if (!simple)
            {
                foreach (string field in edgeSounds!.Split('|').Take(rawTraversals + 1))
                { int.TryParse(field, out int parsed); sounds.Add(parsed); } // What is no number counts as 0, as in the original.
                while (sounds.Count < rawTraversals + 1) sounds.Add(sound);
            }
            if (!string.IsNullOrEmpty(edgeSets))
                foreach (string field in edgeSets.Split('|'))
                {
                    string[] parts = field.Split(':');
                    bases.Add(Convert.ToInt32(parts[0])); additions.Add(Convert.ToInt32(parts[1]));
                }
            if (!simple)
            {
                if (bases.Count > rawTraversals + 1) bases.RemoveRange(rawTraversals + 1, bases.Count - rawTraversals - 1);
                if (additions.Count > rawTraversals + 1) additions.RemoveRange(rawTraversals + 1, additions.Count - rawTraversals - 1);
                while (bases.Count < rawTraversals + 1) bases.Add(0);
                while (additions.Count < rawTraversals + 1) additions.Add(0);
            }
            if (payload is not null)
            {
                string[] parts = payload.Split(':');
                baseSet = Convert.ToInt32(parts[0]); addition = Convert.ToInt32(parts[1]);
                if (parts.Length > 2) index = Convert.ToInt32(parts[2]);
                if (parts.Length > 3) volume = Math.Clamp(Convert.ToInt32(parts[3]), 0, 100);
                if (parts.Length > 4) filename = parts[4];
            }
        }
        catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException)
        { error = "Slider samples unavailable: malformed edge/payload metadata: " + e.Message; }
        return new(sound, rawTraversals, Math.Max(1, rawTraversals), format, sourceOrder, edgeSounds, edgeSets, payload,
            simple, sounds.AsReadOnly(), bases.AsReadOnly(), additions.AsReadOnly(), baseSet, addition, index, volume, filename, error);
    }
    public SliderSoundMetadata Prepare(SliderDefinition slider)
    {
        int count = slider.Checkpoints.Count, h = count / slider.Traversals;
        if (count == 0) return this with { Schedule = Array.Empty<int>(), EdgeSubset = Array.Empty<int>() }; // a slider without a path
        if (h <= 0) throw new InvalidDataException("Unsupported slider sound schedule divisor.");
        return this with { Schedule = slider.Checkpoints.Select(c => c.Time).ToArray(),
            EdgeSubset = slider.Checkpoints.Take(count - 1).Where((_, i) => (i + 1) % h == 0).Select(c => c.Time).ToArray() };
    }
}
public sealed record SampleTiming(double Time, int Set, int Index, int Volume, bool Uninherited, int SourceOrder);
public sealed record SamplePreparationOperand(CircleDefinition? Circle, int Index, string Filename, string? Error)
{
    public SpinnerDefinition? Spinner { get; init; }
    public SliderDefinition? Slider { get; init; }
}
public sealed record CircleSoundMap(string Directory, int Format, IReadOnlyList<CircleSampleMetadata> Circles,
    IReadOnlyList<SampleTiming> Timing, string? TimingError)
{
    public IReadOnlyList<SpinnerSampleMetadata> Spinners { get; init; } = Array.Empty<SpinnerSampleMetadata>();
    // Only for loading the sounds ahead of time.
    public IReadOnlyList<SamplePreparationOperand> RegisteredOverrides { get; init; } = Array.Empty<SamplePreparationOperand>();
}

public sealed record MapDisplayMetadata(string? Difficulty, string? Artist);
public sealed record Beatmap(string Title, float CircleSize, float OverallDifficulty,
    float ApproachRate, IReadOnlyList<CircleDefinition> Circles)
{
    public OsuDocument? Document { get; init; }
    public OsuMetadataSettings? MetadataSettings { get; init; }
    public MapChange? Change { get; init; }
    public double ClockRate => Change?.Speed ?? ModRules.ClockRate(Mods);
    public LegacyScoreMetadata? ScoreMetadata { get; init; }
    public MapDisplayMetadata? DisplayMetadata { get; init; }
    public HealthMapSource? HealthSource { get; init; }
    public CircleSoundMap? CircleSounds { get; init; }
    // Mods the map was loaded with (the Hard Rock flip and stacking happen at load, as in the original).
    public GameMods Mods { get; init; }

    // The song file, if there is one.
    public string? AudioPath { get; init; }
    public IReadOnlyList<SliderDefinition> Sliders { get; init; } = Array.Empty<SliderDefinition>();
    public IReadOnlyList<SpinnerDefinition> Spinners { get; init; } = Array.Empty<SpinnerDefinition>();

    public static Beatmap LoadForPlay(string path, GameMods mods, CancellationToken token = default, bool flipX = false, bool flipY = false, MapChange? change = null)
        => LoadCore(path, token, mods, flipX, flipY, change);

    private static Beatmap LoadCore(string path, CancellationToken token, GameMods mods, bool flipX, bool flipY, MapChange? change)
    {
        flipY ^= (mods & GameMods.HardRock) != 0; // the lazer ruleset's Mirror turns the map the way Hard Rock does
        if (new FileInfo(path).Length > 256 * 1024L * 1024) // our own limit; the largest Aspire map tried is 108 MB
            throw new InvalidDataException("The map file is too large.");
        token.ThrowIfCancellationRequested();
        var document = OsuDocument.ReadForPlay(path, token);
        int version = document.FormatVersion;
        Remake.Moved[]? moved = null; List<string>? targets = null;
        if (change is { RandomSeed: not null } or { TargetSeed: not null })
        {
            // First the map as it is and not turned (this undoes Hard Rock's own turn), then once more with the notes changed.
            var plain = LoadCore(path, token, mods, false, (mods & GameMods.HardRock) != 0, change with { RandomSeed = null, TargetSeed = null });
            if (change.TargetSeed is int target) targets = Remake.Targets(plain, document, target, token);
            else moved = Remake.Random(plain, document, change.RandomSeed!.Value, change.Sharpness, token);
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        OsuMetadataSettings settings = OsuMetadataSettings.Prepare(document, token);
        if (change != null)
            settings = settings with { Hp = change.Hp ?? settings.Hp, Cs = change.Cs ?? settings.Cs, Od = change.Od ?? settings.Od, Ar = change.Ar ?? settings.Ar, ExplicitAr = settings.ExplicitAr || change.Ar != null };
        if (targets != null) settings = settings with { Ar = settings.Ar / 2, ExplicitAr = true };
        // An exception while the original reads the header sections ends that reading at the bad line.
        // Values read before it stay, later header values keep their defaults, and later timing points, events and
        // metadata are lost; hit objects still load (separate loader). Settings already hold the partial values.
        int headerCut = settings.ErrorLine ?? int.MaxValue;
        // The original reads the header sections once, so the first bad line of either reader here ends both.
        LegacyScoreMetadata scoreMetadata = LegacyScoreMetadata.Read(document, headerCut);
        if (change != null) scoreMetadata = scoreMetadata with { Hp = change.Hp ?? scoreMetadata.Hp, Cs = change.Cs ?? scoreMetadata.Cs, Od = change.Od ?? scoreMetadata.Od };
        if (scoreMetadata.PartialErrorLine is int scoreCut && scoreCut < headerCut) headerCut = scoreCut;
        else if (headerCut != int.MaxValue) scoreMetadata = scoreMetadata with { PartialErrorLine = headerCut, PartialError = settings.Error };
        foreach (var entry in document.ReadStage(OsuReadStage.MetadataRefresh, token))
            if (entry.LineNumber < headerCut && entry.Section is "[General]" or "[Metadata]" or "[Difficulty]" && entry.Key is not null && entry.Value is not null)
                fields[entry.Section + entry.Key] = entry.Value;
        var circles = new List<CircleDefinition>();
        var spinners = new List<SpinnerDefinition>();
        var sliderRows = new List<(CircleDefinition Head, Vector2[] Controls, SliderPathKind Kind, double Length, int Traversals, SliderSoundMetadata Samples)>();
        var timing = new List<TimingPoint>();
        var healthRows = new List<HealthObjectSource>();
        var healthBreaks = new List<HealthBreak>();
        var circleSamples = new List<CircleSampleMetadata>();
        var sampleOperands = new List<SamplePreparationOperand>();
        var sampleTiming = new List<SampleTiming>();
        var spinnerSamples = new List<SpinnerSampleMetadata>();
        string? sampleTimingError = null;
        int defaultSet = 1, defaultIndex = 0, defaultVolume = 100; // for timing lines that leave these out; valid from their own line on
        int timingSourceOrder = 0;
        var entries = document.ReadStage(OsuReadStage.RuntimeObjects, token);
        if (targets != null) entries = entries.Where(e => e.Section != "[HitObjects]").Concat(targets.Select(t => new OsuEntry(0, "[HitObjects]", t, null, null)));
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            int lineNumber = entry.LineNumber - 1;
            string line = entry.Text, section = entry.Section;
            if (section != "[HitObjects]" && entry.LineNumber >= headerCut) continue; // lost with the rest of the header
            if (section == "[General]" && line.IndexOf(':') is int cut and > 0)
            {
                string value = line[(cut + 1)..].Trim();
                try
                {
                    switch (line[..cut].Trim())
                    {
                        case "SampleSet": defaultSet = value switch { "None" => 0, "Normal" => 1, "Soft" => 2, "Drum" => 3, _ => int.Parse(value, CultureInfo.InvariantCulture) }; break;
                        case "SampleVolume": defaultVolume = int.Parse(value, CultureInfo.InvariantCulture); break;
                        case "CustomSamples": defaultIndex = value[0] == '1' ? 1 : 0; break;
                    }
                }
                catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException) { headerCut = entry.LineNumber; continue; }
            }
            if (section == "[HitObjects]")
            {
                string[] row = line.Split(',');
                if (row.Length < 5 || !int.TryParse(row[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int time) ||
                    !int.TryParse(row[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type))
                    throw new InvalidDataException($"Line {lineNumber + 1}: only circles, sliders and spinners are supported.");
                OriginalRegisteredType registered = OriginalObjectClassification.Runtime(type);
                if (registered == OriginalRegisteredType.Unknown) throw new InvalidDataException("Only circles, sliders and spinners are supported.");
                bool isSlider = registered == OriginalRegisteredType.Slider, isSpinner = registered == OriginalRegisteredType.Spinner;
                healthRows.Add(new(time, type) { RegisteredType = registered });
                // Only the form is checked; any sound bits are allowed.
                if (!int.TryParse(row[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hitSound))
                    throw new InvalidDataException($"Line {lineNumber + 1}: hitSound (column 5) must be an integer, not empty or malformed.");
                bool isBezier = isSlider && row.Length >= 6 && row[5].StartsWith("B|", StringComparison.Ordinal);
                float x = (int)Math.Clamp(DoubleNumber(row[0], "head X"), 0, 512);
                float y = (int)Math.Clamp(DoubleNumber(row[1], "head Y"), 0, 512);
                // The original accepts negative times. The upper limit is our own.
                if (time > MaxTime) throw new InvalidDataException("An object starts too late.");
                // Both axes are limited to 512, then cut to whole numbers.
                // Hard Rock flips after that (384 - int y).
                int headX = (int)Math.Clamp(x, 0, 512), headY = (int)Math.Clamp(y, 0, 512);
                var head = new CircleDefinition(new(flipX ? 512 - headX : headX, flipY ? 384 - headY : headY), time);
                Remake.Moved? to = moved != null && !isSpinner ? moved[healthRows.Count - 1] : null;
                Vector2 changed(Vector2 p) { p = to!.Value.Of(p); return new(flipX ? 512 - p.X : p.X, flipY ? 384 - p.Y : p.Y); }
                if (to != null) head = head with { Position = changed(new(headX, headY)) };
                int sampleColumn = isSpinner ? 6 : isSlider ? 10 : 5;
                var sample = CircleSampleMetadata.Parse(head, hitSound, row.Length > sampleColumn ? row[sampleColumn] : null);
                sampleOperands.Add(new(!isSlider && !isSpinner ? head : null, sample.Index, sample.Filename, sample.Error));
                if (isSpinner)
                {
                    if (row.Length < 6 || !int.TryParse(row[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int end) ||
                        end > MaxTime || (long)end - time > MaxTime) // ends before the start are kept, as in the original (aspire maps)
                        throw new InvalidDataException($"Line {lineNumber + 1}: spinner needs an end.");
                    var spinner = new SpinnerDefinition(time, end, hitSound, row.Length > 6 ? row[6] : null);
                    spinners.Add(spinner);
                    var payload = sample with { Object = new CircleDefinition(new(256, 192), end), StoredMask = hitSound };
                    spinnerSamples.Add(new(spinner, healthRows.Count - 1, payload));
                    sampleOperands[^1] = sampleOperands[^1] with { Spinner = spinner };
                }
                else if (!isSlider)
                {
                    circles.Add(head);
                    circleSamples.Add(sample);
                }
                else
                {
                    if (row.Length < 8) throw new InvalidDataException($"Line {lineNumber + 1}: slider needs path, span count and pixel length.");
                    int typeEnd = row[5].IndexOf('|');
                    string pathType = typeEnd < 0 ? row[5] : row[5][..typeEnd];
                    SliderPathKind kind = pathType switch
                    {
                        "L" => SliderPathKind.Linear, "B" => SliderPathKind.Bezier,
                        "P" => SliderPathKind.Perfect,
                        "C" => SliderPathKind.Catmull,
                        _ => throw new InvalidDataException("Unknown slider curve type; L, B, P and C are supported.")
                    };
                    // A path with no control points is kept by the original as a slider without a path.
                    var controls = new List<Vector2>();
                    for (int at = typeEnd; at >= 0;) // no Split: a path can hold hundreds of thousands of points
                    {
                        int next = row[5].IndexOf('|', at + 1);
                        var point = row[5].AsSpan(at + 1, (next < 0 ? row[5].Length : next) - at - 1);
                        at = next;
                        int colon = point.IndexOf(':');
                        if (colon < 0 || point[(colon + 1)..].Contains(':')) throw new InvalidDataException("Invalid slider control; expected x:y.");
                        if (controls.Count >= SliderGeometryPreparation.MaxControls) throw new InvalidDataException("Path exceeds the control point bound.");
                        // Both kinds of path read the number as double, cut it to an int and store it as float.
                        // Hard Rock flips a control point's Y before the cut: (int)(384.0 - y).
                        if (to != null) controls.Add(changed(new(ControlCoordinate(point[..colon], null), ControlCoordinate(point[(colon + 1)..], null))));
                        else controls.Add(new(ControlCoordinate(point[..colon], flipX ? 512 : null), ControlCoordinate(point[(colon + 1)..], flipY ? 384 : null)));
                    }
                    // Control points that appear twice are kept.
                    if (controls.Count == 0 || controls[0] != head.Position) controls.Insert(0, head.Position);
                    // A repeat count over 9000 throws in the original; below 1 becomes 1.
                    if (!int.TryParse(row[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int spans) || spans > 9000)
                        throw new InvalidDataException("Slider repeat count must be an integer up to 9000.");
                    if (spans < 1) spans = 1;
                    double length = DoubleNumber(row[7], "slider pixel length");
                    // Length 0 uses the drawn length. Negative or tiny (<= 0.0001) lengths trim away the whole path:
                    // end = start, no checkpoints.
                    var sliderSamples = SliderSoundMetadata.Parse(hitSound, spans, version, healthRows.Count - 1,
                        row.Length > 8 ? row[8] : null, row.Length > 9 ? row[9] : null, row.Length > 10 ? row[10] : null);
                    sliderRows.Add((head, controls.ToArray(), kind, length, spans, sliderSamples));
                }
                if (circles.Count + sliderRows.Count + spinners.Count > 10000) throw new InvalidDataException("The map has more than 10000 objects.");
            }
            else if (section == "[Events]" && line[0] == '2')
            {
                string[] row = line.Split(',');
                if (row.Length < 3 || !int.TryParse(row[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int a) ||
                    !int.TryParse(row[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b))
                    throw new InvalidDataException("Numeric event2 needs Int32 start/end fields.");
                healthBreaks.Add(new(a, b));
            }
            else if (section == "[TimingPoints]")
            {
                TimingLine? point;
                try { point = TimingLine.Parse(line, defaultSet, defaultIndex, defaultVolume); }
                // Only a format error is caught by the line reader; anything else ends the header reading here.
                catch (Exception e) when (e is OverflowException or IndexOutOfRangeException) { headerCut = entry.LineNumber; continue; }
                if (point is not { } p) continue;
                timing.Add(new(p.Time, p.BeatLength, p.Uninherited));
                sampleTiming.Add(new(p.Time, p.Set, p.Index, p.Volume, p.Uninherited, timingSourceOrder));
                timingSourceOrder++;
            }
        }
        if (settings.Mode != 0)
            throw new InvalidDataException("Only osu! standard maps are supported.");
        if (circles.Count + sliderRows.Count + spinners.Count == 0) throw new InvalidDataException("No playable objects found.");
        // Objects sharing a start time keep file order, so sort stably (List.Sort is not stable).
        { var ordered = circles.OrderBy(c => c.StartTime).ToList(); circles.Clear(); circles.AddRange(ordered); }
        var starts = circles.Select(c => c.StartTime).Concat(sliderRows.Select(s => s.Head.StartTime))
            .Concat(spinners.Select(s => s.StartTime)).Order().ToArray();
        var sliders = new List<SliderDefinition>();
        // In play the original prepares each slider again after
        // stacking, from its moved control points, so float rounding can change a stacked slider's length and end time.
        Func<SliderDefinition, Vector2, SliderDefinition>? restack = null;
        if (sliderRows.Count > 0)
        {
            double multiplier = settings.SliderMultiplier;
            double tickRate = settings.SliderTickRate;
            int totalCheckpoints = 0, totalSegments = 0, totalMovements = 0;
            var rowOf = new Dictionary<SliderDefinition, (CircleDefinition Head, Vector2[] Controls, SliderPathKind Kind, double Length, int Traversals, SliderSoundMetadata Samples)>(ReferenceEqualityComparer.Instance);
            restack = (def, newHead) =>
            {
                var r = rowOf[def]; Vector2 delta = newHead - def.Head.Position;
                var again = PrepareSlider(r.Head with { Position = newHead }, r.Controls.Select(p => p + delta).ToArray(), r.Kind, r.Length,
                    r.Traversals, version, multiplier, tickRate, timing, token);
                return slim(again) with { Samples = r.Samples.Prepare(again) };
            };
            foreach (var slider in sliderRows.OrderBy(s => s.Head.StartTime))
            {
                token.ThrowIfCancellationRequested();
                var prepared = PrepareSlider(slider.Head, slider.Controls, slider.Kind, slider.Length, slider.Traversals, version, multiplier, tickRate, timing, token);
                prepared = slim(prepared) with { Samples = slider.Samples.Prepare(prepared) };
                rowOf[prepared] = slider;
                int sourceIndex = slider.Samples.SourceOrder;
                sampleOperands[sourceIndex] = new(null, slider.Samples.Index, slider.Samples.Filename, slider.Samples.Error) { Slider = prepared };
                totalCheckpoints += prepared.Checkpoints.Count;
                if (totalCheckpoints > 1_000_000) throw new InvalidDataException("The map has too many slider ticks."); // our own limit
                totalSegments += prepared.Geometry.Segments.Count; totalMovements += prepared.Movements.Count;
                if (totalSegments > 40_000_000 || totalMovements > 40_000_000) // our own limit, for memory
                    throw new InvalidDataException("The map's sliders have too many pieces.");
                sliders.Add(prepared);
            }
        }
        // Objects may overlap in time, spinners too: the original plays them.
        int maximumEnd = int.MinValue, spinnerEnd = int.MinValue;
        var intervals = circles.Select(c => (Start: c.StartTime, End: c.StartTime, Spinner: false))
            .Concat(sliders.Select(s => (Start: s.Head.StartTime, End: s.EndTime, Spinner: false)))
            .Concat(spinners.Select(s => (Start: s.StartTime, End: s.EndTime, Spinner: true))).OrderBy(v => v.Start);
        foreach (var interval in intervals)
        {
            maximumEnd = Math.Max(maximumEnd, interval.End);
            if (interval.Spinner) spinnerEnd = interval.End;
        }
        // Stacking comes before sounds, health and combos are worked out, because those hold on to the moved objects.
        PrepareStacking(version, settings, restack, circles, sliders,
            circleSamples, sampleOperands, mods, token);
        string title = fields.GetValueOrDefault("[Metadata]Title", Path.GetFileNameWithoutExtension(path));
        string? audioPath = null;
        if (fields.TryGetValue("[General]AudioFilename", out string? audioName) && !string.IsNullOrWhiteSpace(audioName))
        {
            // Only a file inside the map's own folder is opened: no web address, no full path, no way out with "..". This rule is our own.
            audioName = audioName.Trim().Trim('"');
            if (audioName.Length == 0 || Path.IsPathRooted(audioName) || audioName.StartsWith('\\') ||
                audioName.StartsWith('/') || audioName.Contains(':'))
                throw new InvalidDataException("AudioFilename must be a local relative file within the beatmap folder.");
            string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            audioPath = Path.GetFullPath(Path.Combine(directory, audioName.Replace('\\', Path.DirectorySeparatorChar)));
            string prefix = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
            if (!audioPath.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidDataException("AudioFilename must stay within the beatmap folder.");
        }
        var map = new Beatmap(title, settings.Cs, settings.Od,
            settings.Ar, circles.AsReadOnly()) { Document = document.WithoutObjects(), MetadataSettings = settings, AudioPath = audioPath, Mods = mods, Change = change, Sliders = sliders.AsReadOnly(),
                Spinners = spinners.OrderBy(s => s.StartTime).ToArray(), DisplayMetadata = new(fields.GetValueOrDefault("[Metadata]Version"), fields.GetValueOrDefault("[Metadata]Artist")), ScoreMetadata = scoreMetadata,
                HealthSource = new(version, healthRows.AsReadOnly(), healthBreaks.AsReadOnly()),
                CircleSounds = new(Path.GetDirectoryName(Path.GetFullPath(path))!, version,
                    circleSamples.AsReadOnly(), sampleTiming.AsReadOnly(), sampleTimingError)
                    { RegisteredOverrides = sampleOperands.AsReadOnly(), Spinners = spinnerSamples.AsReadOnly() } };
        return map;

        // A play needs the pieces and the whole length; the control points and the lengths on the way are for the star rating.
        static SliderDefinition slim(SliderDefinition s)
        {
            var pieces = PackedSegments.Pack(s.Geometry.Segments); var lengths = s.Geometry.CumulativeLengths;
            return s with
            {
                ControlPoints = [], Movements = s.Movements is PathMovements m ? m.On(pieces) : s.Movements,
                Geometry = s.Geometry with { Controls = [], SourceControls = [], RawSegments = pieces, Segments = pieces,
                    CumulativeLengths = lengths.Count > 1 ? [lengths[^1]] : lengths }
            };
        }
    }

    // Stacking: notes close in time and place are moved apart a little. Runs before sounds, health and combos are worked out.
    private sealed class StackingSource(SamplePreparationOperand source)
    {
        public CircleDefinition? Circle { get; } = source.Circle;
        public SliderDefinition? Slider { get; } = source.Slider;
        public SpinnerDefinition? Spinner { get; } = source.Spinner;
        public int Height { get; set; }
        public int Start => Circle?.StartTime ?? Slider?.Head.StartTime ?? Spinner!.StartTime;
        public int End => Circle?.StartTime ?? Slider?.EndTime ?? Spinner!.EndTime;
        public Vector2 RawHead => Circle?.Position ?? Slider?.Head.Position ?? new Vector2(256, 192);
        // The virtual end is the last *traversal* endpoint (even repeats end
        // at the head); translate only after discovery has consumed this value.
        public Vector2 RawEnd => Slider?.EndPosition ?? RawHead;
    }

    private static void PrepareStacking(int version, OsuMetadataSettings settings,
        Func<SliderDefinition, Vector2, SliderDefinition>? restack, List<CircleDefinition> circles, List<SliderDefinition> sliders,
        List<CircleSampleMetadata> circleSamples, List<SamplePreparationOperand> operands,
        GameMods mods, CancellationToken token)
    {
        // Osu! mode only. The original runs the modern
        // backward pass for version > 5 and the legacy forward pass otherwise. Preempt uses the
        // approach rate after the mods (the original stacks with the mods of the play).
        if (settings.Mode != 0) return;
        StackingSource[] objects = operands.Select(o => new StackingSource(o))
            .OrderBy(o => o.Start).ToArray();
        double ar = ModRules.Adjust(settings.Ar, ModRules.HardRockOther, mods);
        int preempt = (int)(ar > 5 ? 1200 + (450 - 1200) * (ar - 5.0) / 5 :
            ar < 5 ? 1200 - (1200 - 1800) * (5.0 - ar) / 5 : 1200);
        float threshold = (float)preempt * settings.StackLeniency;
        if (version > 5) ModernStacking(objects, threshold, token);
        else LegacyStacking(objects, threshold, token);
        // A tenth of the circle radius, as float; the radius comes from CS on a 512x384 field (scale 1), as in the
        // star calculation. CS5 gives 32.013118743896484 / 3.2013118267059326.
        // The circle size is the one after the mods (Easy halves it, Hard Rock x1.3), like the approach rate above.
        double cs = ModRules.Adjust(settings.Cs, ModRules.HardRockCircleSize, mods);
        float diameter = (float)((float)(512f / 8f) * (1 - .699999988079071 * ((cs - 5) / 5)));
        float radius = (float)((double)(float)((double)(float)(diameter / 2f) / (float)(384f / 384f)) * (float)1.0004099607467651);
        float step = radius / 10f;
        var circleMoves = new Dictionary<CircleDefinition, CircleDefinition>(ReferenceEqualityComparer.Instance);
        var sliderMoves = new Dictionary<SliderDefinition, SliderDefinition>(ReferenceEqualityComparer.Instance);
        foreach (StackingSource source in objects)
        {
            token.ThrowIfCancellationRequested();
            if (source.Height == 0) continue;
            Vector2 prepared = source.RawHead - new Vector2((float)source.Height * step);
            if (source.Circle is { } circle)
                circleMoves.Add(circle, circle with { Position = prepared, StackHeight = source.Height });
            else if (source.Slider is { } slider)
            {
                SliderDefinition moved = restack!(slider, prepared);
                sliderMoves.Add(slider, moved with { Head = moved.Head with { StackHeight = source.Height } });
            }
        }
        for (int i = 0; i < circles.Count; i++)
            if (circleMoves.TryGetValue(circles[i], out var updated)) circles[i] = updated;
        for (int i = 0; i < sliders.Count; i++)
            if (sliderMoves.TryGetValue(sliders[i], out var updated)) sliders[i] = updated;
        for (int i = 0; i < circleSamples.Count; i++)
            if (circleMoves.TryGetValue(circleSamples[i].Object, out var updated))
                circleSamples[i] = circleSamples[i] with { Object = updated };
        for (int i = 0; i < operands.Count; i++)
        {
            var entry = operands[i];
            if (entry.Circle is { } circle && circleMoves.TryGetValue(circle, out var newCircle))
                operands[i] = entry with { Circle = newCircle };
            else if (entry.Slider is { } slider && sliderMoves.TryGetValue(slider, out var newSlider))
                operands[i] = entry with { Slider = newSlider };
        }
    }

    // The modern pass, backwards over the whole map. The original's first step only resets heights and
    // extends the range for partial calls, so it is a no-op here.
    private static void ModernStacking(StackingSource[] objects, float threshold, CancellationToken token)
    {
        for (int i = objects.Length - 1; i > 0; i--)
        {
            token.ThrowIfCancellationRequested();
            StackingSource outer = objects[i];
            if (outer.Height != 0 || outer.Spinner is not null) continue;
            bool circleBranch = outer.Circle is not null; // fixed when anchor moves
            if (!circleBranch && outer.Slider is null) continue;
            StackingSource anchor = outer;
            for (int n = i - 1; n >= 0; n--)
            {
                StackingSource earlier = objects[n];
                if (earlier.Spinner is not null) continue;
                int gap = circleBranch ? anchor.Start - earlier.End :
                    anchor.Start - earlier.Start; // whole numbers, as in the original
                if ((float)gap > threshold) break; // equality remains eligible
                if (circleBranch && earlier.Slider is not null &&
                    StackingClose(earlier.RawEnd, anchor.RawHead))
                {
                    int difference = anchor.Height - earlier.Height + 1;
                    for (int j = n + 1; j <= i; j++)
                        if (StackingClose(earlier.RawEnd, objects[j].RawHead))
                            objects[j].Height -= difference;
                    break;
                }
                if (StackingClose(circleBranch ? earlier.RawHead : earlier.RawEnd, anchor.RawHead))
                {
                    earlier.Height = anchor.Height + 1;
                    anchor = earlier;
                }
            }
        }
    }

    // The old pass (version <= 5): forwards, on the places in the file. A slider's end is here
    // its drawn path end (not the end-time position). Spinners take part (fixed at 256,192).
    private static void LegacyStacking(StackingSource[] objects, float threshold, CancellationToken token)
    {
        for (int i = 0; i < objects.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            StackingSource obj = objects[i];
            int trackedEnd = obj.End;
            if (obj.Height != 0 && obj.Slider is null) continue;
            int negative = 0;
            Vector2 pathEnd = obj.Slider is { } slider ? slider.Geometry.Segments[^1].To : obj.RawHead;
            for (int j = i + 1; j < objects.Length && (float)objects[j].Start - threshold <= (float)trackedEnd; j++)
            {
                if (StackingClose(objects[j].RawHead, obj.RawHead))
                {
                    obj.Height++;
                    trackedEnd = objects[j].End;
                }
                else if (StackingClose(objects[j].RawHead, pathEnd))
                {
                    negative++;
                    objects[j].Height -= negative;
                    trackedEnd = objects[j].End;
                }
            }
        }
    }

    private static bool StackingClose(Vector2 a, Vector2 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return (float)Math.Sqrt((double)(dx * dx + dy * dy)) < 3f;
    }

    private static double DoubleNumber(ReadOnlySpan<char> text, string name)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            throw new InvalidDataException($"Invalid finite number for {name}.");
        return value;
    }

    private static float ControlCoordinate(ReadOnlySpan<char> text, double? flipIn = null)
    {
        double value = DoubleNumber(text, "Bézier control coordinate");
        if (flipIn is { } size) value = size - value;
        if (value < int.MinValue || value > int.MaxValue)
            throw new InvalidDataException("A Bézier slider has points outside the whole number range.");
        return (float)(int)value; // double -> int (cut) -> float, without limits
    }

    private static SliderDefinition PrepareSlider(CircleDefinition head, Vector2[] controls, SliderPathKind kind, double length,
        int traversals, int version, double multiplier, double tickRate, List<TimingPoint> timing, CancellationToken token)
    {
        // The order in the list matters. The speed is looked up at the time cut to a whole number, the tick spacing at the exact time.
        double effectiveBeat = 0, spacingFactor = 1;
        if (timing.Count > 0)
        {
            int baseIndex = 0, inheritedIndex = 0, rawIndex = 0;
            for (int i = 0; i < timing.Count; i++)
            {
                if (Whole(timing[i].Time) <= head.StartTime)
                {
                    if (timing[i].IsBase) baseIndex = i; else inheritedIndex = i;
                }
                if (timing[i].Time <= head.StartTime) rawIndex = i;
            }
            effectiveBeat = timing[baseIndex].BeatLength *
                (inheritedIndex > baseIndex && timing[inheritedIndex].BeatLength < 0 ? InverseSv(timing[inheritedIndex].BeatLength) : 1);
            spacingFactor = InverseSv(timing[rawIndex].BeatLength);
        }
        double spacing = (100.0 * multiplier) / tickRate;
        double velocity = effectiveBeat > 0 ? (spacing * tickRate) * (1000.0 / effectiveBeat) : spacing * tickRate;
        SliderGeometry geometry = SliderGeometryPreparation.Prepare(head.Position, controls, kind, length, version, token);
        length = geometry.RequestedLength; // resolved (length 0 -> drawn length)
        if (!double.IsFinite(velocity) || velocity <= 0)
            throw new InvalidDataException("Unsupported slider geometry or travel rate.");
        if (geometry.Degenerate)
            return new SliderDefinition(head, head.Position, head.StartTime, velocity, length, geometry.Controls, traversals,
                new[] { new SliderMovement(head.Position, head.Position, head.StartTime, head.StartTime) },
                Array.Empty<SliderCheckpoint>()) { Geometry = geometry, TickSpacing = version < 8 ? spacing : spacing / spacingFactor };

        double q = Math.Min(version < 8 ? spacing : spacing / spacingFactor, length);
        // An inherited NaN makes the spacing NaN. Nothing compares true with it, so the slider gets no ticks but keeps its speed.
        if (double.IsInfinity(q) || q <= 0) throw new InvalidDataException("Unsupported slider checkpoint spacing.");
        // The time of a movement and the distance since the last tick are counted separately.
        if ((long)geometry.Segments.Count * traversals > 40_000_000) throw new InvalidDataException("The map's sliders have too many pieces."); // our own limit, for memory
        var times = new int[geometry.Segments.Count * traversals + 1]; int moved = 0;
        var components = new List<SliderCheckpoint>();
        double absoluteTime = head.StartTime, phase = 0, carry = 0;
        float[] distances = geometry.CumulativeLengths.Select((v, i) => (float)(v - (i == 0 ? 0 : geometry.CumulativeLengths[i - 1]))).ToArray();
        double duration = distances.Sum(d => 1000.0 * d / velocity /* the original's x87 maths keeps 1000f*d unrounded before the widening cast */);
        // A travel time that does not fit 32 bits makes the end int.MinValue, as in the original (maps use it on purpose).
        if (!double.IsFinite(duration) || absoluteTime + duration * traversals is > MaxTime and < 2147483648.0)
            throw new InvalidDataException("A slider ends too late.");
        for (int traversal = 0; traversal < traversals; traversal++)
        {
            bool reverse = traversal % 2 == 1;
            // The original starts each traversal
            // from the TRIMMED path length (sum of the prepared segments), not the drawn length.
            double remaining = geometry.CumulativeLengths.Count > 0 ? geometry.CumulativeLengths[^1] : geometry.UnadjustedLength;
            bool suppressed = false;
            for (int step = 0; step < geometry.Segments.Count; step++)
            {
                int index = reverse ? geometry.Segments.Count - 1 - step : step;
                SliderSegment segment = geometry.Segments[index];
                double dt = 1000.0 * distances[index] / velocity;
                times[moved] = Whole(absoluteTime);
                absoluteTime += dt;
                times[++moved] = Whole(absoluteTime);
                carry += distances[index];
                while (carry >= q && !suppressed)
                {
                    phase += q; carry -= q; remaining -= q;
                    suppressed = remaining <= 0.01 * velocity;
                    if (suppressed) break;
                    AddCheckpoint(Stamp(phase), SliderCheckpointKind.Interior, traversal);
                    // The tick's picture sits at its distance along the path, not where the ball is at the rounded time.
                    Vector2 from = reverse ? segment.To : segment.From, to = reverse ? segment.From : segment.To;
                    float share = 1f - (float)(carry / Vector2.Distance(from, to));
                    components[^1] = components[^1] with { Position = from + (to - from) * share };
                }
            }
            phase += carry;
            AddCheckpoint(Stamp(phase), traversal == traversals - 1 ? SliderCheckpointKind.Final : SliderCheckpointKind.Repeat, traversal);
            if (suppressed) carry = 0;
            else { phase -= q - carry; carry = q - carry; }
        }
        int end = Whole(absoluteTime);
        // Only the last checkpoint is moved forward a little. The list is not sorted afterwards, as in the original.
        components[^1] = components[^1] with { Time = Math.Max(unchecked(head.StartTime + (end - head.StartTime) / 2), unchecked(components[^1].Time - 36)) };
        var definition = new SliderDefinition(head, geometry.Segments[^1].To, end, velocity, length,
            geometry.Controls, traversals, new PathMovements(geometry.Segments, times), components.AsReadOnly()) { Geometry = geometry, TickSpacing = version < 8 ? spacing : spacing / spacingFactor };
        for (int i = 0; i < components.Count; i++)
        {
            var c = components[i];
            // Only for drawing the ticks; the judgement does not use these places.
            if (c.Kind != SliderCheckpointKind.Interior) components[i] = c with { Position = definition.TraversalEndMovement(c.Traversal).To };
        }
        return definition;

        int Stamp(double distance)
        {
            double t = head.StartTime + ((double)(float)distance / velocity) * 1000.0;
            return t > int.MinValue && t < int.MaxValue ? (int)t : int.MinValue; // NaN or too large values, as the original's 32-bit conversion gives them
        }
        void AddCheckpoint(int time, SliderCheckpointKind kind, int traversal)
        {
            if (components.Count >= 100_000) throw new InvalidDataException("Slider has too many ticks."); // our own limit
            components.Add(new(time, kind, traversal, default));
        }
    }

    public const int MaxTime = 1_000_000_000; // our own limit: eleven days; keeps sums of song times inside 32 bits
    // The original's conversion to a whole number: what does not fit becomes int.MinValue (.NET today would give the nearest).
    private static int Whole(double t) => t > int.MinValue && t < 2147483648.0 ? (int)t : int.MinValue;

    private static double InverseSv(double beatLength) =>
        beatLength >= 0 ? 1 : Math.Clamp((float)-beatLength, 10f, 1000f) / 100f; // NaN stays NaN, as in the original
}
