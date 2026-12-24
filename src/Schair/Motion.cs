using System.Numerics;
using osu.Framework.Utils;
using osu.Game.Rulesets.Mods;
using Ohno.CircleGame.Gameplay;
using Ohno.CircleGame.Rendering;

namespace Ohno.Ruleset;

// What the mods that only change the picture (Transform, Wiggle, Grow, Spin In, Traceable, Barrel Roll, ...) do to the pictures of a note. Only frozen copies are changed.
public class Motion
{
    private const int step = 100; // Wiggle picks a new place this often, in milliseconds

    private readonly Swirl? swirl;
    private readonly OhnoWiggle? wiggle;
    private readonly SizeMod? size;
    private readonly OhnoApproachDifferent? approach;
    private readonly OhnoBarrelRoll? wheel;
    private readonly bool spinIn, trace;
    private readonly int preempt;
    private readonly HashSet<Sprite> rings = [], pieces = [], hidden = [], upright = []; // approach circles; what of a head spins in; what Traceable hides; what Barrel Roll leaves upright
    private readonly Dictionary<Sprite, Rgb> outlines = [];
    private readonly Dictionary<Sprite, Note> notes = [];
    private readonly OhnoDepth? depth;
    private readonly (int Start, double Length)[]? beats; // Target Practice
    /// <summary>Magnetised and Repel: where the play has the notes now.</summary>
    public Drift? Drift;
    private sealed record Note(int Index, int Start, int End, bool Slider, Vector2 Head, bool Grows) { public Vector2[]? Places; }

    public static Motion? For(IReadOnlyList<Mod> mods, PlayfieldScene scene, Beatmap map, bool showFirst) => mods.Any(m => m is OhnoTransform or PictureMod or OhnoDepth or OhnoMagnetised or OhnoRepel or OhnoTargetPractice) ? new(mods, scene, map, showFirst) : null;

    private double beatAt(int time)
    {
        double found = beats!.Length > 0 ? beats[0].Length : 1000;
        foreach (var (start, length) in beats) { if (start > time) break; found = length; }
        return found;
    }

    private Motion(IReadOnlyList<Mod> mods, PlayfieldScene scene, Beatmap map, bool showFirst)
    {
        preempt = scene.Preempt;
        if (mods.Any(m => m is OhnoTransform)) swirl = new Swirl(scene);
        wiggle = mods.OfType<OhnoWiggle>().FirstOrDefault(); size = mods.OfType<SizeMod>().FirstOrDefault();
        approach = mods.OfType<OhnoApproachDifferent>().FirstOrDefault(); wheel = mods.OfType<OhnoBarrelRoll>().FirstOrDefault();
        if (mods.Any(m => m is OhnoTargetPractice)) beats = Remake.Beats(map);
        depth = mods.OfType<OhnoDepth>().FirstOrDefault(); bool drifts = mods.Any(m => m is OhnoMagnetised or OhnoRepel);
        spinIn = mods.Any(m => m is OhnoSpinIn); trace = mods.Any(m => m is OhnoTraceable);
        foreach (var o in scene.Objects)
        {
            var parts = o.Head is { } h ? o.Ends.Prepend(h) : o.Ends;
            foreach (var part in parts) upright.UnionWith([part.Circle, part.Overlay, part.Ring, part.Number]);
            if (o.Head is { } head)
            {
                rings.Add(head.Ring);
                if (o.Kind == SceneKind.Circle) pieces.UnionWith([head.Circle, head.Overlay, head.Number]);
            }
            if (!trace) continue;
            foreach (var s in o.Sprites) if (s is BodySprite) outlines[s] = o.Colour;
            if (showFirst && o == scene.Objects[0]) continue;
            foreach (var part in parts) hidden.UnionWith([part.Circle, part.Overlay, part.Number]);
        }
        if (wiggle == null && size == null && approach == null && !spinIn && depth == null && !drifts && beats == null) return;
        foreach (var o in scene.Objects)
        {
            // The head as it is drawn, so with its place in a stack: the picture nearest to where the map puts it.
            var head = o.Circle?.Position ?? o.Slider?.Head.Position ?? default; float best = float.MaxValue; var drawn = head;
            foreach (var s in o.Sprites)
                if (s is not (BodySprite or BodyFlash) && Vector2.DistanceSquared(s.Position, head) is var d && d < best) { best = d; drawn = s.Position; }
            var note = new Note(o.Index, o.Start, o.End, o.Kind == SceneKind.Slider, drawn, o.Kind != SceneKind.Spinner);
            foreach (var s in o.Sprites) notes[s] = note;
        }
    }

    /// <summary>Changes the copy. Returns how much larger it became.</summary>
    public float Apply(Sprite s, Sprite copy, int now)
    {
        float grown = apply(s, copy, now);
        if (depth != null && notes.TryGetValue(s.CopyOf ?? s, out var note) && note.Grows)
        {
            float far = Drift.Scale(depth.MaxDepth.Value, now, note.Start, note.Slider ? note.End : null, preempt);
            grow(copy, new(256, 192), far); grown *= far;
        }
        if (wheel == null) return grown;
        float turn = wheel.Angle(now);
        if (copy is BodySprite or BodyFlash) { copy.Turn = turn; copy.Shrink = OhnoBarrelRoll.Size; return grown; }
        if (copy.Field == SpriteField.Playfield) { var at = copy.Position + copy.Shift; copy.Shift += wheel.Turned(at, now) - at; }
        copy.Scale *= OhnoBarrelRoll.Size;
        if (!upright.Contains(s.CopyOf ?? s)) copy.Rotation += turn;
        return grown;
    }

    /// <summary>Traceable: the colours of a body that is only its border, in the note's own colour.</summary>
    public byte[]? OutlineOf(Sprite body, int count)
    {
        if (!outlines.TryGetValue(body, out var c)) return null;
        var bytes = SliderBodyShape.Gradient((c.R, c.G, c.B), (c.R, c.G, c.B), 64);
        for (int i = 0; i < count; i++)
        {
            float x = i / (float)(count - 1), left = Math.Clamp((14 / 64f - x) / (2 / 64f), 0, 1);
            if (x <= 12 / 64f) continue;
            (bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]) = (c.R, c.G, c.B, (byte)(255 * left));
        }
        return bytes;
    }

    private float apply(Sprite s, Sprite copy, int now)
    {
        if (swirl != null) copy.Shift = swirl.At(s, now);
        if (trace && hidden.Contains(s.CopyOf ?? s)) copy.Alpha = 0;
        if (!notes.TryGetValue(s.CopyOf ?? s, out var note)) return 1;
        if (Drift != null && depth == null) copy.Shift += Drift.At(note.Index, now).Shift;
        if (wiggle != null) copy.Shift += place(note, now);
        if (!note.Grows || now >= note.Start) return 1;
        if (beats != null)
        {
            // Half as large and half as bright at first; it grows until its time and lights up a beat before.
            float grey = Math.Clamp((float)(now - (note.Start - beatAt(note.Start) - 96)) / 96, 0, 1) / 2 + 0.5f;
            copy.Colour = new((byte)(copy.Colour.R * grey), (byte)(copy.Colour.G * grey), (byte)(copy.Colour.B * grey));
            return grow(copy, note.Head, 0.5f + Math.Clamp((now - (note.Start - preempt)) / (float)preempt, 0, 1) / 2);
        }
        if (approach != null && rings.Contains(s)) copy.Scale = Interpolation.ValueAt(now, approach.Scale.Value, 1f, note.Start - preempt, note.Start, approach.Curve);
        if (spinIn)
        {
            float t = Math.Clamp((now - (note.Start - preempt)) / (float)preempt, 0, 1), eased = 0.5f - MathF.Cos(t * MathF.PI) / 2;
            if (now >= note.Start - preempt && now < note.Start - preempt + PlayfieldScene.FadeIn && s.CopyOf == null) copy.Alpha = 1;
            if (pieces.Contains(s.CopyOf ?? s))
            {
                float wide = 2 - eased; copy.Scale *= wide; copy.Stretch = eased / wide; copy.Rotation += (1 - eased) * 2 * MathF.PI;
                return wide;
            }
            return grow(copy, note.Head, eased);
        }
        if (size == null) return 1;
        float done = Math.Clamp((now - (note.Start - preempt)) / (float)preempt, 0, 1);
        float k = size.StartScale.Value + (1 - size.StartScale.Value) * MathF.Sin(done * MathF.PI / 2);
        return grow(copy, note.Head, k);
    }

    private static float grow(Sprite copy, Vector2 centre, float k)
    {
        if (copy is BodySprite or BodyFlash) { copy.Grow = k; copy.Shift += centre * (1 - k); } // its picture covers the window
        else { copy.Scale *= k; copy.Shift += (copy.Position - centre) * (k - 1); }
        return k;
    }

    private Vector2 place(Note note, int now)
    {
        int before = preempt / step, during = Math.Max(0, note.End - note.Start) / step;
        if (note.Places == null)
        {
            var random = new Random(note.Start); note.Places = new Vector2[before + during];
            for (int i = 0; i < note.Places.Length; i++)
            {
                double angle = random.NextDouble() * 2 * Math.PI, far = random.NextDouble() * wiggle!.Strength.Value * 7;
                note.Places[i] = new((float)(far * Math.Cos(angle)), (float)(far * Math.Sin(angle)));
            }
        }
        // First the steps up to the note's start, then those of its length; each one takes 100 ms from the place before it.
        int since = now >= note.Start && during > 0 ? now - note.Start + before * step : Math.Min(now - (note.Start - preempt), before * step);
        if (since <= 0 || note.Places.Length == 0) return default;
        int at = since / step;
        if (at >= note.Places.Length) return note.Places[^1];
        return Vector2.Lerp(at == 0 ? default : note.Places[at - 1], note.Places[at], since % step / (float)step);
    }
}
