using System.Globalization;

namespace Ohno.Ruleset;

// "Randomize texture" and "Randomize sound": every name in the list is given another one's file. All names form one closed circle in an
// order that the seed decides, so nothing keeps its own file, and a missing or refused file is passed over by going on along the circle.
public sealed class Shuffle
{
    private readonly string[] order;
    private readonly Dictionary<string, int> places = new(StringComparer.OrdinalIgnoreCase);

    public Shuffle(IEnumerable<string> names, int seed)
    {
        // Sorted first: the lists come from dictionaries, and the same seed has to give the same result every time.
        order = names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal).ToArray();
        new Random(seed).Shuffle(order);
        for (int i = 0; i < order.Length; i++) places[order[i]] = i;
    }

    // What to use in place of this name, the first choice first. Nothing for names that do not take part.
    public IEnumerable<string> For(string name)
    {
        if (!places.TryGetValue(name, out int at)) yield break;
        for (int i = 1; i < order.Length; i++) yield return order[(at + i) % order.Length];
    }

    public bool Has(string name) => places.ContainsKey(name);

    // The same for a name that is not in the list: it gets a fixed place in the circle.
    public IEnumerable<string> ForAny(string name)
    {
        if (places.ContainsKey(name)) return For(name);
        int at = order.Length == 0 ? 0 : (int)(hash(name.ToLowerInvariant()) % (uint)order.Length);
        return order.Skip(at).Concat(order.Take(at));
    }

    private static uint hash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text) hash = unchecked((hash ^ c) * 16777619);
        return hash;
    }

    // The seed as typed: a number counts as itself, other text is turned into one, and nothing means the number
    // that this play drew by chance.
    public static int Seed(string? text, int chance)
    {
        if (string.IsNullOrWhiteSpace(text)) return chance;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : (int)(hash(text) & int.MaxValue);
    }

    // Another number than the one there now.
    public static string Roll(string? now)
    {
        string next;
        do next = Random.Shared.Next().ToString(CultureInfo.InvariantCulture); while (next == now);
        return next;
    }

    // Names of files in one folder, without the ending. "@2x" files belong to the plain name.
    public static IEnumerable<string> Names(IEnumerable<string> files, string folder, params string[] endings)
    {
        foreach (string file in files)
        {
            if (!file.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || file.IndexOf('/', folder.Length) >= 0) continue;
            if (endings.FirstOrDefault(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase)) is not { } ending) continue;
            string name = file[folder.Length..^ending.Length];
            yield return name.EndsWith("@2x", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
        }
    }
}
