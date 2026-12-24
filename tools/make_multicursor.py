"""Synthetic map with notes at the same time, and two replays (.osr, public format) of it:
one.osr  = an ordinary cursor: one note per moment.  many.osr = several moments with the same time, one per note, left and right in turn.
Usage: python make_multicursor.py <folder for the map (needs audio.wav)> <folder for the replays>. For offline tests only."""
import sys, os, math, hashlib, struct, lzma
songs, out = sys.argv[1], sys.argv[2]
G = [(3000, [(100, 100), (400, 300)]),                                                                    # A two circles
     (6000, [(round(256 + 150 * math.cos(k * math.pi / 4)), round(192 + 150 * math.sin(k * math.pi / 4))) for k in range(8)]),  # B ring of 8
     (9000, [(256, 192)] * 3),                                                                            # C three on one spot
     (12000, 'sliders'),                                                                                  # D two sliders far apart
     (16000, [(30 + 50 * (k % 10), 60 + 50 * (k // 10)) for k in range(60)]),                             # E 60 circles
     (20000, [(256, 192)])]                                                                               # F one ordinary circle
SL = [(100, 60), (100, 320)]; LEN, DUR = 280, 800                                                         # 280 px in 800 ms
rows = []
for t, p in G:
    if p == 'sliders': rows += [f"{x},{y},{t},{6 if i == 0 else 2},0,L|{x + LEN}:{y},1,{LEN}" for i, (x, y) in enumerate(SL)]
    else: rows += [f"{x},{y},{t},{5 if i == 0 else 1},0,0:0:0:0:" for i, (x, y) in enumerate(p)]
text = ("osu file format v14\n\n[General]\nAudioFilename: audio.wav\nMode: 0\nStackLeniency: 0\nCountdown: 0\n\n[Metadata]\nTitle:multicursor\nArtist:schair test\n"
        "Creator:probe\nVersion:multicursor\n\n[Difficulty]\nHPDrainRate:0\nCircleSize:5\nOverallDifficulty:6\nApproachRate:8\nSliderMultiplier:1.4\nSliderTickRate:2\n\n"
        "[Events]\n\n[TimingPoints]\n0,400,4,1,0,60,1,0\n\n[HitObjects]\n" + "\n".join(rows) + "\n").encode()
open(os.path.join(songs, 'multicursor.osu'), 'wb').write(text); md5 = hashlib.md5(text).hexdigest()
def replay(name, many):
    fr = [(0, 256, -500, 0), (-1, 256, -500, 0)]; K = (5, 10)
    for t, p in G:
        pts = SL if p == 'sliders' else p; pts = pts if many else pts[:1]
        fr.append((t - 500, *pts[0], 0))
        for i, (x, y) in enumerate(pts): fr.append((t, x, y, K[i % 2]))
        if p == 'sliders':
            for d in range(10, DUR + 1, 10):
                for i, (x, y) in enumerate(pts): fr.append((t + d, x + LEN * d / DUR, y, 15 if many else 5))
            t += DUR
        fr.append((t + 40, *pts[-1], 0))
    fr.append((23000, 256, 192, 0)); now, s = 0, []
    for t, x, y, k in fr: s.append(f"{t - now}|{x:g}|{y:g}|{k}"); now = t
    data = ",".join(s) + ",-12345|0|0|0,"; z = lzma.compress(data.encode(), format=lzma.FORMAT_ALONE)
    st = lambda v: b'\x00' if not v else b'\x0b' + bytes([len(v)]) + v.encode()
    body = (bytes([0]) + struct.pack('<i', 20260711) + st(md5) + st('probe ' + name) + st(hashlib.md5((name + md5).encode()).hexdigest()) + struct.pack('<hhhhhh', 1, 0, 0, 0, 0, 0)
            + struct.pack('<ihb', 300 + many, 1, 0) + struct.pack('<i', 0) + st('') + struct.pack('<q', 638700000000000000 + many * 864000000000)  # stable takes two files with the same header for one score
             + struct.pack('<i', len(z)) + z + struct.pack('<q', 0))
    open(os.path.join(out, name + '.osr'), 'wb').write(body); print(name, len(fr), 'frames')
replay('one', False); replay('many', True)
