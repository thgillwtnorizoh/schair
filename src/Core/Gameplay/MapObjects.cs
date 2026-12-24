namespace Ohno.CircleGame.Gameplay;

// One map object in play order, with the original's "new combo" flag (a spinner, a break and the map's start force one).
public sealed record MapObject(int Index, HealthObjectSource Row, ScoreObjectKind Kind, bool NewCombo, int ColourSkip, CircleDefinition? Circle, SliderDefinition? Slider, SpinnerDefinition? Spinner)
{
    public int Start => Circle?.StartTime ?? Slider?.Head.StartTime ?? Spinner!.StartTime;
    public int End => Circle?.StartTime ?? Slider?.EndTime ?? Spinner!.EndTime;

    public static IReadOnlyList<MapObject> Build(Beatmap map)
    {
        var source = map.HealthSource ?? throw new System.IO.InvalidDataException("The map has no object rows.");
        var circles = new Queue<CircleDefinition>(map.Circles); var sliders = new Queue<SliderDefinition>(map.Sliders); var spinners = new Queue<SpinnerDefinition>(map.Spinners);
        var list = new List<MapObject>(source.Rows.Count);
        int breaks = -1;
        bool afterSpinner = true; // the first object also starts a combo
        foreach (var row in source.Rows.OrderBy(r => r.Start)) // stable sort: equal starts keep the file's order
        {
            var kind = (row.RawType & 1) != 0 ? ScoreObjectKind.Circle : (row.RawType & 2) != 0 ? ScoreObjectKind.Slider : ScoreObjectKind.Spinner;
            bool fresh = (row.RawType & 4) != 0 || (kind != ScoreObjectKind.Spinner && afterSpinner);
            while (breaks + 1 < source.Breaks.Count && source.Breaks[breaks + 1].End < row.Start) { breaks++; fresh = true; }
            list.Add(new(list.Count, row, kind, fresh, (row.RawType >> 4) & 7,
                kind == ScoreObjectKind.Circle ? circles.Dequeue() : null, kind == ScoreObjectKind.Slider ? sliders.Dequeue() : null, kind == ScoreObjectKind.Spinner ? spinners.Dequeue() : null));
            afterSpinner = kind == ScoreObjectKind.Spinner;
        }
        return list;
    }
}
