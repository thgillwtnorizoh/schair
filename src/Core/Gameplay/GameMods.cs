namespace Ohno.CircleGame.Gameplay;

// Bit values of osu_common.Mods in the original. Not listed: those of the other game modes and Target Practice.
[Flags]
public enum GameMods
{
    None = 0, NoFail = 1, Easy = 2, Hidden = 8, HardRock = 16, SuddenDeath = 32, DoubleTime = 64, Relax = 128,
    HalfTime = 256, Nightcore = 512, Flashlight = 1024, Autoplay = 2048, SpunOut = 4096, Autopilot = 8192, Perfect = 16384,
    Cinema = 4194304, ScoreV2 = 536870912,
}

// What each mod changes and which mods go together, as in the original.
public static class ModRules
{
    public const double HardRockCircleSize = 1.3, HardRockOther = 1.4;

    // Easy halves (floor 0), then Hard Rock multiplies (cap 10). The original skips both in the editor only.
    public static double Adjust(double value, double hardRockFactor, GameMods mods)
    {
        if ((mods & GameMods.Easy) != 0) value = Math.Max(0.0, value / 2.0);
        if ((mods & GameMods.HardRock) != 0) value = Math.Min(10.0, value * hardRockFactor);
        return value;
    }

    // The mods after a button of the mods window was used. group: all mods of that button; pick: the one
    // chosen now, None when it was switched off. First the chosen mod drives out what it can not stand, then every mod in the
    // order of its value. So Perfect chosen directly on top of No Fail does not stay.
    public static GameMods Choose(GameMods mods, GameMods group, GameMods pick)
    {
        mods = mods & ~group | pick;
        if (pick != GameMods.None) mods = settle(mods, pick);
        for (int bit = 1; bit > 0; bit <<= 1) mods = settle(mods, (GameMods)bit);
        return mods;
    }
    private static GameMods settle(GameMods mods, GameMods one)
    {
        const GameMods helped = GameMods.Relax | GameMods.Autopilot, sudden = GameMods.SuddenDeath | GameMods.Perfect;
        mods = (mods & one) switch
        {
            GameMods.NoFail => mods & ~(sudden | helped),
            GameMods.Easy => mods & ~GameMods.HardRock,
            GameMods.HardRock => mods & ~GameMods.Easy,
            GameMods.SuddenDeath => mods & ~(GameMods.NoFail | helped),
            GameMods.Perfect => mods | GameMods.SuddenDeath,
            GameMods.DoubleTime => mods & ~GameMods.HalfTime,
            GameMods.Nightcore => mods | GameMods.DoubleTime,
            GameMods.HalfTime => mods & ~(GameMods.DoubleTime | GameMods.Nightcore),
            GameMods.Relax => mods & ~(GameMods.Autopilot | GameMods.NoFail | sudden),
            GameMods.Autopilot => mods & ~(GameMods.SpunOut | GameMods.Relax | GameMods.NoFail | sudden),
            GameMods.SpunOut => mods & ~GameMods.Autopilot,
            GameMods.Cinema => mods | GameMods.Autoplay,
            _ => mods,
        };
        return (mods & GameMods.Autoplay) != 0 ? mods & ~(GameMods.SpunOut | helped | sudden) : mods;
    }

    public static double Multiplier(GameMods mods) => (mods & GameMods.ScoreV2) != 0 ? ScoreV2Multiplier(mods) : ScoreMultiplier(mods);

    // Score V2, osu! mode: other values for Hard Rock and Double Time, nothing for No Fail, the rest as in V1.
    public static double ScoreV2Multiplier(GameMods mods)
    {
        double m = 1.0;
        if ((mods & GameMods.HardRock) != 0) m *= 1.1;
        if ((mods & GameMods.DoubleTime) != 0) m *= 1.2;
        return m * ScoreMultiplier(mods & ~(GameMods.HardRock | GameMods.DoubleTime | GameMods.NoFail));
    }

    // Stable gives no combo bonus with Relax and Autopilot. schair sets this to 1, so they count in full.
    public static double AssistFactor { get; set; }

    // Score V1, osu! mode. Applied to the difficulty points in the combo bonus.
    public static double ScoreMultiplier(GameMods mods)
    {
        double m = 1.0;
        if ((mods & GameMods.NoFail) != 0) m *= 0.5;
        if ((mods & GameMods.Easy) != 0) m *= 0.5;
        if ((mods & GameMods.HalfTime) != 0) m *= 0.3;
        if ((mods & GameMods.Hidden) != 0) m *= 1.06;
        if ((mods & GameMods.HardRock) != 0) m *= 1.06;
        if ((mods & GameMods.DoubleTime) != 0) m *= 1.12;
        if ((mods & GameMods.Flashlight) != 0) m *= 1.12;
        if ((mods & GameMods.SpunOut) != 0) m *= 0.9;
        if ((mods & (GameMods.Relax | GameMods.Autopilot)) != 0) m *= AssistFactor;
        return m;
    }

    // Song speed: Double Time 1.5, otherwise Half Time 0.75. Nightcore always carries the Double Time bit.
    public static double ClockRate(GameMods mods) =>
        (mods & GameMods.DoubleTime) != 0 ? 1.5 : (mods & GameMods.HalfTime) != 0 ? 0.75 : 1.0;

    public static GameMods Parse(string? text)
    {
        GameMods mods = GameMods.None;
        if (string.IsNullOrWhiteSpace(text)) return mods;
        foreach (string token in text.ToUpperInvariant().Split(new[] { ',', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            mods |= token switch
            {
                "NF" => GameMods.NoFail, "EZ" => GameMods.Easy, "HD" => GameMods.Hidden, "HR" => GameMods.HardRock,
                "DT" => GameMods.DoubleTime, "NC" => GameMods.DoubleTime | GameMods.Nightcore, "HT" => GameMods.HalfTime,
                "FL" => GameMods.Flashlight, "SO" => GameMods.SpunOut, "RX" => GameMods.Relax, "AP" => GameMods.Autopilot, "AT" => GameMods.Autoplay,
                "CN" => GameMods.Autoplay | GameMods.Cinema, "V2" => GameMods.ScoreV2,
                "SD" => GameMods.SuddenDeath, "PF" => GameMods.SuddenDeath | GameMods.Perfect,
                _ => throw new ArgumentException($"Unknown or unsupported mod '{token}'. Supported: NF EZ HD HR DT NC HT FL SO SD PF RX AP AT CN V2."),
            };
        if ((mods & GameMods.Easy) != 0 && (mods & GameMods.HardRock) != 0) throw new ArgumentException("EZ and HR cannot be combined.");
        if ((mods & GameMods.DoubleTime) != 0 && (mods & GameMods.HalfTime) != 0) throw new ArgumentException("DT and HT cannot be combined.");
        return mods;
    }
}
