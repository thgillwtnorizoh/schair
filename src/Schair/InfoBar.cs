using osu.Framework.Graphics.Sprites;
using osu.Game.Beatmaps;
using osu.Game.Localisation;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Types;
using osuTK;

namespace Ohno.Ruleset;

/// <summary>The bars under a map's title in song select: circles, sliders, spinners, and how absurd the map is: how hard its
/// hardest seconds are, or the share of notes that one cursor cannot play, whichever is more. Song select asks again for every map,
/// mod and mod setting, so it is counted from lazer's own notes with the lengths the file states; no slider path is worked out. The mods' speed,
/// circle size and approach rate count. With a mod that puts the notes elsewhere nothing is known, and the bar says so.</summary>
public sealed record MapInfo(int Circles, int Sliders, int Spinners, int Absurd, double Strain, double Leap, double Aim, double Crowd, bool Unknown)
{
    private const double fastest = 8; // field units per ms; the widest jumps of ranked maps stay below it
    public int Notes => Circles + Sliders + Spinners;
    // Strain: each note asks an effort of the hand, the larger of two. Turning: how much the cursor's velocity must change at
    // the note, over the time since the last one squared; 1 = the triangles at 3:27 of "sink to the deep sea world", which the best
    // player cannot hold; smaller circles than its CS 4 make it more, bigger ones less, by their radius. Tapping: 1 = 300 BPM streams. The effort is averaged over the last seconds, so a burst counts little and
    // a long part without rest counts fully. The map's strain is what it holds for eight seconds in all.
    private const double turning = 3e-4, tapping = 50, memory = 4000, held = 8000;
    // Nothing up to 0.2 (no map below five stars that was measured gets there), full from 0.9.
    public double Hardness => Math.Clamp((Strain - 0.2) / 0.7, 0, 1);
    // Three kinds of map that ask little of the above and are absurd all the same; each limit lies above the ordinary maps measured.
    // Leaps: how fast the cursor must fly, in field units per ms, over a third of a second; held for 0.7 s in all, so a map of a few bursts counts.
    private const double leapMemory = 300, leapHeld = 700;
    public double Leaps => Math.Clamp((Leap - 3) / 2, 0, 1);
    // Tiny circles: each jump by its length in circles, on a log scale as aiming goes, over its time; times how much smaller than CS 4 the
    // circles are, beyond a quarter. The root lets it start early: a CS 7 map is odd before it is hard.
    private const double tiny = 1.25;
    public double Tiny => Math.Sqrt(Math.Clamp((Aim - 1) / 3, 0, 1));
    // A crowded screen: notes that lie partly over the one to hit now and come more than 450 ms after it, by how long they are in the way,
    // times the notes on screen. A stream has moved on by then, and an easy map has few notes on screen.
    private const double soon = 450;
    public double Crowded => Math.Clamp((Crowd - 0.07) / 0.22, 0, 1);
    // Separate measures; the highest one is shown.
    public double Absurdity => Notes == 0 || Unknown ? 0 : new[] { Hardness, Leaps, Tiny, Crowded, (double)Absurd / Notes }.Max();

    private static double radius(double size) => Math.Max(1, 54.4 - 4.48 * size);

    /// <summary>A value averaged over the last moments, and the level it holds for some time in all.</summary>
    private sealed class Lasting(double memory, double held)
    {
        private double now; private readonly List<(double Value, double Time)> all = [];
        public void Add(double value, double gap)
        {
            double kept = Math.Exp(-gap / memory); now = now * kept + value * (1 - kept);
            all.Add((now, Math.Min(gap, 1000)));
        }
        public double Level()
        {
            double time = 0;
            foreach (var (value, t) in all.OrderByDescending(a => a.Value)) if ((time += t) >= held) return value;
            return 0;
        }
    }

    /// <param name="circleSize">With the play's mods, as the approach rate.</param>
    /// <param name="rates">The mods that change the speed.</param>
    /// <param name="unknown">A mod puts the notes elsewhere.</param>
    public static MapInfo Of(IBeatmap map, double circleSize, double approachRate, IReadOnlyList<IApplicableToRate> rates, bool unknown)
    {
        int circles = 0, sliders = 0, spinners = 0, absurd = 0;
        double wide = 2 * radius(circleSize), small = radius(4) / radius(circleSize);
        // Times are those the player lives through, so the song's are divided by its speed there. Only whether a slider is still held is
        // asked in the file's own times: the 5 ms allow for its rounding.
        double clock = 0, lastStart = 0, rate = 1;
        Vector2? from = null; double freeAt = double.NegativeInfinity, slack = 0, heldTo = double.NegativeInfinity, before = double.NegativeInfinity, twoBefore = before; bool afterSpinner = false;
        Vector2 speed = default; var strain = new Lasting(memory, held); var leap = new Lasting(leapMemory, leapHeld); var aim = new Lasting(memory, held);
        double tinier = Math.Max(0, small - tiny); var seen = new List<(double Start, Vector2? At, double Gap, double Rate)>();
        foreach (var note in map.HitObjects)
        {
            var path = note as IHasPathWithRepeats; var spinner = path == null ? note as IHasDuration : null;
            double fileStart = note.StartTime, fileEnd = Math.Max(fileStart, note.GetEndTime());
            clock += (fileStart - lastStart) / rate; lastStart = fileStart;
            rate = 1; foreach (var mod in rates) rate = mod.ApplyToRate(fileStart, rate);
            double start = clock, end = start + (fileEnd - fileStart) / rate, length = path?.Path.ExpectedDistance.Value ?? 0;
            var at = (note as IHasPosition)?.Position;
            bool cannot = fileStart < heldTo - 5 // something else is still held
                || start - twoBefore < 10 // the third note of one moment: there are two keys
                || spinner == null && at is { } to && from is { } last && (to - last).Length - wide - slack > fastest * Math.Max(0, start - freeAt) // too far away
                || length > wide && length * (path!.RepeatCount + 1) > fastest * (end - start); // the ball is too fast
            if (cannot) absurd++;

            double gap = start - before;
            if (gap > 0 && double.IsFinite(gap))
            {
                double effort = 0, far = 0; Vector2 now = default;
                if (spinner == null && !afterSpinner)
                {
                    // out of a slider the cursor may come from anywhere on it
                    if (at is { } here && from is { } there && here != there) now = (here - there) * (float)(Math.Max(0, 1 - slack / (here - there).Length) / gap);
                    far = now.Length * gap;
                    effort = Math.Min(2, Math.Max((now - speed).Length * small / (gap * gap) / turning, Math.Pow(tapping / gap, 4)));
                }
                speed = now;
                strain.Add(effort, gap); leap.Add(Math.Min(12, far / gap), gap); aim.Add(tinier * Math.Log2(1 + far / wide) / (Math.Max(gap, 50) / 1000), gap);
            }
            seen.Add((start, spinner != null ? null : at, gap, rate));
            afterSpinner = spinner != null;
            if (path != null) sliders++; else if (spinner != null) spinners++; else circles++;

            // Where the cursor is afterwards. The end of a slider lies at most its length away; after a spinner it can be anywhere.
            from = spinner != null ? null : at; freeAt = end; slack = path != null && path.RepeatCount % 2 == 0 ? length : 0;
            if (path != null && path.Path.ExpectedDistance.Value == null) from = null;
            if (path != null || spinner != null) heldTo = Math.Max(heldTo, fileEnd);
            twoBefore = before; before = start;
        }
        var crowd = new Lasting(memory, held); double shownFor = approachRate < 5 ? 1200 + 120 * (5 - approachRate) : 1200 - 150 * (approachRate - 5);
        for (int i = 0; i < seen.Count; i++)
        {
            var (start, at, gap, speedThere) = seen[i]; if (!(gap > 0 && double.IsFinite(gap))) continue;
            double load = 0; int shown = 0;
            if (at is { } here)
                for (int j = i + 1; j < seen.Count && j < i + 200 && seen[j].Start - start < shownFor / speedThere; j++)
                {
                    if (seen[j].At is not { } there) continue;
                    double apart = (there - here).Length; shown++;
                    if (apart > 6 && apart < wide) load += Math.Max(0, seen[j].Start - start - soon) / 1000 * (1 - apart / wide); // up to 6: a stack, read as one
                }
            crowd.Add(load * shown / 10, gap);
        }
        return new MapInfo(circles, sliders, spinners, absurd, strain.Level(), leap.Level(), aim.Level(), crowd.Level(), unknown);
    }

    /// <summary>Smile, sweating grin, grimace, flushed, dizzy, and a skull when the bar is full.</summary>
    public static char Face(double percent) => percent switch { <= 0 => '\uf118', < 25 => '\uf583', < 50 => '\uf57f', < 75 => '\uf579', < 100 => '\uf567', _ => '\uf54c' };

    public IEnumerable<BeatmapStatistic> Bars()
    {
        float played = Math.Max(1, Circles + Sliders);
        yield return new BeatmapStatistic { Name = BeatmapStatisticStrings.Circles, Content = Circles.ToString(), CreateIcon = () => new BeatmapStatisticIcon(BeatmapStatisticsIconType.Circles), BarDisplayLength = Circles / played };
        // Three entries: lazer has no room for a fourth beside its own four, and squeezes all of them into a cut-off list.
        // So the spinners stand behind the sliders, with a small ring.
        yield return new BeatmapStatistic { Name = BeatmapStatisticStrings.Sliders, Content = Spinners > 0 ? $"{Sliders}+{Spinners}\uf192" : Sliders.ToString(), CreateIcon = () => new BeatmapStatisticIcon(BeatmapStatisticsIconType.Sliders), BarDisplayLength = Sliders / played };
        // lazer's text cannot hold a colour emoji, but the icon font it falls back to has faces. The name must stay the same for
        // every map, or lazer builds all bars again. A little is never shown as nothing, nor nearly everything as everything.
        double percent = Absurdity <= 0 ? 0 : Absurdity >= 1 ? 100 : Math.Clamp(Math.Round(Absurdity * 100), 1, 99);
        yield return new BeatmapStatistic { Name = "Absurdity", Content = Unknown ? "?" : $"{percent:0}% {Face(percent)}", CreateIcon = () => new SpriteIcon { Icon = FontAwesome.Solid.Dizzy }, BarDisplayLength = (float)Absurdity };
    }
}
