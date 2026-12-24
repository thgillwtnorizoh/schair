using Ohno.CircleGame.Rendering;

namespace Ohno.Ruleset;

// The sprite copies that the update side hands to the drawing side. A heavy map shows thousands of them hundreds of times a second;
// made anew each time that was 200 MB of garbage per second, so a picture nobody draws any more is written over.
// Everything here runs on the update thread. A draw node is only given a new picture while the draw thread does not use that node.
internal sealed class FramePool
{
    private readonly Stack<Frame> free = [];
    private Frame? shown; private int age;

    public Frame Next() { var f = free.Count > 0 ? free.Pop() : new Frame(age); f.Begin(); return f; }
    public void Show(Frame next) { Exchange(ref shown, next); }

    public void Exchange(ref Frame? held, Frame next)
    {
        if (held == next) return;
        next.Holders++;
        if (held is { } old && --old.Holders == 0 && old.Age == age) free.Push(old);
        held = next;
    }

    // The copies point to the sprites of their scene; an old scene must not live on through them.
    public void Clear() { free.Clear(); age++; }

    public sealed class Frame(int age)
    {
        private static readonly Sprite blank = new();
        private readonly List<Sprite> sprites = [], plain = [];
        private int used;
        public readonly int Age = age; public int Holders;
        public IReadOnlyList<Sprite> Sprites => sprites;

        public void Begin() { sprites.Clear(); used = 0; }

        private Sprite next() { if (used == plain.Count) plain.Add(new Sprite()); return plain[used++]; }

        // A sprite as new, for something that is drawn in this picture only.
        public Sprite Fresh() { var s = next(); blank.FreezeInto(s, 0); s.FreezeItself(0); return s; }

        public Sprite Copy(Sprite s, int now)
        {
            Sprite copy;
            if (s.Original == s) (copy = s).FreezeItself(now); // from Fresh
            else if (s.GetType() == typeof(Sprite)) s.FreezeInto(copy = next(), now);
            else copy = s.Freeze(now);
            sprites.Add(copy); return copy;
        }

        public void TakeBack() { if (sprites[^1].GetType() == typeof(Sprite)) used--; sprites.RemoveAt(sprites.Count - 1); }
    }
}
