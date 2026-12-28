using System.Collections.Concurrent;
using System.Globalization;
using ManagedBass;
using Ohno.CircleGame.Gameplay;
using Ohno.Game.Skins;
using Ohno.Sounds;
using osu.Framework.Logging;

namespace Ohno.Game.Audio;

// One folder of sound files. Names come from maps, so they must not lead out of it.
public sealed class SampleFolder : ISampleFiles
{
    private readonly string root;
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

    public SampleFolder(string folder)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, AttributesToSkip = FileAttributes.ReparsePoint }))
            names.Add(file[root.Length..]);
    }

    public bool Exists(string name) => names.Contains(name.Replace('/', '\\'));
    public byte[]? Read(string name) => !Exists(name) ? null : SoundGate.Raw(root + name.Replace('/', '\\'), out _) ?? []; // unchecked: for GameSamples.Load only. An unreadable file is there but silent
}

// The sound library behind the hit sounds: at most 8 voices per sample (5 for the original's own), then the longest playing one gives way. Every
// file passes SoundGate, because maps and skins come from strangers. Loading may happen on another thread, playing only on the game's one.
public sealed class GameSamples(Func<string, IEnumerable<(string Name, byte[] Bytes)>>? shuffled = null) : ISampleLoader, ISamplePlaybackSink, ISpinnerSampleChannels
{
    private const long max_bytes = 1L << 30; // our own limit for the sounds of one map together
    private readonly ConcurrentDictionary<int, bool> loaded = []; // the value: ends with the play (slides and spins; the pause menu's loop has its own owner)
    private long bytes;
    public static Action<string>? Heard; // for checks: the name of every short sound that starts
    private readonly ConcurrentDictionary<int, string> names = [];

    // 0 = the file is there but makes no sound, and nothing else is played in its place.
    public int Load(SampleBytes sample)
    {
        if (sample.Mode == SampleLoadMode.MapShortCreate) return 0;
        byte[]? data = null; string? reason = null, other = null;
        if (shuffled != null && sample.Origin != SampleOrigin.Map)
            foreach (var (name, file) in shuffled(plain(sample.Name)))
                if ((data = SoundGate.Check(file, out _, hitSound: true)) != null) { other = name; break; }
        data ??= SoundGate.Check(sample.Bytes, out reason, hitSound: true);
        if (data == null) { Logger.Log($"sound refused: {sample.Name}: {reason}"); return 0; }
        if (Interlocked.Add(ref bytes, data.Length) > max_bytes) { Logger.Log($"sound skipped, too many: {sample.Name}"); return 0; }
        int handle = Bass.SampleLoad(data, 0, data.Length, sample.Origin == SampleOrigin.Default ? 5 : 8, BassFlags.SampleOverrideLongestPlaying | (sample.Loop ? BassFlags.Loop : 0));
        if (handle == 0) { Logger.Log($"sound not usable: {sample.Name}: {Bass.LastError}"); return 0; }
        loaded[handle] = sample.Loop && !sample.Name.StartsWith("pause-loop");
        if (Heard != null) names[handle] = sample.Origin + " " + sample.Name + (other != null ? " > " + other : "");
        return handle;
    }

    private static string plain(string name) => Path.GetExtension(name).ToLowerInvariant() is ".wav" or ".mp3" or ".ogg" ? name[..^4] : name;

    public void Free(int handle) { if (loaded.TryRemove(handle, out _)) Bass.SampleFree(handle); }

    public void Enqueue(SamplePlaybackRequest r) => Play(r.Handle, r.Gain, r.Pan, r.Factor);

    public void Play(int handle, float volume, float pan = 0, float speed = 1)
    {
        if (!loaded.ContainsKey(handle)) return;
        int channel = Bass.SampleGetChannel(handle);
        if (channel == 0) return;
        Bass.ChannelSetAttribute(channel, ChannelAttribute.Volume, volume);
        Bass.ChannelSetAttribute(channel, ChannelAttribute.Pan, pan);
        if (speed != 1) Bass.ChannelSetAttribute(channel, ChannelAttribute.Frequency, Bass.ChannelGetAttribute(channel, ChannelAttribute.Frequency) * speed);
        Bass.ChannelPlay(channel, true);
        if (Heard != null) Heard($"{names.GetValueOrDefault(handle)} at {volume:0.0000} {Bass.ChannelIsActive(channel)}");
    }

    public void StopLoops() { foreach (var (handle, loop) in loaded) if (loop) Bass.SampleStop(handle); }

    // True when nothing is heard any more.
    public bool Quiet
    {
        get
        {
            foreach (int handle in loaded.Keys)
                foreach (int channel in Bass.SampleGetChannels(handle) ?? [])
                    if (Bass.ChannelIsActive(channel) == PlaybackState.Playing) return false;
            return true;
        }
    }

    public int Acquire(int sample, bool onlyNew) => loaded.ContainsKey(sample) ? Bass.SampleGetChannel(sample, onlyNew) : 0;
    public int Activity(int channel) => channel == 0 ? 0 : (int)Bass.ChannelIsActive(channel);
    public void Attribute(int channel, int attribute, float value) { if (channel != 0) Bass.ChannelSetAttribute(channel, (ChannelAttribute)attribute, value); }
    public void Play(int channel, bool restart) { if (channel == 0) return; told(channel, true); Bass.ChannelPlay(channel, restart); }
    public void Pause(int channel) { if (channel == 0) return; told(channel, false); Bass.ChannelPause(channel); }
    private void told(int channel, bool on)
    {
        if (Heard == null || Bass.ChannelIsActive(channel) == PlaybackState.Playing == on) return;
        if (Bass.ChannelGetInfo(channel, out var info)) Heard($"loop {(on ? "on" : "off")} {names.GetValueOrDefault(info.Sample)}"); // false: the channel has ended
    }
    public void Stop(int channel) { if (channel != 0) Bass.ChannelStop(channel); }
    public long? Length(int channel, int mode) => channel == 0 ? null : Bass.ChannelGetLength(channel, (PositionFlags)mode);
    public FrequencyCapability FrequencyCapability => FrequencyCapability.Supported;
    public void Dispose() { foreach (int handle in loaded.Keys) Bass.SampleFree(handle); loaded.Clear(); }
}

// Hit sounds of one map (which ones: CircleHitSounds.cs).
public sealed class PlaySounds : IDisposable
{
    private sealed class Defaults(DefaultPictures stable) : IDefaultSamples
    {
        public byte[]? Ui(string key) => null; // both files are looked up at once
        public byte[]? Gameplay(string key) => stable.Sound(key);
    }

    private static readonly string[] fromMap = ["failsound", "sectionpass", "sectionfail", "readys", "count3s", "count2s", "count1s", "gos", "combobreak", "comboburst", "applause", "pause-loop"];

    public int EffectVolume { get; private set; }
    public IReadOnlyDictionary<string, int> Own => own; // the map's own files for sounds called by name
    private readonly Dictionary<string, int> own = [];
    public GameSamples Samples => samples;
    private readonly GameSamples samples;
    private readonly CircleSampleResources resources;
    private CircleSoundPolicy policy;
    private readonly CircleSoundMap source;
    private readonly Dictionary<CircleDefinition, CircleSampleMetadata> circles = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SliderDefinition, PreparedSliderSamples> sliders = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SpinnerDefinition, PreparedSpinnerSamples> spinners = new(ReferenceEqualityComparer.Instance);
    private readonly int bonus = -1;
    private readonly GameMods mods;
    private readonly SharedSliderChannels? loops;
    private readonly SharedSpinnerChannel? spin;

    // volumes: percent, as in the original's settings.
    public PlaySounds(Beatmap map, DefaultPictures stable, string? skinFolder, bool skinSounds, bool layered, bool mapSounds, int effectVolume, int universalVolume)
        : this(map, new SampleFolder(map.CircleSounds!.Directory), skinFolder == null || !skinSounds ? null : new SampleFolder(skinFolder), new Defaults(stable), layered, mapSounds, effectVolume, universalVolume) { }

    public PlaySounds(Beatmap map, ISampleFiles folder, ISampleFiles? skin, IDefaultSamples defaults, bool layered, bool mapSounds, int effectVolume, int universalVolume,
        Func<string, IEnumerable<(string Name, byte[] Bytes)>>? shuffled = null)
    {
        samples = new(shuffled);
        source = map.CircleSounds!; mods = map.Mods; EffectVolume = effectVolume * universalVolume / 100;
        resources = new(folder, skin, defaults, samples,
            new(source.Format, !mapSounds, false, true, skin != null, skin == null ? "Default" : "skin", skin != null, CultureInfo.InvariantCulture));
        int rate = (mods & GameMods.DoubleTime) != 0 ? 150 : (mods & GameMods.HalfTime) != 0 ? 75 : 100;
        bool matching = map.Document?.Section("[General]").LastOrDefault(e => e.Key?.Trim() == "SamplesMatchPlaybackRate")?.Value?.Trim() == "1";
        policy = new(true, layered, true, 0, rate, matching, effectVolume, universalVolume); // the original's default skin counts as a skin too
        if (mapSounds)
        {
            foreach (string name in fromMap) find(name);
            for (int i = 0; find("comboburst-" + i); i++) { }
        }
        bool find(string name)
        {
            foreach (string ext in new[] { ".wav", ".mp3", ".ogg" })
                if (folder.Read(name + ext) is { } file) { own[name] = samples.Load(new(name + ext, file, SampleOrigin.Map, file.Length < 1024 ? SampleLoadMode.MapShortCreate : SampleLoadMode.MapBytes) { Loop = name == "pause-loop" }); return true; }
            return false;
        }
        try
        {
            var indexes = source.Timing.Select(t => t.Index).Concat(source.RegisteredOverrides.Select(o => o.Index)).Distinct().ToArray();
            resources.Prepare(indexes, [], includeTicks: true); resources.PrepareContinuing(indexes);
            foreach (var c in source.Circles) circles[c.Object] = c;
            foreach (var s in source.Spinners) spinners[s.Object] = new(s, custom(s.Payload.Filename));
            foreach (var s in map.Sliders) if (s.Samples is { Error: null } data && (data.Simple || data.EdgeSounds.Count > 0)) sliders[s] = PreparedSliderSamples.Create(s, source.Timing, policy, -1);
            foreach (var o in source.RegisteredOverrides) custom(o.Filename);
            bonus = resources.SpinnerResource(false); int turning = resources.SpinnerResource(true);
            loops = new(new GlobalSampleTiming(source.Timing), samples, resources.ResolveContinuing) { SelectedFormat = source.Format, SongFormat = source.Format, EffectVolume = effectVolume, UniversalVolume = universalVolume };
            spin = loops.AttachSpinner(samples, () => turning);
        }
        catch (InvalidDataException e) { Logger.Log("hit sounds limited: " + e.Message); }
    }

    private int custom(string name) => resources.Custom(name);

    public void Attach(PlaySession session)
    {
        Detach(); Reset();
        Action<SliderState, bool> loop = (slider, on) => Loop(slider.Definition, on, session.Now);
        Action<SpinnerState, SpinnerSoundStage> spinner = (state, stage) => Spinner(state.Definition, state.Observation.Count, state.Required, state.SoundCenter, stage);
        session.CircleSound += Circle; session.SliderSound += Slider; session.SliderLoop += loop; session.NoSliderHeld += NoSliderHeld; session.SpinnerSound += spinner;
        detach = () => { session.CircleSound -= Circle; session.SliderSound -= Slider; session.SliderLoop -= loop; session.NoSliderHeld -= NoSliderHeld; session.SpinnerSound -= spinner; };
    }

    // Stops listening, so that other sounds can take over the same play.
    public void Detach() { detach?.Invoke(); detach = null; }
    private Action? detach;

    // The same for a play without a session: whoever runs it says what happened.
    public void Reset() => loops?.Timing.Reset();

    public void Circle(CircleDefinition circle) => guard(() =>
    {
        if (circles.TryGetValue(circle, out var c)) CircleSampleSelection.Request(c, source.Timing, custom(c.Filename), resources, policy, samples);
    });

    public void Slider(SliderSoundEvent e) => guard(() =>
    {
        if (e.Time <= e.Parent.EndTime) slide(e.Parent, e.PresentationX);
        if (sliders.TryGetValue(e.Parent, out var s)) SliderSampleSelection.Request(e, s, source.Timing, resources, policy, samples);
    });

    public void Loop(SliderDefinition slider, bool on, int now) => guard(() =>
    {
        if (!on) loops?.QueuePause();
        else slide(slider, slider.BallPosition(now).X);
    });

    public void NoSliderHeld() => guard(() => loops?.ManagerTail(false));

    public void Spinner(SpinnerDefinition spinner, int count, int required, System.Numerics.Vector2 center, SpinnerSoundStage stage) => guard(() =>
    {
        float share = required != 0 ? (float)count / required : 1;
        switch (stage)
        {
            case SpinnerSoundStage.ObservedChange: spin?.Observe(count, required, true); break;
            case SpinnerSoundStage.Motion: spin?.Continue(share); break;
            case SpinnerSoundStage.ZeroMotion or SpinnerSoundStage.Cleanup: spin?.QueuePause(); break;
            case SpinnerSoundStage.Bonus:
                if (SpinnerSampleSelection.BonusAllowed(count, required, 0)) SpinnerSampleSelection.Bonus(spinner, bonus, loops?.CurrentVolume ?? 100, policy, samples);
                break;
            case SpinnerSoundStage.PositiveCompletion:
                if (spinners.TryGetValue(spinner, out var s)) SpinnerSampleSelection.Completion(s, source.Timing, center, resources, policy, samples);
                break;
        }
    });

    // Before format 14 the slide knows no sets of its own, only the timing line's.
    private void slide(SliderDefinition slider, float x)
    {
        if (slider.Samples is { } d) loops?.Submit(d.RawSound, source.Format < 14 ? 0 : d.BaseSet, source.Format < 14 ? 0 : d.AdditionSet, policy.LayeredHitSounds, x);
    }

    public void PlayOwn(int handle, float volume) => samples.Play(handle, volume);

    private string? failure;
    public bool Muted; // while time jumps: nothing new starts
    private void guard(Action action)
    {
        if (Muted) return;
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException) { if (failure != e.Message) Logger.Log("hit sound: " + (failure = e.Message)); }
    }

    // Before and after the session's frame.
    public void SetVolume(int effect, int universal)
    {
        EffectVolume = effect * universal / 100; policy = policy with { VolumeEffect = effect, VolumeUniversal = universal };
        guard(() => loops?.SettingsChanged(effect, universal));
    }

    public void Clock(int now) => guard(() => loops?.Clock(now));
    public void Flush() => guard(() => loops?.Drain());
    public bool Quiet => samples.Quiet;
    public void Silence() { loops?.Cancel(); samples.StopLoops(); } // short sounds ring out, as in the original

    public void Dispose() => samples.Dispose();
}
