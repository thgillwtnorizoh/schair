using System.Numerics;

namespace Ohno.CircleGame.Rendering;

// Playfield to window pixels with the original's own order of float roundings.
// The order matters: aspire picture sliders depend on hundredths of a pixel.
public readonly record struct WindowMapping
{
    public float Scale { get; }
    public Vector2 Offset { get; }

    // editor: the original does not move the field up there.
    public WindowMapping(int width, int height, bool editor = false)
    {
        // A window taller than 5:4 is drawn as 5:4.
        if (height > width * 0.8f) height = (int)(width * 0.8f);
        float ratio = height / 480f;
        float fieldWidth = 512f * ratio, fieldHeight = 384f * ratio;
        Scale = fieldHeight / 384f;
        Offset = new((float)(((double)width - fieldWidth) / 2), (float)(((double)height - fieldHeight) / 4 * 3 + (float)(editor ? 0 : -16.0 * ratio)));
    }

    // Cursor position in the window to playfield units.
    public Vector2 ToField(Vector2 window) => new((window.X - Offset.X) / Scale, (window.Y - Offset.Y) / Scale);

    // Two separate roundings: scale, store, then move.
    public Vector2 ToWindow(Vector2 p)
    {
        float x = p.X * Scale, y = p.Y * Scale;
        return new(x + Offset.X, y + Offset.Y);
    }
}
