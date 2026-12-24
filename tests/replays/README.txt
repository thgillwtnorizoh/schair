Replays recorded by osu! stable itself, on synthetic maps with scripted input. Each file holds the counts, score, combo and health
curve that stable worked out, so they are the expected values for schair's rules. File names: <map>.<anything>.osr next to <map>.osu.
Run them with tests/replays.sh.

menus.fail.osr, play.fail.osr: failed plays, exported on stable's fail screen. menus has no input at all.
play.freeze7s.osr: stable's game loop was held for 7 seconds in the middle while the music ran on; the notes in that gap stay unjudged.
play.v2nf.osr: Score V2. The other names say their mods the same way.

special/play.relax.osr: Relax. Checked with a game frame every 4 ms, because Relax clicks in frames that a replay does not hold. With one
every 2 ms a single health note comes 1 ms early and changes places in the list.
special/play.autopilot.osr: Autopilot. Its result is checked with the others. It also holds where stable moved the cursor, and those places
are compared one by one.
