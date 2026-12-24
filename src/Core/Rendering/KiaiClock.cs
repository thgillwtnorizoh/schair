using Ohno.CircleGame.Gameplay;

namespace Ohno.CircleGame.Rendering;

// Follows the map's timing lines during a play: when a kiai part begins and when a new beat begins.
// Kiai belongs to the current line, also an inherited one; beats are counted from the last uninherited line.
public sealed class KiaiClock
{
    private readonly List<TimingLine> lines = [];
    private int line = -1, beat;

    public bool On { get; private set; }
    public bool Started { get; private set; } // true in the frame a kiai part begins
    public bool NewBeat { get; private set; }
    public double BeatLength { get; private set; }

    public KiaiClock(Beatmap map)
    {
        foreach (var entry in map.Document?.Section("[TimingPoints]") ?? [])
            try { if (TimingLine.Parse(entry.Text) is { } l) lines.Add(l); }
            catch (Exception e) when (e is OverflowException or IndexOutOfRangeException) { break; }
        On = lines.Count > 0 && (lines[0].Effects & 1) != 0; // a map that begins in kiai shows no fountain
    }

    public void Update(int now)
    {
        Started = NewBeat = false;
        if (lines.Count == 0) return;
        int own = 0, speed = 0;
        for (int i = 0; i < lines.Count; i++) if (lines[i].Time <= now) { if (lines[i].Uninherited) own = i; else speed = i; }
        int current = Math.Max(own, speed);
        if (current != line)
        {
            line = current;
            bool kiai = (lines[current].Effects & 1) != 0;
            if (kiai != On) { On = kiai; Started = kiai; }
        }
        BeatLength = lines[own].BeatLength;
        if (!(BeatLength > 0)) return;
        double passed = (now - lines[own].Time) / BeatLength;
        int number = (int)passed + (passed < 0 ? -1 : 0);
        if (number != beat) { beat = number; NewBeat = true; }
    }
}
