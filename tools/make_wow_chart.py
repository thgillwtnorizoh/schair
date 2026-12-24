"""Synthetic map for the file that schair exports of a "wow!" play: notes at the same time, on one spot, under a spinner and beside sliders.
Usage: python make_wow_chart.py <folder for the map (needs audio.wav)>. For offline tests only."""
import sys, os, math
rows = []
def circle(x, y, t): rows.append((t, f"{x},{y},{t},{1},0,0:0:0:0:"))
def slider(x, y, t, length, slides=1): rows.append((t, f"{x},{y},{t},2,0,L|{x + length}:{y},{slides},{length}"))   # 140 px in 400 ms
circle(100, 100, 3000); circle(400, 300, 3000)                                                       # A two circles
for k in range(8): circle(round(256 + 150 * math.cos(k * math.pi / 4)), round(192 + 150 * math.sin(k * math.pi / 4)), 5000)  # B ring
for _ in range(3): circle(256, 192, 7000)                                                            # C three on one spot
slider(100, 60, 9000, 280)                                                                           # D one slider with ticks and circles far from it
for k in range(1, 8): circle(60 + 55 * k, 330, 9000 + 100 * k)
slider(100, 60, 11000, 140); slider(100, 320, 11000, 280)                                            # E two sliders, the second one longer
rows.append((13000, "256,192,13000,12,0,16000"))                                                     # F a spinner with circles
for k in range(8): circle(40 + 60 * k, 40, 13400 + 300 * k)
for k in range(60): circle(30 + 50 * (k % 10), 60 + 50 * (k // 10), 18000)                           # G 60 circles
circle(256, 192, 20000)                                                                              # H one
text = ("osu file format v14\n\n[General]\nAudioFilename: audio.wav\nMode: 0\nStackLeniency: 0\nCountdown: 0\n\n[Metadata]\nTitle:wowchart\nArtist:schair test\n"
        "Creator:probe\nVersion:wowchart\n\n[Difficulty]\nHPDrainRate:0\nCircleSize:5\nOverallDifficulty:6\nApproachRate:8\nSliderMultiplier:1.4\nSliderTickRate:2\n\n"
        "[Events]\n\n[TimingPoints]\n0,400,4,1,0,60,1,0\n\n[HitObjects]\n" + "\n".join(r for _, r in rows) + "\n").encode()
open(os.path.join(sys.argv[1], 'wowchart.osu'), 'wb').write(text); print(len(rows), 'notes')
