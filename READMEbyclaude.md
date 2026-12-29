# schair

A ruleset for osu!lazer that plays osu! the way osu! stable does: its hit windows, sliders, spinners, score, health, note order and
drawing, with stable's quirks and bugs left in. The name comes from "s-table".

It is an unofficial project and has nothing to do with ppy or the osu! team.

## What is in it

- Stable's rules for circles, sliders and spinners, checked against replays that stable recorded (`tests/replays`).
- Stable's mods, and lazer's mods with their settings. The mod "oh lazer" switches single rules over to lazer's.
- "wow!": no cursor, every note hits itself at the right moment. Shift + play in song select turns it on.
- Auto with several cursor dances.
- Skins, hit sounds, replays (watching, saving, exporting) and pp by lazer's own calculator.
- "Randomize texture" and "Randomize sound": every picture or hit sound of the play is swapped for another one of the skin. The same seed
  gives the same swap again; without a seed every play gets a new one. The health bar, score, combo and other skin pictures around the play
  take part too. Lazer's menus stay as they are, and so does what a skin draws by code (the score display of Argon and Triangles).
- Lazer's key overlay on legacy skins, in the same place as in osu! ("Always show key overlay" in lazer's settings).
- An "Absurdity" bar in song select: how hard, or how impossible for one cursor, a map is.

In the comments of the code, "the original" means osu! stable.

## Install

Put `osu.Game.Rulesets.Schair.dll` into the `rulesets` folder of lazer's data folder and start lazer again.

## Build

Needs the .NET 10 SDK.

    dotnet build src/Schair/Schair.csproj -c Release

The result is `src/Schair/bin/Release/net10.0/osu.Game.Rulesets.Schair.dll`. Everything is built into this one file, because lazer loads
nothing else from its `rulesets` folder.

On Windows, `tools/drop_ruleset.ps1 -rulesets <lazer's rulesets folder>` builds it and puts it there. While lazer is open it goes into `drop/`
instead, to be copied by hand later.

The version of `ppy.osu.Game` is fixed in `Schair.csproj`. After a lazer update, the test mode `fits` (below) tells whether schair still finds
everything it calls.

## Folders

| Folder | What |
|---|---|
| `src/Schair` | The ruleset: what lazer sees (mods, scores, replays, settings, song select) |
| `src/Core/Gameplay` | Maps and rules, without any drawing |
| `src/Core/Rendering`, `src/Core/Skins` | What stands where on the screen, and skin settings |
| `src/Shared` | Cursor, flashlight, smoke, sounds, skin pictures, shaders |
| `src/Pictures`, `src/Sounds` | Careful readers for pictures and sounds from strangers' maps and skins |
| `assets` | The icon and the sound of the ruleset button |
| `tests` | The test program and the replays from stable |
| `tools` | Delivery, a replay reader, and makers of synthetic test maps |

The namespaces still begin with `Ohno`, after ohno, the program in which these rules were first written.

## Tests

    dotnet build tests/Schair.Test -c Release
    sh tests/replays.sh

`replays.sh` needs Python 3. It plays the replays recorded by stable by schair's rules and compares the counts, score, combo and health.

The test program has more modes; the comments in `tests/Schair.Test/Program.cs` list them. Those that open a map in lazer's player or compare
with lazer's own osu! ruleset need `osu.Game.Rulesets.Osu.dll` beside the program. It is not a package here: compile the test against a copy of
lazer's program folder and run it in that copy. That holds for `health`, `ticks`, `stars`, `pp` and the pictures. `fits` checks the lazer files
beside the program, so it also belongs in such a copy.

Never edit the replays or their maps: they are the expected values.

## Licence

GNU General Public License, version 3 (see `LICENSE`).

`src/Core/Gameplay/CursorDance.cs` is translated and changed from [danser-go](https://github.com/Wieku/danser-go), Copyright (c) 2018-2026
Sebastian Krajewski, GPL version 3. That is why the whole project is under this licence.

osu! and osu!lazer belong to ppy Pty Ltd. No files of osu! stable are in this repository.
