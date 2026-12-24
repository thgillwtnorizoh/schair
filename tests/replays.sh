#!/bin/sh
# Plays the replays in tests/replays, recorded by osu! stable, by schair's rules and compares the results with the ones stable stored.
# Needs Python 3 and the test program: dotnet build tests/Schair.Test -c Release
cd "$(dirname "$0")" || exit 1
TEST=./Schair.Test/bin/Release/net10.0/win-x64/schair-test.exe; DATA=replays; OUT=$(mktemp -d); code=0
dump() { python -I ../tools/osr_info.py --dump "$1" "$OUT/$(basename "$1" .osr).txt" || exit 1; }

set --
for replay in $DATA/*.osr $DATA/special/play.autopilot.osr; do
    name=$(basename "$replay" .osr); dump "$replay"
    set -- "$@" "$DATA/${name%%.*}.osu" "$OUT/$name.txt"
done
$TEST replays 2 "$@" || code=1

# Relax clicks by itself in any game frame, also in those a replay does not hold: a frame every 4 ms.
dump $DATA/special/play.relax.osr
$TEST replays 4 $DATA/play.osu "$OUT/play.relax.txt" || code=1

# Where stable's own Autopilot moved the cursor.
$TEST autopilot $DATA/play.osu "$OUT/play.autopilot.txt" || code=1
rm -r "$OUT"; exit $code
