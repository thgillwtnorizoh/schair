using System.Globalization;
using System.Numerics;

namespace Ohno.CircleGame.Gameplay;

// keys as the original stores them: 1 and 4 are the left side, 2 and 8 the right one.
public readonly record struct ReplayFrame(int Time, Vector2 Cursor, int Keys)
{
    // Cursor dances only. Drawn: where the cursor is seen, when the rules get another place. DrawnOnly: no input, only something to see.
    public Vector2? Drawn { get; init; }
    public bool DrawnOnly { get; init; }
    public Vector2 Shown => Drawn ?? Cursor;
    public int Buttons => ((Keys & 5) != 0 ? 1 : 0) | ((Keys & 10) != 0 ? 2 : 0);
}

// Plays stored frames through a session by the original's rule: every stored frame gets a game frame at exactly its
// time, with input; in between the game runs on with the cursor on its way, and nothing is held, spun or collected.
public static class ReplayRun
{
    // "dt|x|y|keys," as in the replay file, already unpacked. The entry with dt -12345 only holds the random seed.
    public static IReadOnlyList<ReplayFrame> Parse(string text)
    {
        var frames = new List<ReplayFrame>();
        int time = 0;
        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] f = part.Split('|');
            if (f.Length != 4 || !int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dt) || !int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int keys) ||
                !float.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) || !float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)) continue;
            if (dt == -12345) continue;
            time += dt;
            frames.Add(new(time, new(Math.Clamp(x, -500, 1000), Math.Clamp(y, -500, 1000)), keys));
        }
        return frames;
    }

    // gap: game frames between the stored ones, in song ms.
    public static void Play(PlaySession session, IReadOnlyList<ReplayFrame> frames, int gap = 4)
    {
        int now = int.MinValue; if (frames.Any(f => f.DrawnOnly)) frames = [.. frames.Where(f => !f.DrawnOnly)];
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            if (f.Time < now) continue; // the game never goes back for a stored frame
            // The original stores 60 frames a second, so a hole this long means it stood still: no game frames in between.
            if (now != int.MinValue && f.Time - now < 500)
                for (int t = now + gap; t < f.Time && !session.Failed; t += gap)
                    session.Frame(t, Vector2.Lerp(frames[i - 1].Cursor, f.Cursor, (t - now) / (float)(f.Time - now)), frames[i - 1].Buttons, false, gap, inputStep: false);
            if (session.Failed) { fall(session); return; }
            session.Frame(f.Time, f.Cursor, f.Buttons, true, now == int.MinValue ? 0 : f.Time - now);
            now = f.Time;
            if (session.Failed) { fall(session); return; }
        }
        for (int end = session.LastEnd + 400; now < end && !session.Failed; now += gap) session.Frame(now + gap, frames.Count > 0 ? frames[^1].Cursor : default, 0, false, gap, inputStep: false);
        if (session.Failed) fall(session);
    }

    // After failing the original lets the song slow down, 300 Hz less of 44100 on each 60 Hz tick, and judges on without
    // input until the pitch is down to 101 Hz; then its fail menu stops the play.
    private static void fall(PlaySession session)
    {
        double time = session.Now, tick = 1000.0 / 60, speed = session.Map.ClockRate;
        for (double pitch = 44100 - 300; pitch > 101; pitch -= 300) { time += tick * speed * pitch / 44100; session.Frame((int)time, new(-500, -500), 0, true, tick, inputStep: false); }
    }
}
