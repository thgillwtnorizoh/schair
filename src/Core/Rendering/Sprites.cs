using System.Numerics;
using Ohno.CircleGame.Gameplay;

namespace Ohno.CircleGame.Rendering;

// Where a picture came from; the original ranks beatmap over user skin over default and changes some looks for default pictures.
public enum SkinSource { Default = 1, User = 2, Beatmap = 4 }

// A loaded skin picture. Width and Height are in 1x pixels (an @2x file of 256 px counts as 128). Handle belongs to the game.
public sealed record SkinPicture(string Name, float Width, float Height, SkinSource Source, object? Handle = null);

public enum StepKind : byte { Fade, Move, Scale, Rotate, Colour }
public enum Ease : byte { None, Out, In, OutCubic = 7, InOutCubic = 8, InQuint = 12, OutQuint = 13, OutCirc = 22, OutElastic = 25, OutElasticHalf = 26, OutElasticQuarter = 27, OutBack = 30, OutBounce = 33 } // the original's numbers
public enum SpriteField : byte { Playfield, Screen } // Playfield: osu px; Screen: the 480-high screen space of spinners
public enum SpriteOrigin : byte { Centre, TopLeft, TopRight, BottomLeft, BottomRight, CentreRight, CentreLeft, BottomCentre }

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public override string ToString() => $"{R},{G},{B}";
    public static readonly Rgb White = new(255, 255, 255), Black = new(0, 0, 0);
    // Dim of combo-coloured sprites: each channel x 0.75, truncated.
    public Rgb Dimmed => new((byte)(R * 0.75f), (byte)(G * 0.75f), (byte)(B * 0.75f));
    public int Sum => R + G + B;
}

// Pending marks the fades and scales that the original replaces when the object is hit or missed.
public readonly record struct SpriteStep(StepKind Kind, int Start, int End, float From, float To, Ease Ease = Ease.None)
{
    public Vector2 FromAt { get; init; }
    public Vector2 ToAt { get; init; }
    public Rgb FromColour { get; init; }
    public Rgb ToColour { get; init; }
    public bool Pending { get; init; }

    public static SpriteStep Move(Vector2 from, Vector2 to, int start, int end, Ease ease = Ease.None) => new(StepKind.Move, start, end, 0, 0, ease) { FromAt = from, ToAt = to };
    public static SpriteStep Tint(Rgb from, Rgb to, int start, int end) => new(StepKind.Colour, start, end, 0, 0) { FromColour = from, ToColour = to };

    private static double bounce(double p) => p < 4 / 11.0 ? 7.5625 * p * p : p < 8 / 11.0 ? 7.5625 * (p - 6 / 11.0) * (p - 6 / 11.0) + 0.75 : p < 10 / 11.0 ? 7.5625 * (p - 9 / 11.0) * (p - 9 / 11.0) + 0.9375 : 7.5625 * (p - 10.5 / 11) * (p - 10.5 / 11) + 0.984375;

    // The original's rule: time at the start gives the first value, a zero-length step its last one; single precision result.
    public static float Value(float from, float to, int now, int start, int end, Ease ease)
    {
        if (from == to) return from;
        int t = now - start, length = end - start;
        if (t == 0) return from;
        if (length == 0) return to;
        double change = to - from; // the subtraction is done in single precision first
        if (t == length) return (float)(from + change);
        double p = (double)t / length;
        return (float)(ease switch
        {
            Ease.Out => -change * p * (p - 2.0) + from,
            Ease.In => change * p * p + from,
            Ease.OutCubic => change * ((p - 1) * (p - 1) * (p - 1) + 1) + from,
            Ease.InQuint => change * p * p * p * p * p + from,
            Ease.OutQuint => change * ((p - 1) * (p - 1) * (p - 1) * (p - 1) * (p - 1) + 1) + from,
            Ease.OutCirc => change * Math.Sqrt(1 - (p - 1) * (p - 1)) + from,
            Ease.OutElastic => change * (Math.Pow(2, -10 * p) * Math.Sin((p - 0.075) * 2 * Math.PI / 0.3) + 1) + from,
            Ease.OutElasticHalf => change * (Math.Pow(2, -10 * p) * Math.Sin((0.5 * p - 0.075) * 2 * Math.PI / 0.3) + 1) + from,
            Ease.OutElasticQuarter => change * (Math.Pow(2, -10 * p) * Math.Sin((0.25 * p - 0.075) * 2 * Math.PI / 0.3) + 1) + from,
            Ease.OutBounce => change * bounce(p) + from,
            Ease.OutBack => change * ((p - 1) * (p - 1) * (2.70158 * (p - 1) + 1.70158) + 1) + from,
            _ => change * p + from,
        });
    }
}

// One drawn picture of the original's sprite manager: a list of timed steps decides what is seen.
public class Sprite
{
    public IReadOnlyList<SkinPicture> Frames = [];
    public double FrameTime = 1000.0 / 60; // the original's starting value
    public bool PlayOnce, Reverse;
    public bool Keep; // stays after its last step (menus)
    public SpriteField Field;
    public SpriteOrigin Origin;
    public Vector2 Position;
    public Vector2 Shift; // moved this far when drawn, in playfield units: only in frozen copies
    public float Stretch = 1; // the picture's height against its width: only in frozen copies
    public float Turn, Shrink = 1; // a slider body turned and made smaller about the playfield's centre: only in frozen copies
    public float Grow = 1; // a slider body drawn larger or smaller: only in frozen copies
    public Sprite? CopyOf; // the picture a kiai beat lights up
    public float Depth, Alpha = 1, Scale = 1, Rotation;
    public bool FlipX, FlipY, Additive, TurnsWithMovement;
    public (float Top, float Bottom)? Clip; // only for screen pictures that are not turned: drawn between these heights
    public bool? Still; // for screens that build their sprites anew in every frame: was it at the same place the last time?
    public Rgb Colour = Rgb.White;
    public List<SpriteStep> Steps { get; private set; } = [];
    // The way of a slider ball. Stands for one movement step per piece (what the original creates), looked up instead of stepped
    // through: a path can have 300,000 pieces, and drawing must never slow the game down.
    public SliderDefinition? Travel;

    // Cut from the top, used by the old spinner metre: first drawn row and number of rows in 1x pixels; -1 = whole picture.
    public int CutTop, CutHeight = -1;
    public float CutWidth = -1;        // the health bar: visible width in 1x pixels
    public Vector2 OriginShift;        // moves the origin further right and down, in 1x pixels

    // Where the origin lies inside a picture of the given size, in 1x pixels.
    public Vector2 OriginIn(float width, float height) => OriginShift + new Vector2(
        Origin switch { SpriteOrigin.Centre or SpriteOrigin.BottomCentre => width / 2, SpriteOrigin.TopRight or SpriteOrigin.BottomRight or SpriteOrigin.CentreRight => width, _ => 0 },
        Origin switch { SpriteOrigin.Centre or SpriteOrigin.CentreRight or SpriteOrigin.CentreLeft => height / 2, SpriteOrigin.BottomLeft or SpriteOrigin.BottomRight or SpriteOrigin.BottomCentre => height, _ => 0 });

    public float Fallen = 1, FallTurn; // fail animation: factor for the height, extra turn
    public bool Finished { get; private set; }
    public (float X, float Y) DrawnAt; // last window position, kept by the game

    // Start of the first step in the list, which need not be the earliest; the original goes by it too.
    public int FirstTime => Travel?.Head.StartTime ?? (Steps.Count == 0 ? int.MinValue : Steps[0].Start);

    // Brings the sprite to the given game time. False = not drawn. Values no step has touched yet keep what they had.
    public bool Advance(int now)
    {
        bool future = false, past = false, active = false;
        int done = 0; // bit per StepKind
        if (Travel != null)
        {
            var all = Travel.Movements; int first = all[0].StartTime, last = all[^1].EndTime;
            if (now <= first || now < last) future = true;
            if (now >= all[0].EndTime) past = true;
            if (now >= first && now <= last)
            {
                active = true; done |= 1 << (int)StepKind.Move;
                var m = all[Travel.MovementIndex(now)];
                apply(SpriteStep.Move(m.From, m.To, m.StartTime, m.EndTime), now);
            }
            else if (now > last) { Position = all[^1].To; done |= 1 << (int)StepKind.Move; }
        }
        for (int i = 0; i < Steps.Count; i++)
        {
            var s = Steps[i];
            if (s.Start >= now || s.End > now) { future = true; if (s.Start > now) continue; }
            if (s.End <= now) { past = true; if (s.End < now) continue; }
            active = true;
            int bit = 1 << (int)s.Kind;
            if ((done & bit) != 0) continue; // the first running step of a kind wins
            done |= bit;
            apply(s, now);
        }
        Finished = !future && !active;
        if (!(future && past) && !active && !(Keep && past)) return false;
        for (int i = Steps.Count - 1; i >= 0; i--) // then the last finished step of each remaining kind
        {
            var s = Steps[i];
            int bit = 1 << (int)s.Kind;
            if (s.End >= now || (done & bit) != 0) continue;
            done |= bit;
            switch (s.Kind)
            {
                case StepKind.Fade: Alpha = s.To; break;
                case StepKind.Scale: Scale = s.To; break;
                case StepKind.Rotate: Rotation = s.To; break;
                case StepKind.Move: Position = s.ToAt; break;
                case StepKind.Colour: Colour = s.ToColour; break;
            }
        }
        return Alpha > 0.001f && !float.IsNaN(Scale);
    }

    private void apply(in SpriteStep s, int now)
    {
        switch (s.Kind)
        {
            case StepKind.Fade: Alpha = SpriteStep.Value(s.From, s.To, now, s.Start, s.End, s.Ease); break;
            case StepKind.Scale: Scale = SpriteStep.Value(s.From, s.To, now, s.Start, s.End, s.Ease); break;
            case StepKind.Rotate: Rotation = SpriteStep.Value(s.From, s.To, now, s.Start, s.End, s.Ease); break;
            case StepKind.Move:
                Position = new(SpriteStep.Value(s.FromAt.X, s.ToAt.X, now, s.Start, s.End, s.Ease), SpriteStep.Value(s.FromAt.Y, s.ToAt.Y, now, s.Start, s.End, s.Ease));
                if (TurnsWithMovement)
                    Rotation = MathF.Atan2(s.ToAt.Y - s.FromAt.Y, s.ToAt.X - s.FromAt.X) - (Reverse ? MathF.PI : 0);
                break;
            case StepKind.Colour:
                Colour = new(channel(s.FromColour.R, s.ToColour.R, s, now), channel(s.FromColour.G, s.ToColour.G, s, now), channel(s.FromColour.B, s.ToColour.B, s, now));
                break;
        }
    }

    private static byte channel(byte from, byte to, in SpriteStep s, int now) => (byte)Math.Clamp(SpriteStep.Value(from, to, now, s.Start, s.End, s.Ease), 0, 255);

    public SkinPicture? Picture(int now)
    {
        if (Frames.Count < 2) return Frames.Count == 0 ? null : Frames[0];
        int last = Frames.Count - 1, start = Travel?.Head.StartTime ?? (Steps.Count > 0 ? Steps[0].Start : now);
        int frame = Math.Max(0, (int)Math.Floor((now - start) / FrameTime));
        frame = PlayOnce ? Math.Min(frame, last) : frame % (last + 1);
        return Frames[Reverse ? last - frame : frame];
    }

    // For a game that draws on another thread than it updates: a copy that no longer changes, with this moment's picture.
    public Sprite? Original { get; private set; }
    public SkinPicture? Shown { get; private set; }
    public virtual Sprite Freeze(int now) { var copy = (Sprite)MemberwiseClone(); copy.Original = this; copy.Shown = Picture(now); return copy; }

    // The same without making garbage: writes over a copy that is no longer looked at. Only for plain sprites; every field
    // must be named here (the memory check compares it with Freeze).
    public void FreezeInto(Sprite copy, int now)
    {
        copy.Frames = Frames; copy.FrameTime = FrameTime; copy.PlayOnce = PlayOnce; copy.Reverse = Reverse; copy.Keep = Keep;
        copy.Field = Field; copy.Origin = Origin; copy.Position = Position; copy.Shift = Shift; copy.Grow = Grow; copy.Stretch = Stretch; copy.Turn = Turn; copy.Shrink = Shrink; copy.CopyOf = CopyOf;
        copy.Depth = Depth; copy.Alpha = Alpha; copy.Scale = Scale; copy.Rotation = Rotation;
        copy.FlipX = FlipX; copy.FlipY = FlipY; copy.Additive = Additive; copy.TurnsWithMovement = TurnsWithMovement;
        copy.Clip = Clip; copy.Still = Still; copy.Colour = Colour; copy.Steps = Steps; copy.Travel = Travel;
        copy.CutTop = CutTop; copy.CutHeight = CutHeight; copy.CutWidth = CutWidth; copy.OriginShift = OriginShift;
        copy.Fallen = Fallen; copy.FallTurn = FallTurn; copy.Finished = Finished; copy.DrawnAt = DrawnAt;
        copy.Original = this; copy.Shown = Picture(now);
    }

    // For a sprite made for one picture only: it is its own copy.
    public void FreezeItself(int now) { Original = this; Shown = Picture(now); }

    public void RemovePending() => Steps.RemoveAll(s => s.Pending);
}

// Numbers are drawn digit by digit; Offsets are the digits' left edges in 1x pixels.
public sealed class NumberSprite : Sprite
{
    public float[] Offsets = [];
    public float Width, Height;

    // fixedWidth: every digit takes the width of a 5, so a running score does not jitter.
    public void SetText(string text, IReadOnlyDictionary<char, SkinPicture> digits, int overlap, bool fixedWidth = false)
    {
        float wide = fixedWidth && digits.TryGetValue('5', out var five) ? five.Width : 0;
        var frames = new List<SkinPicture>(); var offsets = new List<float>();
        float x = 0; Height = 0;
        for (int i = 0; i < text.Length; i++)
        {
            x -= i == 0 ? 0 : overlap;
            if (!digits.TryGetValue(text[i], out var digit)) continue;
            bool even = wide > 0 && char.IsAsciiDigit(text[i]);
            offsets.Add(even ? x + (wide - digit.Width) / 2 : x); frames.Add(digit);
            x += even ? wide : digit.Width;
            if (Height == 0) Height = digit.Height;
        }
        Width = x; Frames = frames; Offsets = offsets.ToArray();
    }
}

// The "particle" burst: 150 pictures flying out of one point.
public sealed class ParticleSprite : Sprite
{
    public const int Count = 150, MaxLife = 1200, Reach = 70;
    public readonly int Born;
    private readonly (Vector2 Direction, int Life)[] parts = new (Vector2, int)[Count];
    private readonly int longest;

    public ParticleSprite(SkinPicture picture, Vector2 at, int now, Random random)
    {
        Frames = [picture]; Position = at; Born = now; Additive = true;
        for (int i = 0; i < Count; i++)
        {
            int life = random.Next(MaxLife / 3, MaxLife);
            double angle = random.NextDouble() * Math.PI * 2;
            parts[i] = (new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * (float)(random.NextDouble() * Reach), life);
            longest = Math.Max(longest, life);
        }
    }

    public bool Alive(int now) => now - Born <= longest;

    // Offset from the centre in 1x pixels and opacity, as in the original's vertex program.
    public (Vector2 Offset, float Alpha) Part(int i, int now)
    {
        float age = now - Born; var (direction, life) = parts[i];
        return (direction * Math.Clamp((age + 100f) / (life + 100f), 0, 1), 1 - Math.Clamp(age / life, 0, 1));
    }
}

// Draw order of the original (higher = in front), in single precision like its own.
public static class SpriteDepth
{
    public static float Back(int time) => (float)(0.8f - time % 6000000 / 10000000.0);
    public static float Front(int time) => (float)(0.8f + time % 6000000 / 30000000.0);
    public static float Low(int time) => (float)(time % 1999999 / 10000000.0);
}
