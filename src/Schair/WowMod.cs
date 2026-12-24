using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Replays;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Replays;

namespace Ohno.Ruleset;

// "wow!": no cursor and no keys, every note hits itself exactly on time. One cursor cannot do that where a map has
// many notes at the same moment. To lazer it is a replay without any input, so it is watched and not played.
public class WowMod : Mod, ICreateReplayData
{
    public override string Name => "wow!";
    public override string Acronym => "WOW";
    public override LocalisableString Description => "The notes just play by themselves.";
    public override ModType Type => ModType.Automation;
    public override double ScoreMultiplier => 1;
    public override bool UserPlayable => false;
    public override bool ValidForMultiplayer => false;
    public override bool ValidForMultiplayerAsFreeMod => false;
    // lazer greys out mods that do nothing by themselves; the work is done in DrawableOhnoRuleset.
    public override bool HasImplementation => true;

    // Without a cursor and keys these have nothing to work on.
    public override Type[] IncompatibleMods => [typeof(ModAutoplay), typeof(ModRelax), typeof(OhnoAutopilot), typeof(OhnoFlashlight)];

    public ModReplayData CreateReplayData(IBeatmap beatmap, IReadOnlyList<Mod> mods)
    {
        var replay = new Replay();
        replay.Frames.Add(new ReplayFrame(-100000));
        replay.Frames.Add(new ReplayFrame(beatmap.HitObjects.Count == 0 ? 0 : beatmap.GetLastObjectTime() + 1000));
        return new ModReplayData(replay, new ModCreatedUser { Username = "wow!" });
    }
}
