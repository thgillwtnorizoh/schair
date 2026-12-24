# Synthetic map with very long sliders and a test skin, for tests/Schair.Test.
# Head (200,150), a 120x100 loop, then arms far to the right and/or down and back. lazer's reader drops lines with numbers over 131072.
# Usage: python -I make_lazer_chart.py <outDir>
import sys, math, os, wave
out = sys.argv[1]; os.makedirs(out, exist_ok=True)
CASES = [('plain',0,0),('y1e5',0,100000),('x1e5',100000,0),('y1e6',0,1000000),('x1e6',1000000,0),('xy1e6',1000000,1000000)]
ho = []
for i, (n, fx, fy) in enumerate(CASES):
    P = [(200,150),(320,150),(320,250),(200,250),(200,150)]
    if fy: P += [(260,150),(260,fy),(260,150)]
    if fx: P += [(260,200),(fx,200),(260,200)]
    L = sum(math.dist(a, b) for a, b in zip(P, P[1:]))
    ho.append(f"200,150,{3000+2000*i},2,0,L|" + '|'.join(f'{x}:{y}' for x, y in P[1:]) + f',1,{L:.4f}')
ho.append(f'100,100,{3000+2000*len(CASES)},1,0')
# Ordinary notes from 18000 on (beat 500 ms, kiai from 24000): a stack of circles at one moment, a combo, a slider with ticks and
# repeats, a spinner, and a circle and a slider together.
ho += ['100,100,18000,5,0','400,100,18000,1,0','256,300,18000,1,0', '100,200,18500,5,0','180,200,18750,1,0','260,200,19000,1,0',
       '100,150,19500,6,0,B|200:50|300:250|400:150,3,280', '256,192,22500,12,0,23800', '120,120,24500,5,0','300,250,24500,2,0,L|440:250,2,140','256,60,25000,1,0']
with wave.open(os.path.join(out, 'audio.wav'), 'wb') as w:
    w.setnchannels(1); w.setsampwidth(2); w.setframerate(22050); w.writeframes(b'\0\0' * 22050 * 30)
# A skin to test with: yellow slider border, dark red track, green square notes.
import zlib, struct
def png(path, n, px):
    raw = b''.join(b'\0' + b''.join(bytes(px(x, y)) for x in range(n)) for y in range(n))
    def part(t, d): return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    open(path, 'wb').write(b'\x89PNG\r\n\x1a\n' + part(b'IHDR', struct.pack('>IIBBBBB', n, n, 8, 6, 0, 0, 0)) + part(b'IDAT', zlib.compress(raw)) + part(b'IEND', b''))
skin = os.path.join(out, 'skin'); os.makedirs(skin, exist_ok=True)
png(os.path.join(skin, 'hitcircle.png'), 128, lambda x, y: (255, 255, 255, 255 if 12 < x < 116 and 12 < y < 116 else 0))
open(os.path.join(skin, 'skin.ini'), 'w').write('[General]\nName: schair test\nAuthor: schair\nVersion: 2.5\n\n[Colours]\nSliderBorder: 255,230,0\nSliderTrackOverride: 120,0,0\n')
open(os.path.join(out, 'chart.osu'), 'w', newline='\r\n').write(f"""osu file format v14

[General]
AudioFilename: audio.wav
Mode: 0

[Metadata]
Title:lazer ruleset test
Artist:schair
Creator:schair
Version:synthetic
BeatmapID:0
BeatmapSetID:-1

[Difficulty]
HPDrainRate:5
CircleSize:4
OverallDifficulty:5
ApproachRate:9
SliderMultiplier:1.4
SliderTickRate:1

[TimingPoints]
0,0.02,4,2,0,60,1,0
17500,500,4,2,0,60,1,0
24000,500,4,2,0,60,1,1

[Colours]
Combo1 : 255,120,40
Combo2 : 60,220,90
Combo3 : 200,80,255

[HitObjects]
""" + '\n'.join(ho) + '\n')
