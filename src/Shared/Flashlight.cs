using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Vector2 = System.Numerics.Vector2;

namespace Ohno.Game.Play;

// The Flashlight mod: osu!'s own black picture with a hole, following the cursor a little late; the hole shrinks at 100 and 200
// combo and opens in breaks, and all gets darker while a slider is held. A skin can not change the picture.
public sealed class Flashlight
{
    private readonly Sprite hole, cover;
    private readonly float width;
    private float size = 1;
    private readonly Sprite[] around;

    // Only the lazer ruleset changes these; the values here are the original's.
    public float Delay { get; init; } = 120;
    public float Size { get; init; } = 1;
    public bool ByCombo { get; init; } = true;

    public Flashlight(ISkin skin, float width)
    {
        this.width = width;
        var p = skin.Find("flashlightv2", (int)SkinSource.Default) ?? throw new InvalidOperationException("osu!'s flashlight picture was not found, Flashlight can not be played.");
        hole = new Sprite { Frames = [p], Field = SpriteField.Screen, Colour = Rgb.Black };
        cover = new Sprite { Frames = [new SkinPicture("white", width * 1.6f + 1, 768, SkinSource.Default)], Field = SpriteField.Screen, Origin = SpriteOrigin.TopLeft, Colour = Rgb.Black, Alpha = 0 };
        // A light set smaller than the original's no longer reaches the edges of the screen with its picture.
        around = Enumerable.Range(0, 4).Select(_ => new Sprite { Frames = cover.Frames, Field = SpriteField.Screen, Origin = SpriteOrigin.TopLeft, Colour = Rgb.Black }).ToArray();
        Clear();
    }

    public void Clear() { size = 1; hole.Position = new((width - 640) / 2, 0); cover.Alpha = 0; }

    // Does not leave the 640 x 480 area in the middle of a wide window.
    public void Update(double elapsed, Vector2 cursor, int combo, bool resting, bool holding)
    {
        float side = (width - 640) / 2;
        Vector2 to = new(Math.Clamp(cursor.X - side, 0, 640) + side, Math.Clamp(cursor.Y, 0, 480));
        float p = Math.Min(1, (float)elapsed / Delay); hole.Position += (to - hole.Position) * (p * (2 - p));
        float aim = resting ? 8 : combo < 100 || !ByCombo ? 3.2f : combo < 200 ? 2.6f : 2, step = 0.1f * (float)(elapsed / (1000.0 / 60));
        size = size > aim ? Math.Max(aim, size - step) : Math.Min(aim, size + step);
        cover.Alpha = holding ? 0.8f : 0;
    }

    public void Draw(List<Sprite> to) { hole.Scale = size * 1.6f * Size; to.Add(hole); if (Size < 1) surround(to); if (cover.Alpha > 0) to.Add(cover); }

    private void surround(List<Sprite> to)
    {
        float w = hole.Frames[0].Width * size * Size / 2 - 1, h = hole.Frames[0].Height * size * Size / 2 - 1, wide = width + 1;
        around[0].Position = new(hole.Position.X - w - wide, 0); around[1].Position = new(hole.Position.X + w, 0);
        around[2].Position = new(0, hole.Position.Y - h - 480); around[3].Position = new(0, hole.Position.Y + h);
        to.AddRange(around);
    }
}
