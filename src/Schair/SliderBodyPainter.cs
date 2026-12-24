using Ohno.CircleGame.Rendering;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Rendering.Vertices;
using osu.Framework.Graphics.Shaders;
using osu.Framework.Graphics.Textures;
using System.Diagnostics;
using osuTK;
using osuTK.Graphics;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;

namespace Ohno.Ruleset;

// Draws one slider body the way stable does: the body goes into a window-sized buffer through a drawing
// area as large as the whole path, then the buffer is placed at the area's corner. The graphics driver shrinks areas over
// its size limit, which squeezes the picture. With OpenGL the driver does the squeezing. lazer mostly runs on
// Direct3D 11, so here the squeezed area is worked out and only its part inside the window is asked for: the same pixels.
// Works in window pixels. Only used while drawing.
public sealed class SliderBodyPainter(IReadOnlyList<BodyPiece> path, (byte, byte, byte) track, (byte, byte, byte) border, float osuRadius, byte[]? colours = null, bool editor = false) : IDisposable
{
    // The original's editor draws bodies below its menu bar, at a slightly smaller size and without the play's shift upwards, so
    // other sliders reach over the top and get squeezed. The bar's height comes from Windows; this one was read
    // off a picture of the editor at 1920x1080. The finished picture is then brought to the size and place of the play.
    private const int menuBar = 30;
    public bool Editor => editor;
    private WindowMapping mappingOf(Vector2I window) => editor ? new(window.X, window.Y - menuBar, true) : new(window.X, window.Y);
    // The editor's picture is enlarged a little, so its lower edge would come into view without some spare height.
    private int bufferHeight(Vector2I window) => editor ? window.Y + 16 : window.Y;
    private RectangleF placed(Vector2I window, Vector2 shift, float grow)
    {
        if (grow != 1) // larger or smaller about the playfield's corner; the shift brings the slider's head back to its place
        {
            var at = placed(window, default, 1); var corner = new WindowMapping(window.X, window.Y).Offset;
            return new(at.X * grow + corner.X * (1 - grow) + shift.X, at.Y * grow + corner.Y * (1 - grow) + shift.Y, at.Width * grow, at.Height * grow);
        }
        if (!editor) return new(Box.ScreenX + shift.X, Box.ScreenY + shift.Y, window.X, window.Y);
        var own = mappingOf(window); var play = new WindowMapping(window.X, window.Y); float k = play.Scale / own.Scale;
        return new((Box.ScreenX - own.Offset.X) * k + play.Offset.X + shift.X, (Box.ScreenY - own.Offset.Y) * k + play.Offset.Y + shift.Y, window.X * k, bufferHeight(window) * k);
    }

    private static Quad turned(RectangleF at, Vector2I window, float turn, float shrink)
    {
        if (turn == 0 && shrink == 1) return at;
        var middle = new WindowMapping(window.X, window.Y).ToWindow(new(256, 192)); float cos = MathF.Cos(turn) * shrink, sin = MathF.Sin(turn) * shrink;
        Vector2 corner(float x, float y) { x -= middle.X; y -= middle.Y; return new(middle.X + x * cos - y * sin, middle.Y + x * sin + y * cos); }
        return new Quad(corner(at.Left, at.Top), corner(at.Right, at.Top), corner(at.Left, at.Bottom), corner(at.Right, at.Bottom));
    }

    // Largest drawing area. Stable leaves this to the graphics driver; 32768 is what current drivers use.
    public static int ViewportLimit = 32768;
    // OpenGL only, to check against: leave the squeezing to the driver, as stable does.
    public static bool DriverSqueezes;

    public BodyBox Box { get; private set; }

    // How the time of the slowest body so far was spent, for the test program: milliseconds, corner points and calls to the card.
    public static (double Shape, double Points, double Card, int Corners, int Calls) Slowest;
    // For the test program: hand over every small part by itself, as before the parts were joined.
    public static bool Apart;

    private const int Room = 8; // parts that go to the graphics card in one call
    private BodyGeometry? geometry; private Vector2I shapedFor; // the body in the pixels of this window size
    private IFrameBuffer? buffer;
    private Texture? gradient;
    private float drawn = -1, drawnGone; private int painted; // pieces that are in the buffer for good

    // Shared by every body, like the original's two buffers.
    private static IVertexBatch<TexturedVertex3D>? quads, fans;
    // Window-sized buffers of finished bodies, used again by later ones.
    private static readonly Stack<IFrameBuffer> spare = new();

    public void Draw(IRenderer renderer, IShader bodyShader, IShader textureShader, Vector2I window, float progress, Color4 colour, Vector2 shift = default, float gone = 0, float grow = 1, float turn = 0, float shrink = 1)
    {
        if (colour.A <= 0 || window.X <= 0) return;
        if (buffer == null || drawn != progress || drawnGone != gone) rebuild(renderer, bodyShader, window, progress, gone);
        textureShader.Bind();
        renderer.SetBlend(BlendingParameters.Mixture);
        renderer.DrawFrameBuffer(buffer!, turned(placed(window, shift, grow), window, turn, shrink), colour);
        textureShader.Unbind();
    }

    // The finished picture once more, added on top: a kiai beat.
    public void DrawAgain(IRenderer renderer, IShader textureShader, Vector2I window, Color4 colour, Vector2 shift = default, float grow = 1, float turn = 0, float shrink = 1)
    {
        if (buffer == null || colour.A <= 0) return;
        textureShader.Bind();
        renderer.SetBlend(BlendingParameters.Additive);
        renderer.DrawFrameBuffer(buffer, turned(placed(window, shift, grow), window, turn, shrink), colour);
        textureShader.Unbind();
    }

    private void rebuild(IRenderer renderer, IShader bodyShader, Vector2I window, float progress, float gone)
    {
        var mapping = mappingOf(window); int room = bufferHeight(window);
        float radius = osuRadius * mapping.Scale;
        long begin = Stopwatch.GetTimestamp(), card = 0; int calls = 0, corners = 0;
        if (geometry == null || shapedFor != window) { geometry = new BodyGeometry(path, mapping, radius); shapedFor = window; painted = 0; }
        var before = Box; var box = Box = geometry.Update(progress);
        // A very long body in an unchanged area goes on over its painted part. The picture is the same: depth and colour
        // both follow the distance from the centre line, so the order of painting does not matter.
        int from = buffer != null && gone == 0 && drawnGone == 0 && box == before && geometry.Settled >= painted && geometry.Pieces.Count > 5000 ? Math.Max(0, painted - 1) : 0;
        drawn = progress; drawnGone = gone;
        System.Numerics.Vector2? cut = null; int first = from;
        if (gone > 0) (first, cut) = geometry.CutAt(gone);
        double shape = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;

        buffer ??= spare.Count > 0 ? spare.Pop() : renderer.CreateFrameBuffer(renderBufferFormats: [RenderBufferFormat.D16]);
        buffer.Size = new Vector2(window.X, room);
        if (gradient == null)
        {
            gradient = renderer.CreateTexture(SliderBodyShape.GradientSize, 1, true, TextureFilteringMode.Linear, WrapMode.ClampToEdge, WrapMode.ClampToEdge);
            gradient.BypassTextureUploadQueueing = true;
            gradient.SetData(new TextureUpload(Image.LoadPixelData<Rgba32>(colours ?? SliderBodyShape.Gradient(track, border, radius), SliderBodyShape.GradientSize, 1)));
        }
        quads ??= renderer.CreateQuadBatch<TexturedVertex3D>(SliderBodyShape.QuadChunk / 4 * Room, 10);
        fans ??= renderer.CreateLinearBatch<TexturedVertex3D>(SliderBodyShape.FanChunk * Room, 10, PrimitiveTopology.Triangles);

        int width = Math.Min(box.ViewWidth, ViewportLimit), height = Math.Min(box.ViewHeight, ViewportLimit);
        bool driver = DriverSqueezes;
        int partX = driver ? width : Math.Min(width, window.X), partY = driver ? height : Math.Min(height, room);
        buffer.Bind();
        renderer.PushViewport(new RectangleI(0, 0, partX, partY));
        renderer.PushScissor(new RectangleI(0, 0, window.X, room));
        renderer.PushScissorOffset(Vector2I.Zero);
        var projection = Matrix4.CreateOrthographicOffCenter(0, 1, 1, 0, -1, 1);
        var across = SliderBodyShape.ProjectionAxis(box.ScreenX, box.ScreenX + box.Width); var down = SliderBodyShape.ProjectionAxis(box.Top + box.Height, box.ScreenY);
        (projection.M11, projection.M41) = part(across, width, partX, -1); (projection.M22, projection.M42) = part(down, height, partY, 1);
        renderer.PushProjectionMatrix(projection);
        renderer.PushDepthInfo(new DepthInfo(true, true, BufferTestFunction.LessThanOrEqual));
        if (from == 0) renderer.Clear(new ClearInfo(new Color4(0, 0, 0, 0)));
        renderer.SetBlend(BlendingParameters.None);
        bodyShader.Bind();
        gradient.Bind();

        // Only a long path is worth the search for points that paint nothing.
        int waitingQuads = 0, waitingFans = 0;
        PaintedArea? area = geometry.Pieces.Count > 500 ? PaintedArea.Of(across, down, width, height, window.X) : null;
        geometry.Build(area, (vertices, isQuads) =>
        {
            var batch = isQuads ? quads : fans;
            foreach (var v in vertices)
                batch.Add(new TexturedVertex3D { Position = new Vector3(v.Position.X, v.Position.Y, v.Position.Z), Colour = Color4.White, TexturePosition = new Vector2(v.U, 0) });
            corners += vertices.Length;
            // The card is asked once per full buffer. Depth and colour both follow the distance from the centre line, so
            // strips and round joins may go in any order (checked by comparing the pictures).
            if (isQuads ? (waitingQuads += vertices.Length) > SliderBodyShape.QuadChunk * (Room - 1) || Apart : (waitingFans += vertices.Length) > SliderBodyShape.FanChunk * (Room - 1) || Apart) send(isQuads);
        }, first, cut);
        send(true); send(false);
        double all = Stopwatch.GetElapsedTime(begin).TotalMilliseconds, sent = card * 1000.0 / Stopwatch.Frequency;
        if (all > Slowest.Shape + Slowest.Points + Slowest.Card) Slowest = (shape, all - shape - sent, sent, corners, calls);

        void send(bool strips)
        {
            if ((strips ? waitingQuads : waitingFans) == 0) return;
            long at = Stopwatch.GetTimestamp();
            (strips ? quads! : fans!).Draw(); calls++;
            if (strips) waitingQuads = 0; else waitingFans = 0;
            card += Stopwatch.GetTimestamp() - at;
        }
        painted = geometry.Settled;

        bodyShader.Unbind();
        renderer.PopDepthInfo();
        renderer.PopProjectionMatrix();
        renderer.PopScissorOffset();
        renderer.PopScissor();
        renderer.PopViewport();
        buffer.Unbind();
    }

    // The projection for the first `shown` pixels of an area `whole` pixels long. `start`: where the area begins, -1 left or 1 top.
    private static (float, float) part((float Scale, float Shift) axis, int whole, int shown, int start)
    {
        if (whole == shown) return axis;
        double grow = (double)whole / shown;
        return ((float)(axis.Scale * grow), (float)((axis.Shift - (double)start) * grow + start));
    }

    public void Dispose()
    {
        if (buffer != null) spare.Push(buffer);
        buffer = null; drawn = -1; geometry = null;
        gradient?.Dispose(); gradient = null;
    }
}
