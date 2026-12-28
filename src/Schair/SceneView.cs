using System.Diagnostics;
using Ohno.CircleGame.Gameplay;
using Ohno.CircleGame.Rendering;
using Ohno.CircleGame.Skins;
using Ohno.Game.Play;
using Ohno.Game.Skins;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Extensions.Color4Extensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Rendering.Vertices;
using osu.Framework.Graphics.Shaders;
using osu.Framework.Input;
using osu.Framework.Input.Bindings;
using osu.Framework.Input.Events;
using osu.Framework.IO.Stores;
using osu.Framework.Platform;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Rulesets.Scoring;
using osu.Game.Audio;
using osu.Game.Skinning;
using osuTK;
using osuTK.Graphics;
using CoreMap = Ohno.CircleGame.Gameplay.Beatmap;
using Sprite = Ohno.CircleGame.Rendering.Sprite;

namespace Ohno.Ruleset;

// The play scene inside lazer. lazer updates and draws at the same time, so every frame hands frozen copies of the
// sprites to the drawing side. What belongs to drawing alone (painters, DrawnAt) is touched by the draw thread only.
public partial class SceneView(CoreMap map, osu.Game.Beatmaps.BeatmapInfo info, IReadOnlyList<osu.Game.Rulesets.Mods.Mod> mods, Func<double> loudness, Func<osu.Game.Replays.Replay?> watched) : Drawable, IKeyBindingHandler<OhnoAction>
{
    public PlayfieldScene? Scene { get; private set; }

    private readonly Dictionary<BodySprite, SliderBodyPainter> painters = []; // draw thread only
    private static IVertexBatch<TexturedVertex3D>? sparks;                    // draw thread only
    private IShader bodyShader = null!, textureShader = null!, stackShader = null!, sparkShader = null!;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Sprite, MovingTriangles> triangles = [];
    private readonly FramePool pictures = new(); private FramePool.Frame visible = new(0); private Vector2I window, sceneWindow; private int time = int.MinValue;
    public Action<ScoreLedger>? WowEnded; private ScriptedScene? told; // called once the last note of a "wow!" play is done
    private ScriptedScene? script; private KiaiClock? kiai; private LazerSkin? skin;
    public LivePlay? Play { get; private set; } // null with "wow!"
    // How far the scene has got. lazer copies the score at the last note's result, so no result may come before the scene was there.
    public bool Reached(double at) => Scene != null && time != int.MinValue && time >= Math.Floor(at);
    private readonly List<int> presses = []; private int down; // every change since the last frame, so a quick tap is not lost
    private const double sample_ms = 1000.0 / 60; private double sinceSample; // the rules sample the cursor 60 times a second
    private OhnoReplayFrame[]? frames; private int nextFrame; private int fedTo = int.MinValue; private System.Numerics.Vector2 cursorAt; private int shownButtons;
    public Action<int, bool>? KeysHeld; // the keys of every step, and whether it is a step of this moment (after a jump back it is not)
    public Action? ReplayRestarted;
    private int held; // the actions held down, one bit each
    private int storedAt; // time of the last stored replay frame that was fed
    // ms between the steps inside a replay. With 2 all ten recordings of the original come out right, with 4 two lose a spinner
    // count; Relax, which clicks in these steps, is only right in every detail with 4 (tests/replays.sh).
    private int replay_step => has(GameMods.Relax) ? 4 : 2;
    private Bubbles? bubbles; private List<Bubble>? popping; // Bubbles, and those of a "wow!" play
    private CursorView? cursor; private SmokeView? smoke; private readonly Stopwatch wall = Stopwatch.StartNew(); private double lastWall;
    private bool has(GameMods mod) => (map.Mods & mod) != 0;
    private readonly bool wow = mods.Any(m => m is WowMod);
    private readonly osu.Game.Rulesets.Mods.ModTimeRamp? ramp = mods.OfType<osu.Game.Rulesets.Mods.ModTimeRamp>().FirstOrDefault();
    private readonly OhnoNoScope? noScope = mods.OfType<OhnoNoScope>().FirstOrDefault();
    private readonly OhnoBloom? bloom = mods.OfType<OhnoBloom>().FirstOrDefault();
    private readonly OhnoBarrelRoll? wheel = mods.OfType<OhnoBarrelRoll>().FirstOrDefault();
    private double bloomed = 1; private bool showFirst = true;
    private readonly OneKeyMod? oneKey = mods.OfType<OneKeyMod>().FirstOrDefault();
    private Flashlight lightOf(Ohno.CircleGame.Skins.ISkin skin, float width)
    {
        var set = mods.OfType<OhnoFlashlight>().FirstOrDefault() ?? new OhnoFlashlight();
        return new(skin, width) { Delay = (float)set.FollowDelay.Value, Size = set.SizeMultiplier.Value, ByCombo = set.ComboBasedSize.Value };
    }
    private readonly OhnoAdaptiveSpeed? adaptive = mods.OfType<OhnoAdaptiveSpeed>().FirstOrDefault();
    private double rate => ramp?.SpeedChange.Value ?? adaptive?.SpeedChange.Value ?? map.ClockRate;
    private OhnoAction? lastKey; // the last press that Alternate or Single Tap accepted
    private double refusedAt = double.NegativeInfinity, seen = 1; // when they last refused one; the cursor's alpha with No Scope // song ms per real ms
    private Flashlight? light; private OhnoReplayFrame[]? guide, shown; // guide: where Autopilot puts the cursor; shown: a cursor dance's drawn way
    private readonly List<LazerSkin> skins = []; // old ones may still be on their way to the screen, so they stay until the end
    private Bindable<Live<SkinInfo>> current = null!; private Bindable<bool> lighting = null!, mapPictures = null!, mapColours = null!, mapSounds = null!; private Bindable<float> cursorSize = null!;
    private LazerSounds? sounds;

    [Resolved(CanBeNull = true)] private OhnoConfig? settings { get; set; }
    private readonly Bindable<RenderingMethod> method = new();
    private readonly Bindable<bool> snakingIn = new(true), snakingOut = new(), animations = new(true), ripples = new();
    private readonly Bindable<Ohno.Game.Play.TrailStyle> trail = new(); private readonly Bindable<float> trailLength = new(1);
    private readonly Bindable<Colour4> cursorColour = new(Colour4.White), trailColour = new(Colour4.White);
    private readonly Bindable<Ohno.Game.Play.RainbowStyle> rainbow = new(); private readonly Bindable<float> rainbowSpeed = new(1);
    private readonly Bindable<bool> randomPictures = new(), randomSounds = new(); private readonly Bindable<string> seed = new("");
    private readonly int chance = Random.Shared.Next(); // the seed of this play when none is typed
    private string typed = ""; private double typedAt; // a seed counts once nothing was typed for a moment, so that not every letter makes a new look
    private Motion? swirling; // the mods that move or resize notes
    [Resolved] private GameHost host { get; set; } = null!;
    [Resolved] private SkinManager manager { get; set; } = null!;
    [Resolved] private AudioManager audio { get; set; } = null!;
    [Resolved(CanBeNull = true)] private ISamplePlaybackDisabler? quiet { get; set; } // lazer: paused, or time jumps
    [Resolved] private IRenderer graphics { get; set; } = null!;
    [Resolved(CanBeNull = true)] private ScoreProcessor? score { get; set; }
    [Resolved(CanBeNull = true)] private HealthProcessor? health { get; set; }

    // For checks: start, progress and drawing area of the bodies painted last. Replaced as a whole.
    public volatile IReadOnlyList<(int Start, float Progress, BodyBox Box)> Painted = [];
    // The song time of that picture, and the longest time one picture took (ms, draw thread, without the graphics card).
    public double PaintedAt = double.NegativeInfinity, Longest;
    public readonly System.Collections.Concurrent.ConcurrentQueue<(int Time, double Bodies, double All, double Warm)> Slow = new(); // pictures over 12 ms

    private ShaderManager? own;

    [BackgroundDependencyLoader]
    private void load(ShaderManager shaders, OsuConfigManager config)
    {
        ScoreModes.Follow(config); counted = 1; Interlocked.Increment(ref Housekeeper.Playing);
        settings?.BindWith(OhnoSetting.RenderingMethod, method);
        settings?.BindWith(OhnoSetting.SnakingInSliders, snakingIn); settings?.BindWith(OhnoSetting.SnakingOutSliders, snakingOut); settings?.BindWith(OhnoSetting.HitAnimations, animations);
        settings?.BindWith(OhnoSetting.CursorTrail, trail); settings?.BindWith(OhnoSetting.CursorTrailLength, trailLength); settings?.BindWith(OhnoSetting.CursorRipples, ripples);
        settings?.BindWith(OhnoSetting.CursorColour, cursorColour); settings?.BindWith(OhnoSetting.CursorTrailColour, trailColour);
        settings?.BindWith(OhnoSetting.CursorRainbow, rainbow); settings?.BindWith(OhnoSetting.CursorRainbowSpeed, rainbowSpeed);
        settings?.BindWith(OhnoSetting.RandomizeTexture, randomPictures); settings?.BindWith(OhnoSetting.RandomizeSound, randomSounds); settings?.BindWith(OhnoSetting.RandomSeed, seed);
        typed = seed.Value; seed.BindValueChanged(_ => typedAt = wall.Elapsed.TotalMilliseconds);
        showFirst = config.Get<bool>(OsuSetting.IncreaseFirstObjectVisibility);
        lighting = config.GetBindable<bool>(OsuSetting.HitLighting);
        mapPictures = config.GetBindable<bool>(OsuSetting.BeatmapSkins); mapColours = config.GetBindable<bool>(OsuSetting.BeatmapColours);
        mapSounds = config.GetBindable<bool>(OsuSetting.BeatmapHitsounds);
        cursorSize = config.GetBindable<float>(OsuSetting.GameplayCursorSize);
        if (!wow)
        {
            var timed = new TimedNote(new StableWindows(map));
            // A jump in a replay plays everything before it at once: those marks are old.
            Play = new LivePlay(map) { Clicked = (at, error, result) => { if (score != null && Math.Abs(Time.Current - at) < 500) HitErrors.Mark(score, timed, error, result); } };
        }
        textureShader = shaders.Load(VertexShaderDescriptor.TEXTURE_2, FragmentShaderDescriptor.TEXTURE);
        // lazer's shader store does not know this DLL, and ours need the framework's own files too (version line, projection).
        var files = new ResourceStore<byte[]>(new NamespacedResourceStore<byte[]>(new Embedded(), "Shaders"));
        files.AddStore(new NamespacedResourceStore<byte[]>(new DllResourceStore(typeof(osu.Framework.Game).Assembly), "Resources/Shaders"));
        own = new ShaderManager(graphics, files);
        bodyShader = own.Load("SliderBody", "SliderBody");
        stackShader = own.Load(VertexShaderDescriptor.TEXTURE_2, "Stack");
        sparkShader = own.Load("Spark", "Spark");
        current = manager.CurrentSkinInfo.GetBoundCopy();
        measure(); build(); // the pictures are read here, off the update thread
    }

    private void measure() { if (host.Window != null) window = new Vector2I(host.Window.ClientSize.Width, host.Window.ClientSize.Height); }

    // Everything that a look depends on. Compared every frame, so a change made on the loading screen counts as well.
    private readonly record struct Options(Live<SkinInfo> Skin, Guid Id, bool Lighting, bool Pictures, bool Colours, bool Sounds, float CursorSize, (bool SnakeIn, bool SnakeOut, bool Hits) Motion, (int? Pictures, int? Sounds) Random)
    {
        public bool Equals(Options o) => (Id, Lighting, Pictures, Colours, Sounds, CursorSize, Motion, Random) == (o.Id, o.Lighting, o.Pictures, o.Colours, o.Sounds, o.CursorSize, o.Motion, o.Random);
        public override int GetHashCode() => Id.GetHashCode();
    }
    private Options wanted => new(current.Value, current.Value.ID, lighting.Value, mapPictures.Value, mapColours.Value, mapSounds.Value, cursorSize.Value, (snakingIn.Value, snakingOut.Value, animations.Value),
        (randomPictures.Value ? Shuffle.Seed(typed, chance) : null, randomSounds.Value ? Shuffle.Seed(typed, chance) : null));
    private Options? built;

    private sealed class Look
    {
        public Options Options; public required LazerSkin Skin; public LazerSounds? Sounds; public CursorView? Cursor; public SmokeView? Smoke;
        public PlayfieldScene Scene = null!; public Motion? Swirling; public Bubbles? Bubbles; public Flashlight? Light; public ScriptedScene? Script;
        public int Told, ShownAt = int.MinValue;
    }
    private Task<Look>? coming; private CancellationTokenSource? stop; private Options changing;

    private Look dress(Options o, Vector2I size)
    {
        var skin = new LazerSkin(graphics, manager, o.Skin, info, o.Pictures, size.Y, o.Random.Pictures);
        var look = new Look { Options = o, Skin = skin, Cursor = wow ? null : new CursorView(skin, o.CursorSize, false), Smoke = wow ? null : new SmokeView(skin) };
        if (map.CircleSounds != null)
            try { look.Sounds = new LazerSounds(loudness, map, info, manager, o.Skin, audio, skin.Settings.LayeredHitSounds, o.Sounds, o.Random.Sounds); }
            catch (Exception e) { osu.Framework.Logging.Logger.Log("schair plays without hit sounds: " + e.Message); }
        return look;
    }

    /// <summary>The map's beats as lazer reads them: Synesthesia colours the notes by them.</summary>
    public osu.Game.Beatmaps.ControlPoints.ControlPointInfo? Timing;
    public PlayScreenLook? Around; // what lazer's own displays around the scene wear
    [Resolved(CanBeNull = true)] private ISkinSource? skinsAround { get; set; }
    private static readonly osu.Game.Graphics.OsuColour palette = new();
    private Rgb byRhythm(int start)
    {
        if (Timing == null) return new(255, 255, 255);
        var c = osu.Game.Screens.Edit.BindableBeatDivisor.GetColourFor(Timing.GetClosestBeatDivisor(start), palette);
        return new((byte)Math.Round(c.R * 255), (byte)Math.Round(c.G * 255), (byte)Math.Round(c.B * 255));
    }

    private void stage(Look look, Vector2I size)
    {
        look.Scene = new PlayfieldScene(map, look.Skin, new SceneOptions(HitLighting: look.Options.Lighting, MapColours: look.Options.Colours,
            Snaking: look.Options.Motion.SnakeIn, SnakingOut: look.Options.Motion.SnakeOut, HitAnimations: look.Options.Motion.Hits, ApproachCircles: !mods.Any(m => m is SizeMod or OhnoSpinIn or OhnoTargetPractice or OhnoDepth { ShowApproachCircles.Value: false }), Judgements: !mods.Any(m => m is OhnoBubbles), FollowPoints: !mods.Any(m => m is OhnoDepth or OhnoMagnetised or OhnoRepel),
            OnlyRings: mods.Any(m => m is OhnoHidden { OnlyFadeApproachCircles.Value: true }), FreezeFrame: mods.Any(m => m is OhnoFreezeFrame), NoteColour: mods.Any(m => m is OhnoSynesthesia) ? byRhythm : null), size.X * 480f / size.Y);
        look.Swirling = Motion.For(mods, look.Scene, map, showFirst);
        look.Light = has(GameMods.Flashlight) && !wow ? lightOf(look.Skin, size.X * 480f / size.Y) : null;
        look.Bubbles = mods.Any(m => m is OhnoBubbles) ? new(graphics, look.Scene) : null;
        if (wow) look.Script = new ScriptedScene(map, look.Scene, true, look.Sounds?.Hits, (perfect ??= Perfect.Of(map))?.Scoring);
    }

    // What "wow!" needs of stable's scoring, worked out once: how the map scores.
    private sealed record Perfect(ScoreConfiguration Scoring, int Notes)
    {
        public static Perfect? Of(CoreMap map)
        {
            try { var s = new PlaySession(map); return new(s.Ledger.Configuration, s.Objects.Count); }
            catch (InvalidDataException) { return null; } // no notes
        }
    }
    private Perfect? perfect;

    private void wear(Look look)
    {
        pictures.Clear();
        built = look.Options; skin = look.Skin; if (!skins.Contains(skin)) skins.Add(skin);
        cursor = look.Cursor; smoke = look.Smoke; sounds = look.Sounds; Scene = look.Scene; swirling = look.Swirling; bubbles = look.Bubbles; popping = bubbles != null && wow ? Bubbles.Perfect(look.Scene) : null; light = look.Light; script = look.Script;
        var o = look.Options;
        // The first look is there before lazer loads its displays. Later ones have to be told: one of the skins calls, and everything on the screen looks again.
        if (Around?.Wear(graphics, audio, look.Skin, look.Sounds, (o.Id, o.Pictures, o.Random)) == true)
            Schedule(() => { foreach (var s in skinsAround?.AllSources.OfType<PlayScreenSkin>().ToArray() ?? []) if (s.Refresh()) break; });
    }

    // The scene only runs forward, so going back or another window shape starts a new one.
    private void build()
    {
        if (window.Y <= 0) return;
        var clock = Stopwatch.StartNew(); string why = Scene == null ? "first" : sceneWindow != window ? $"window {sceneWindow} -> {window}" : built != wanted ? "options" : "going back";
        drop();
        var o = wanted; Look look;
        if (built == o) look = new Look { Options = o, Skin = skin!, Sounds = sounds, Cursor = cursor };
        else { sounds?.Dispose(); sounds = null; look = dress(o, window); }
        stage(look, window); wear(look);
        if (!wow) { Play!.Start(Scene!, keep: frames == null, sounds); if (frames != null) { nextFrame = 0; fedTo = int.MinValue; ReplayRestarted?.Invoke(); } }
        kiai = new KiaiClock(map); sceneWindow = window; time = int.MinValue;
        long took = clock.ElapsedMilliseconds;
        // During a play lazer asks .NET to put off full clean-ups. What a heavy map leaves behind from loading, and every old scene,
        // would stay for the whole play. The picture stands still here anyway; light maps do not need it.
        if (took > 500) GC.Collect(2, why == "first" ? GCCollectionMode.Aggressive : GCCollectionMode.Forced, true, true);
        osu.Framework.Logging.Logger.Log($"schair: scene built in {took} ms ({why}), cleaned up in {clock.ElapsedMilliseconds - took} ms");
    }

    // Another skin in the middle of a play: the new look is made in the background and led up to the present, while the old one
    // plays on. Only the exchange happens here. The rules do not run again.
    private void follow()
    {
        if (coming is { IsCompleted: true } done)
        {
            coming = null; stop = null;
            if (done.IsCompletedSuccessfully)
            {
                var look = done.Result; var old = sounds;
                if (!wow) Play!.Change(look.Scene, look.Told, look.ShownAt, look.Sounds);
                wear(look); old?.Dispose();
            }
            else { built = changing; osu.Framework.Logging.Logger.Log("schair keeps the old skin: " + done.Exception?.GetBaseException()); }
        }
        if (coming != null || wanted is var o && o == built) return;
        changing = o; stop = new(); var token = stop.Token; var size = sceneWindow; var told = Play?.Told;
        coming = Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var look = dress(o, size); long dressed = clock.ElapsedMilliseconds;
            try
            {
                if (look.Sounds != null) look.Sounds.Hits.Muted = true;
                stage(look, size); long staged = clock.ElapsedMilliseconds;
                if (told != null) look.Told = told.TellTo(look.Scene, 0, ref look.ShownAt, token);
                else for (int t = Math.Min(0, Volatile.Read(ref time)); t < Volatile.Read(ref time) && !token.IsCancellationRequested; t += 16) look.Script!.AdvanceTo(t);
                Around?.Prepare(graphics, look.Skin, token);
                osu.Framework.Logging.Logger.Log($"schair: new skin ready after {clock.ElapsedMilliseconds} ms, {dressed} of them for its files, {staged - dressed} for the notes");
                return look;
            }
            catch { throwAway(look); throw; }
        });
    }

    private void throwAway(Look look) { look.Sounds?.Dispose(); graphics.ScheduleDisposal(s => s.Dispose(), look.Skin); }

    private void drop()
    {
        stop?.Cancel(); stop = null;
        coming?.ContinueWith(t => { if (t.IsCompletedSuccessfully) throwAway(t.Result); else _ = t.Exception; }, TaskScheduler.Default);
        coming = null;
    }

    protected override void Update()
    {
        base.Update();
        if (left()) return;
        measure();
        int now = (int)Math.Clamp(Math.Floor(Time.Current), -1e9, 1e9);
        bool still = quiet?.SamplePlaybackDisabled.Value == true;
        double real = wall.Elapsed.TotalMilliseconds;
        if (typed != seed.Value && real - typedAt > 600) typed = seed.Value;
        if (frames == null && time != int.MinValue && strange(now, real)) { sounds?.Begin(time, true); return; }
        if (real - lastUpdate > 500 && time != int.MinValue) osu.Framework.Logging.Logger.Log($"schair: no picture for {real - lastUpdate:0} ms, song time {time} -> {now}");
        lastUpdate = real;
        if (now < time && (Time.Elapsed < 0 || frames == null && !wow)) { sounds?.Begin(now, true); return; } // while going back the last picture stays; building anew every frame would be slow
        bool first = time == int.MinValue && (built is not { } b || b != wanted); // changed on the loading screen: right from the first picture on
        if (now < time || window != sceneWindow || Scene == null || first) build(); else follow();
        if (Scene == null) return;
        sounds?.Begin(now, still);
        if (wow) { script!.AdvanceTo(now); if (script.Ledger is { } l) (score as OhnoScoreProcessor)?.Follow(l, perfect!.Notes + script.Points, perfect.Notes); if (script.Over && told != script && script.Ledger is { } all) { told = script; WowEnded?.Invoke(all); } } else { play(now); Scene.Advance(now); }
        sounds?.End();
        kiai!.Update(now);
        if (kiai.On && kiai.NewBeat) Scene.Flash(now, kiai.BeatLength, 100 * rate);
        time = now;
        var mapping = new WindowMapping(sceneWindow.X, sceneWindow.Y); float zoom = Scene.CircleScale * mapping.Scale;
        var copies = pictures.Next();
        if (swirling != null) swirling.Drift = Play?.Session?.Drift;
        foreach (var s in Scene.Visible)
        {
            if (swirling == null) { if (!outside(s, mapping, zoom, default, 1)) copies.Copy(s, now); continue; }
            var copy = copies.Copy(s, now); float grow = swirling.Apply(s, copy, now);
            if (outside(s, mapping, zoom, copy.Shift, grow)) copies.TakeBack();
        }
        if (bubbles != null && (popping ?? Play?.Bubbles) is { } popped)
        {
            var sprites = pointer; sprites.Clear();
            bubbles.Draw(sprites, copies.Fresh, popped, now);
            foreach (var s in sprites) copies.Copy(s, now);
        }
        if (cursor != null) drawCursor(copies, mapping);
        pictures.Show(visible = copies);
        Invalidate(Invalidation.DrawNode);
    }

    // Once the play's screen is left the song jumps back to its preview. The last picture stays while it fades out:
    // a heavy map took seconds and hundreds of MB to build a scene nobody saw.
    private bool left()
    {
        if (quiet is not osu.Game.Screens.Play.Player player || !player.IsLoaded || osu.Framework.Screens.ScreenExtensions.IsCurrentScreen(player)) return false;
        if (Scene == null) return false;
        if (Interlocked.Exchange(ref counted, 0) == 1) Interlocked.Decrement(ref Housekeeper.Playing);
        return true;
    }

    // lazer's sound library now and then gives a time that is seconds off. In a play such a time only counts when it stays:
    // the rules cannot take back what they judged, and a time too far ahead would leave the picture frozen until the song is there.
    private double lastUpdate, strangeSince = -1;
    private bool strange(int now, double real)
    {
        bool back = now < time - 500;
        if (!back && now - time <= (real - lastUpdate) * rate + 500) { strangeSince = -1; return false; }
        if (strangeSince < 0) strangeSince = real;
        if (real - strangeSince < 150) return true;
        strangeSince = -1;
        osu.Framework.Logging.Logger.Log($"schair: song time jumped {time} -> {now}");
        if (back) { Play?.Forget(now); build(); }
        return false;
    }

    private void play(int now)
    {
        if (frames == null && watched() is { } replay)
        {
            var all = replay.Frames.OfType<OhnoReplayFrame>().OrderBy(f => f.Time).ThenBy(f => f.Order).ToArray();
            frames = all.Where(f => !f.DrawnOnly).ToArray();
            if (all.Any(f => f.DrawnOnly || f.Drawn != null)) shown = all;
            if (Play!.Fed) build(); // nothing the player did before counts
        }
        if (frames != null) watch(now); else live(now);
        if (Play!.Session is not { } session) return;
        (score as OhnoScoreProcessor)?.Follow(session); (health as OhnoHealthProcessor)?.Follow(session);
    }

    private int tapped; // buttons that went down since the last picture
    private int show(int now) { tapped |= now & ~shownButtons & 3; return shownButtons = now; }

    private void live(int now)
    {
        var mouse = GetContainingInputManager()?.CurrentState.Mouse.Position ?? Vector2.Zero;
        cursorAt = new WindowMapping(window.X, window.Y).ToField(new(mouse.X, mouse.Y)); if (wheel != null) cursorAt = wheel.Back(cursorAt, now);
        if (has(GameMods.Autopilot) && Play!.Session is { } session)
            cursorAt = along(guide ??= AutoPlay.Frames(new PlaySession(map)).Select(f => new OhnoReplayFrame(f.Time, f.Cursor, f.Keys)).ToArray(), now);
        double elapsed = Math.Max(0, Time.Elapsed) / rate; // real time, as the original's own frames
        sinceSample += elapsed; bool sample = sinceSample >= sample_ms; if (sample) sinceSample %= sample_ms;
        if (presses.Count == 0) Play!.Feed(now, cursorAt, down, sample, elapsed);
        for (int i = 0; i < presses.Count; i++) { show(presses[i]); Play!.Feed(now, cursorAt, down = presses[i], sample && i == 0, i == 0 ? elapsed : 0); KeysHeld?.Invoke(down, true); }
        presses.Clear(); show(down);
    }

    // A replay: every stored frame at its own time, and in between only what moves by itself, the same way as ReplayRun. The
    // steps in between are fixed and not lazer's frames: a spinner's count depends on them, so with lazer's frame rate
    // the same replay would not always give the same score.
    private void watch(int now)
    {
        for (; nextFrame < frames!.Length && frames[nextFrame].Time <= now; nextFrame++)
        {
            var f = frames[nextFrame]; int at = (int)f.Time;
            if (f.Exact is { } s) { Play!.Feed(at, cursorAt = s.Cursor, show(s.Buttons), s.Sample, s.Elapsed); KeysHeld?.Invoke(shownButtons, now - at < 100); fedTo = storedAt = at; continue; }
            between(at);
            Play!.Feed(at, cursorAt = f.Position, show(buttons(f.Keys)), true, nextFrame == 0 ? 0 : at - storedAt); KeysHeld?.Invoke(shownButtons, now - at < 100); fedTo = storedAt = at;
        }
        if (nextFrame == 0) return;
        between(now + 1);
        if (nextFrame < frames.Length) cursorAt = onTheWay(now);
    }

    private void between(int end)
    {
        if (nextFrame == 0) return;
        bool over = nextFrame == frames!.Length;
        if (!over && frames[nextFrame].Exact != null) return; // every step of the play is stored
        if (!over && frames[nextFrame].Time - storedAt >= 500) return; // the game stood still there
        for (int t = fedTo + replay_step; t < end; t += replay_step)
        {
            Play!.Feed(t, over ? cursorAt : onTheWay(t), over ? 0 : shownButtons, false, replay_step, inputStep: false); fedTo = t;
        }
    }

    private System.Numerics.Vector2 onTheWay(int t)
    {
        var a = frames![nextFrame - 1]; var b = frames[nextFrame];
        return System.Numerics.Vector2.Lerp(a.Position, b.Position, (t - (int)a.Time) / (float)Math.Max(1, (int)b.Time - (int)a.Time));
    }

    private static System.Numerics.Vector2 along(OhnoReplayFrame[] way, double now)
    {
        int low = 0, high = way.Length;
        while (low < high) { int mid = (low + high) / 2; if (way[mid].Time > now) high = mid; else low = mid + 1; }
        var a = way[Math.Max(0, low - 1)]; var b = way[Math.Min(low, way.Length - 1)];
        return System.Numerics.Vector2.Lerp(a.Shown, b.Shown, b.Time > a.Time ? (float)Math.Clamp((now - a.Time) / (b.Time - a.Time), 0, 1) : 0);
    }

    private static int buttons(int keys) => ((keys & 5) != 0 ? 1 : 0) | ((keys & 10) != 0 ? 2 : 0) | keys & 28;

    public bool OnPressed(KeyBindingPressEvent<OhnoAction> e) { change(e.Action, true); return false; }
    public void OnReleased(KeyBindingReleaseEvent<OhnoAction> e) => change(e.Action, false);
    private void change(OhnoAction action, bool pressed)
    {
        int bit = 1 << (int)action; var side = action is OhnoAction.Left or OhnoAction.LeftMouse ? OhnoAction.Left : OhnoAction.Right;
        if (pressed && action != OhnoAction.Smoke && oneKey != null && shown == null && Play?.Session is { } play)
        {
            if (free(play)) lastKey = null;
            else if (lastKey is { } last && !oneKey.Allows(side, last)) { refusedAt = wall.Elapsed.TotalMilliseconds; return; }
            else lastKey = side;
        }
        held = pressed ? held | bit : held & ~bit;
        presses.Add(((held & 1) != 0 ? 5 : 0) | ((held & 2) != 0 ? 10 : 0) | ((held & 4) != 0 ? 1 : 0) | ((held & 8) != 0 ? 2 : 0) | held & 16);
    }

    // Before the first note and from a break's start to the next note every key is accepted.
    private bool free(PlaySession play)
    {
        if (time < play.Objects[0].Start - play.Window50) return true;
        foreach (var b in map.HealthSource?.Breaks ?? [])
            if (time >= b.Start && time < (play.Objects.FirstOrDefault(o => o.Start >= b.End)?.Start ?? b.End) - play.Window50) return true;
        return false;
    }

    private static Rgb rgb(Colour4 c) => new((byte)Math.Round(c.R * 255), (byte)Math.Round(c.G * 255), (byte)Math.Round(c.B * 255));

    private readonly List<Sprite> pointer = []; // kept, so that a picture makes no garbage here
    private void drawCursor(FramePool.Frame to, WindowMapping mapping)
    {
        double at = wall.Elapsed.TotalMilliseconds; var sprites = pointer; sprites.Clear();
        var spot = shown != null ? along(shown, time) : cursorAt; if (wheel != null) spot = wheel.Turned(spot, time);
        var place = mapping.ToWindow(spot) * (480f / sceneWindow.Y);
        bool free(PlaySession p) => time <= p.Objects[0].Start - p.Preempt || time > p.LastEnd + p.Window50 || map.HealthSource?.Breaks.Any(b => b.Start <= time && time <= b.End) == true;
        if (light != null && Play?.Session is { } play)
        {
            light.Update(at - lastWall, place, play.Ledger.CurrentCombo, free(play), play.Current?.Slider is { Tracking: true });
            light.Draw(sprites);
        }
        // Read anew for every picture, so a colour can be picked while it is watched.
        cursor!.Trail = trail.Value; cursor.TrailLength = trailLength.Value; cursor.Ripples = ripples.Value;
        cursor.Tint = rgb(cursorColour.Value); cursor.TrailTint = rgb(trailColour.Value);
        cursor.Rainbow = rainbow.Value; cursor.RainbowSpeed = rainbowSpeed.Value;
        cursor.Refused = Math.Pow(1 - Math.Clamp((at - refusedAt) / 1000, 0, 1), 5); // a refused key colours the cursor, fading over a second
        smoke?.Draw(sprites, to.Fresh, at, place, (shownButtons & 16) != 0, 480f / sceneWindow.Y);
        int before = sprites.Count; cursor.Fresh = to.Fresh; cursor.Taps = tapped; tapped = 0;
        cursor.Draw(sprites, at, at - lastWall, place, (shownButtons & 3) != 0, shownButtons & 3);
        if (noScope != null)
        {
            bool spinning = Scene.Objects.Any(o => o.Kind == SceneKind.Spinner && time >= o.Start - 100 && time <= o.End);
            seen += ((spinning ? 1 : noScope.Wanted) - seen) * Math.Clamp((at - lastWall) / 100, 0, 1);
        }
        if (bloom != null)
        {
            double wanted = Play?.Session is { } s && !free(s) ? Math.Clamp(bloom.MaxCursorSize.Value * s.Ledger.CurrentCombo / (double)bloom.MaxSizeComboCount.Value, 1, bloom.MaxCursorSize.Value) : 1;
            bloomed += (wanted - bloomed) * Math.Clamp((at - lastWall) / 100, 0, 1);
        }
        lastWall = at;
        for (int i = 0; i < sprites.Count; i++) { var s = to.Copy(sprites[i], (int)at); if (i >= before && noScope != null) s.Alpha *= (float)seen; if (i >= before) s.Scale *= (float)bloomed; }
        cursor.Fresh = null; sprites.Clear();
    }

    // A slider of a million pixels has tens of thousands of ticks, nearly all far away from the window. Only plain pictures are
    // left out, with their whole width and height as margin; a place that is not a number counts as inside.
    private bool outside(Sprite s, WindowMapping mapping, float zoom, System.Numerics.Vector2 shift, float grow)
    {
        if (s.Field != SpriteField.Playfield || s.Clip != null || s.Fallen != 1) return false;
        float size;
        if (s is NumberSprite n) size = n.Width + n.Height;
        else if (s.GetType() == typeof(Sprite)) { if (s.Frames.Count == 0) return false; size = 0; foreach (var f in s.Frames) size = Math.Max(size, f.Width + f.Height); }
        else return false;
        float reach = (size + Math.Abs(s.OriginShift.X) + Math.Abs(s.OriginShift.Y)) * Math.Max(s.Scale, 0) * grow * zoom + 2;
        var at = mapping.ToWindow(s.Position) + shift * mapping.Scale;
        return at.X < -reach || at.Y < -reach || at.X > sceneWindow.X + reach || at.Y > sceneWindow.Y + reach;
    }

    protected override DrawNode CreateDrawNode() => new Node(this);

    private int counted;
    protected override void Dispose(bool isDisposing)
    {
        base.Dispose(isDisposing);
        if (Interlocked.Exchange(ref counted, 0) == 1) Interlocked.Decrement(ref Housekeeper.Playing);
        drop(); sounds?.Dispose(); sounds = null; Around?.Dispose();
        // The draw thread may still be using them.
        graphics?.ScheduleDisposal(v =>
        {
            foreach (var p in v.painters.Values) p.Dispose();
            v.painters.Clear();
            foreach (var s in v.skins) s.Dispose();
            v.own?.Dispose();
        }, this);
    }

    private sealed class Node(SceneView source) : DrawNode(source)
    {
        private Vector2I window; private int time; private FramePool.Frame? taken; private IReadOnlyList<Sprite> visible = [];
        private bool editor; private WindowMapping map; private float screenScale, fade, circleScale; private LazerSkin? skin;
        private List<(int, float, BodyBox)> report = [];
        private static readonly BlendingParameters raise = new()
        {
            Source = BlendingType.One, Destination = BlendingType.One, RGBEquation = BlendingEquation.Max,
            SourceAlpha = BlendingType.One, DestinationAlpha = BlendingType.OneMinusSrcAlpha, AlphaEquation = BlendingEquation.Add,
        };
        private static readonly BlendingParameters lower = raise with { RGBEquation = BlendingEquation.Min };
        private readonly HashSet<BodySprite> alive = []; // kept, so that a picture makes no garbage here
        private long bodyTicks;
        private int pile = 1; // how many equal pictures the next one stands for

        public override void ApplyState()
        {
            base.ApplyState();
            editor = source.method.Value == RenderingMethod.Editor; window = source.sceneWindow; time = source.time; source.pictures.Exchange(ref taken, source.visible); visible = taken!.Sprites; skin = source.skin; circleScale = source.Scene?.CircleScale ?? 1;
        }

        protected override void Draw(IRenderer renderer)
        {
            base.Draw(renderer);
            if (window.X <= 0) return;
            long begin = Stopwatch.GetTimestamp();
            map = new WindowMapping(window.X, window.Y); screenScale = window.Y / 480f; fade = 1; report = source.painters.Count == 0 && report.Count == 0 ? report : [];
            if (source.painters.Count > 0) // give back the buffers of bodies that are over
            {
                alive.Clear();
                foreach (var s in visible) if (s is BodySprite b) alive.Add((BodySprite)b.Original!);
                foreach (var (key, painter) in source.painters) if (!alive.Contains(key)) { painter.Dispose(); source.painters.Remove(key); }
                alive.Clear();
            }
            bodyTicks = 0;
            drawAll(renderer, visible);
            source.textureShader.Unbind();
            long drawn = Stopwatch.GetTimestamp();
            skin?.Warm(1.5);
            source.Painted = report;
            double took = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            source.Longest = Math.Max(source.Longest, took);
            if (took > 12 && source.Slow.Count < 5000) source.Slow.Enqueue((time, bodyTicks * 1000.0 / Stopwatch.Frequency, took, Stopwatch.GetElapsedTime(drawn).TotalMilliseconds));
            Volatile.Write(ref source.PaintedAt, time);
        }

        // Maps with hundreds of spinners on one moment put hundreds of equal window-sized pictures on each other, too much
        // for a graphics card. Such a pile is drawn in one go with the colours that it would end up with: light adds up
        // exactly, and a picture that covers changes nothing any more after 170 layers with 8 bits per colour.
        private const int LightPile = 8, Pile = 170, SingleRounds = 24;

        private void drawAll(IRenderer renderer, IReadOnlyList<Sprite> all)
        {
            for (int i = 0; i < all.Count;)
            {
                int count = 1;
                // Only additive pictures next to each other: their order does not matter, so equal ones go together.
                while (all[i].Additive && i + count < all.Count && all[i + count].Additive) count++;
                if (count >= LightPile) { drawLights(renderer, all, i, count); i += count; continue; }
                count = 1;
                while (i + count < all.Count && same(all[i + count - 1], all[i + count])) count++;
                if (count >= Pile) { drawPile(renderer, all, i, count, 1); i += count; continue; }
                if (count > 4) { while (count-- > 0) draw(renderer, all[i++]); continue; }
                // Two to four pictures that take turns: piles below, the top rounds one by one.
                int turn = 2, rounds = 0;
                for (; turn <= 4; turn++)
                {
                    int length = turn;
                    while (i + length < all.Count && same(all[i + length - turn], all[i + length])) length++;
                    if ((rounds = length / turn) >= Pile + SingleRounds) break;
                }
                if (turn > 4) { draw(renderer, all[i++]); continue; }
                for (int n = 0; n < turn; n++) drawPile(renderer, all, i + n, rounds - SingleRounds, turn);
                for (i += (rounds - SingleRounds) * turn, rounds = SingleRounds * turn; rounds > 0; rounds--) draw(renderer, all[i++]);
            }
        }

        private readonly List<Sprite> lights = [];

        private void drawLights(IRenderer renderer, IReadOnlyList<Sprite> all, int first, int count)
        {
            SkinTexture? spark = null;
            for (int i = first; i < first + count; i++)
            {
                if (all[i] is not ParticleSprite p) { lights.Add(all[i]); continue; }
                if (p.Frames[0].Handle is not SkinTexture t) continue;
                if (t != spark) { if (spark != null) endSparks(); beginSparks(renderer, spark = t); }
                addSparks(p);
            }
            if (spark != null) endSparks();
            for (int i = 0; i < lights.Count; i += count)
            {
                count = 1;
                for (int k = i + 1; k < lights.Count; k++) if (same(lights[i], lights[k])) { (lights[i + count], lights[k]) = (lights[k], lights[i + count]); count++; }
                if (count >= LightPile) drawPile(renderer, lights, i, count, 1);
                else for (int k = 0; k < count; k++) draw(renderer, lights[i + k]);
            }
            lights.Clear();
        }

        private void drawPile(IRenderer renderer, IReadOnlyList<Sprite> all, int first, int count, int step)
        {
            pile = count;
            draw(renderer, all[first]);
            pile = 1;
            for (int i = 1; i < count; i++) all[first + i * step].Original!.DrawnAt = all[first].Original!.DrawnAt;
        }

        private bool same(Sprite a, Sprite b)
        {
            if (a.Alpha != b.Alpha || a.Position != b.Position || a.Scale != b.Scale || a.Rotation != b.Rotation || a.Additive != b.Additive || a.Colour != b.Colour || a.Field != b.Field || a.Origin != b.Origin || a.OriginShift != b.OriginShift) return false;
            if (a.Original!.DrawnAt != b.Original!.DrawnAt || a.Still != b.Still || a.Clip != b.Clip || a.FlipX != b.FlipX || a.FlipY != b.FlipY || a.Fallen != b.Fallen || a.FallTurn != b.FallTurn || a.Stretch != b.Stretch || a.CutTop != b.CutTop || a.CutHeight != b.CutHeight || a.CutWidth != b.CutWidth) return false;
            if (a is NumberSprite x && b is NumberSprite y) return x.Width == y.Width && x.Height == y.Height && x.Offsets.AsSpan().SequenceEqual(y.Offsets) && x.Frames.SequenceEqual(y.Frames);
            return a.GetType() == typeof(Sprite) && b.GetType() == typeof(Sprite) && ReferenceEquals(a.Shown, b.Shown);
        }

        private void draw(IRenderer renderer, Sprite s)
        {
            switch (s)
            {
                case BodySprite body: drawBody(renderer, body); break;
                case BodyFlash beat:
                    source.textureShader.Unbind();
                    if (source.painters.TryGetValue(beat.Body, out var lit)) lit.DrawAgain(renderer, source.textureShader, window, colour(s, s.Alpha), pixels(s), s.Grow, s.Turn, s.Shrink);
                    break;
                case NumberSprite number: drawNumber(renderer, number); break;
                case ParticleSprite particles: drawParticles(renderer, particles); break;
                default: drawPicture(renderer, s); break;
            }
        }

        private void drawBody(IRenderer renderer, BodySprite s)
        {
            var key = (BodySprite)s.Original!;
            if (source.painters.TryGetValue(key, out var painter) && painter.Editor != editor) { painter.Dispose(); painter = null; } // changed in the settings
            if (painter == null)
                source.painters[key] = painter = new SliderBodyPainter(s.Path, (s.Track.R, s.Track.G, s.Track.B), (s.Border.R, s.Border.G, s.Border.B), s.OsuRadius, source.swirling?.OutlineOf(key, SliderBodyShape.GradientSize) ?? skin?.BuiltIn?.Body(s.Track, SliderBodyShape.GradientSize), editor);
            source.textureShader.Unbind();
            long begin = Stopwatch.GetTimestamp();
            painter.Draw(renderer, source.bodyShader, source.textureShader, window, s.ProgressNow, colour(s, s.Alpha), pixels(s), s.FromNow, s.Grow, s.Turn, s.Shrink);
            bodyTicks += Stopwatch.GetTimestamp() - begin;
            report.Add((s.Start, s.ProgressNow, painter.Box));
        }

        // Window pixels per 1x picture pixel, and the window position of a sprite.
        private float pixelScale(Sprite s) => Math.Max(s.Scale, 0) * (s.Field == SpriteField.Playfield ? circleScale * map.Scale : window.Y / 768f);
        private Vector2 place(Sprite s)
        {
            if (s.Field == SpriteField.Screen) return new(s.Position.X * screenScale, s.Position.Y * screenScale);
            var p = map.ToWindow(s.Fallen == 1 ? s.Position : s.Position with { Y = s.Position.Y * s.Fallen });
            return new(p.X + s.Shift.X * map.Scale, p.Y + s.Shift.Y * map.Scale);
        }

        private osuTK.Vector2 pixels(Sprite s) => new(s.Shift.X * map.Scale, s.Shift.Y * map.Scale);
        private Color4 colour(Sprite s, float alpha) => new(s.Colour.R / 255f, s.Colour.G / 255f, s.Colour.B / 255f, alpha * fade);

        private void drawPicture(IRenderer renderer, Sprite s)
        {
            if (s.Shown is not { } picture) return;
            float scale = pixelScale(s), width = (s.CutWidth >= 0 ? s.CutWidth : picture.Width) * scale, height = (s.CutHeight >= 0 ? s.CutHeight : picture.Height) * scale * s.Stretch;
            if (width <= 0 || height <= 0) return;
            var origin = s.OriginIn(picture.Width, picture.Height); float originX = origin.X * scale, originY = origin.Y * scale * s.Stretch;
            var at = place(s);
            // A picture at exactly its own size that is standing still snaps to whole pixels.
            bool own = picture.Handle is SkinTexture t && Math.Abs(width - t.Width) < 0.01f && Math.Abs(height - t.Height) < 0.01f;
            if ((own || scale == 1 && s.Still == null) && (s.Still ?? s.Original!.DrawnAt == (at.X, at.Y))) at = new(MathF.Round(at.X - originX) + originX, MathF.Round(at.Y - originY) + originY);
            else s.Original!.DrawnAt = (at.X, at.Y);
            if (s.Clip is { } clip)
            {
                float top = at.Y - originY, from = Math.Max(top, clip.Top * screenScale), to = Math.Min(top + height, clip.Bottom * screenScale);
                if (to <= from) return;
                quad(renderer, s, picture, at, new RectangleF(-originX, from - at.Y, width, to - from), colour(s, s.Alpha), 0, -1, s.CutWidth, (from - top) / height, (to - top) / height);
                return;
            }
            quad(renderer, s, picture, at, new RectangleF(-originX, -originY, width, height), colour(s, s.Alpha), s.CutTop, s.CutHeight, s.CutWidth);
            if (skin?.BuiltIn is { Kind: BuiltIn.Triangles } && picture.Source == SkinSource.User && ReferenceEquals(picture, skin.Find("hitcircle"))) drawTriangles(renderer, s, at, scale);
        }

        // lazer's Triangles skin: every note has its own triangles that rise inside the circle.
        private void drawTriangles(IRenderer renderer, Sprite s, Vector2 at, float scale)
        {
            if (s.Alpha * fade < 0.004f || skin!.Find("lz-triangle") is not { Handle: SkinTexture t } picture) return;
            float radius = 63 * scale, full = 128 * scale, left = at.X - full / 2, top = at.Y - full / 2;
            var box = new RectangleF(at.X - radius, at.Y - radius, radius * 2, radius * 2);
            source.textureShader.Bind(); renderer.SetBlend(BlendingParameters.Additive);
            renderer.PushMaskingInfo(new MaskingInfo
            {
                ScreenSpaceAABB = new RectangleI((int)MathF.Floor(box.X), (int)MathF.Floor(box.Y), (int)MathF.Ceiling(box.Width) + 2, (int)MathF.Ceiling(box.Height) + 2),
                MaskingRect = box, ConservativeScreenSpaceQuad = Quad.FromRectangle(box), ToMaskingSpace = Matrix3.Identity,
                CornerRadius = radius, CornerExponent = 2, BlendRange = 1, AlphaExponent = 1,
            });
            foreach (var (size, x, y, shade) in source.triangles.GetValue(s.Original ?? s, static key => new MovingTriangles(key.FirstTime)).At(time))
            {
                float width = picture.Width * size * scale, height = picture.Height * size * scale, middleX = left + x * full, middleY = top + y * full + MovingTriangles.Height * size * scale / 2;
                var tint = new Color4(s.Colour.R / 255f * shade, s.Colour.G / 255f * shade, s.Colour.B / 255f * shade, s.Alpha * fade * 0.5f);
                renderer.DrawQuad(t.Texture, Quad.FromRectangle(new RectangleF(middleX - width / 2, middleY - height / 2, width, height)), tint, new RectangleF(0, 0, t.Width, t.Height));
            }
            renderer.PopMaskingInfo();
        }

        private void drawNumber(IRenderer renderer, NumberSprite s)
        {
            float scale = pixelScale(s);
            var origin = s.OriginIn(s.Width, s.Height); float originX = origin.X * scale, originY = origin.Y * scale * s.Stretch;
            var at = place(s);
            for (int i = 0; i < s.Offsets.Length; i++)
                quad(renderer, s, s.Frames[i], at, new RectangleF(s.Offsets[i] * scale - originX, -originY, s.Frames[i].Width * scale, s.Frames[i].Height * scale * s.Stretch), colour(s, s.Alpha));
        }

        private void drawParticles(IRenderer renderer, ParticleSprite s)
        {
            if (s.Frames[0].Handle is not SkinTexture t) return;
            beginSparks(renderer, t); addSparks(s); endSparks();
        }

        private void beginSparks(IRenderer renderer, SkinTexture t)
        {
            source.textureShader.Unbind(); source.sparkShader.Bind();
            renderer.SetBlend(BlendingParameters.Additive); t.Texture.Bind();
            sparks ??= renderer.CreateQuadBatch<TexturedVertex3D>(4096, 100);
        }

        private void endSparks() { sparks!.Draw(); source.sparkShader.Unbind(); }

        private void addSparks(ParticleSprite s)
        {
            float scale = pixelScale(s); var picture = s.Frames[0]; var at = place(s); var batch = sparks!;
            float halfWidth = picture.Width * scale / 2, halfHeight = picture.Height * scale / 2, right = 1, bottom = 1;
            if (picture.Handle is SkinTexture t) { right = (float)t.Width / t.Texture.Width; bottom = (float)t.Height / t.Texture.Height; } // the file can be larger than the picture
            for (int i = 0; i < ParticleSprite.Count; i++)
            {
                var (offset, alpha) = s.Part(i, time);
                if (alpha <= 0) continue;
                float x = at.X + offset.X * scale, y = at.Y + offset.Y * scale; var tint = new Color4(1, 1, 1, alpha * fade);
                batch.Add(new() { Position = new(x - halfWidth, y + halfHeight, 0), TexturePosition = new(0, bottom), Colour = tint });
                batch.Add(new() { Position = new(x + halfWidth, y + halfHeight, 0), TexturePosition = new(right, bottom), Colour = tint });
                batch.Add(new() { Position = new(x + halfWidth, y - halfHeight, 0), TexturePosition = new(right, 0), Colour = tint });
                batch.Add(new() { Position = new(x - halfWidth, y - halfHeight, 0), TexturePosition = new(0, 0), Colour = tint });
            }
        }

        private void quad(IRenderer renderer, Sprite s, SkinPicture picture, Vector2 at, RectangleF box, Color4 tint, int cutTop = 0, int cutHeight = -1, float cutWidth = -1, float first = 0, float last = 1)
        {
            float left = box.Left, right = box.Right, top = box.Top, bottom = box.Bottom;
            if (s.FlipX) (left, right) = (right, left);
            if (s.FlipY) (top, bottom) = (bottom, top);
            float turn = s.Rotation + s.FallTurn, sin = MathF.Sin(turn), cos = MathF.Cos(turn);
            Vector2 corner(float x, float y) => turn == 0 ? new(at.X + x, at.Y + y) : new(at.X + x * cos - y * sin, at.Y + x * sin + y * cos);
            var shape = new Quad(corner(left, top), corner(right, top), corner(left, bottom), corner(right, bottom));
            source.textureShader.Bind();
            renderer.SetBlend(s.Additive ? BlendingParameters.Additive : BlendingParameters.Mixture);
            if (picture.Handle is not SkinTexture t) { renderer.DrawQuad(renderer.WhitePixel, shape, tint); return; }
            float detail = t.Width / picture.Width, tall = t.Height / picture.Height; // 2 for @2x files; the two differ only for a shuffled picture
            var area = new RectangleF(0, cutTop * tall, cutWidth < 0 ? t.Width : Math.Min(cutWidth * detail, t.Width), cutHeight < 0 ? t.Height : Math.Min(cutHeight * tall, t.Height));
            if (first > 0 || last < 1) area = new RectangleF(area.X, t.Height * first, area.Width, t.Height * (last - first));
            if (pile == 1) { renderer.DrawQuad(t.Texture, shape, tint, area); return; }
            source.textureShader.Unbind(); source.stackShader.Bind();
            if (s.Additive) renderer.DrawQuad(t.Texture, shape, tint, area, blendRangeOverride: new Vector2(pile, 2));
            else
            {
                renderer.SetBlend(raise); renderer.DrawQuad(t.Texture, shape, tint, area, blendRangeOverride: new Vector2(pile, 0));
                renderer.SetBlend(lower); renderer.DrawQuad(t.Texture, shape, tint, area, blendRangeOverride: new Vector2(pile, 1));
            }
            source.stackShader.Unbind();
        }
    }

    // The shader files inside this DLL, named ohno.Shaders.*.
    private sealed class Embedded : IResourceStore<byte[]>
    {
        private static Stream? open(string name) => typeof(Embedded).Assembly.GetManifestResourceStream("ohno." + name.Replace('/', '.'));
        public byte[] Get(string name) { using var s = open(name); if (s == null) return null!; var data = new byte[s.Length]; s.ReadExactly(data); return data; }
        public Task<byte[]> GetAsync(string name, CancellationToken token = default) => Task.FromResult(Get(name));
        public Stream GetStream(string name) => open(name)!;
        public IEnumerable<string> GetAvailableResources() => typeof(Embedded).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("ohno.Shaders.")).Select(n => "Shaders/" + n["ohno.Shaders.".Length..]);
        public void Dispose() { }
    }
}
