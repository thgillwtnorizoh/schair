using osu.Framework.Input.StateChanges;
using osu.Game.Replays;
using osu.Game.Rulesets.Replays;

namespace Ohno.Ruleset;

// One stored moment of a play: the place on the playfield (512x384) and the keys as stable stores them (1|4 left, 2|8 right).
public class OhnoReplayFrame(double time, System.Numerics.Vector2 position, int keys) : ReplayFrame(time)
{
    public readonly System.Numerics.Vector2 Position = position; public readonly int Keys = keys;
    // A cursor dance shows some places the rules must not see.
    public System.Numerics.Vector2? Drawn { get; init; }
    public bool DrawnOnly { get; init; }
    public System.Numerics.Vector2 Shown => Drawn ?? Position;
    // Set in a saved play of schair: what the rules were given, to be given again as it is, and its place in the row.
    public Step? Exact { get; init; }
    public int Order { get; init; }
    public OhnoReplayFrame() : this(0, default, 0) { }
}

// The rules read the frames themselves at their exact times (SceneView), so lazer gets no input from a replay.
public class SilentReplay(Replay replay) : FramedReplayInputHandler<ReplayFrame>(replay)
{
    protected override void CollectReplayInputs(List<IInput> inputs) { }
}
