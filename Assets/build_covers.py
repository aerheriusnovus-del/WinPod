"""Render four original sound-inspired covers. No runtime drawing or external assets."""
from math import sin, cos, hypot, atan2, exp, pi
from pathlib import Path
import struct
import zlib

SIZE = 320
DEST = Path(__file__).parent / "Covers"
DEST.mkdir(exist_ok=True)

def gradient(colors, t):
    t = min(1.0, max(0.0, t)) * (len(colors) - 1)
    i = min(int(t), len(colors) - 2)
    return [a + (b-a)*(t-i) for a,b in zip(colors[i], colors[i+1])]

def artwork(preset, x, y):
    if preset == 120:
        # Diagonal ribbons curling away from the top-right corner.
        v = x*.91 + y*.68 + .17*sin(3.4*y-1.9*x)
        phase = (v*3.1) % 1
        return gradient([(107,24,80),(220,31,76),(255,77,63),(255,153,96),(255,82,95)],phase**.75)
    if preset == 180:
        # An offset stack of violet, pearl and cobalt record grooves.
        radius = hypot((x-.80)*.85, (y-.13)*1.15)
        phase = (radius*3.05+.09*sin(4*y))%1
        return gradient([(48,39,119),(96,74,190),(160,136,225),(194,184,249),(91,77,175)],phase)
    if preset == 200:
        # Folded jade waves with a highlight on each crest.
        phase=(y*1.95+.60*sin(x*3.4+y*1.7)+.41*x)%1
        return gradient([(5,70,74),(11,114,112),(53,161,143),(137,209,169),(221,238,173)],phase**.8)
    # Closely spaced blue contours around a quiet center.
    r=hypot((x-.21)*1.05,y-.26)
    phase=(r*2.85+.12*sin(atan2(y-.26,x-.21)*3+r*3))%1
    return gradient([(36,53,112),(40,84,144),(59,128,180),(118,183,210),(167,210,231)],phase)

def block(tag, data):
    return struct.pack(">I",len(data))+tag+data+struct.pack(">I",zlib.crc32(tag+data)&0xffffffff)

for preset in [120,180,200,300]:
    rows = bytearray()
    for j in range(SIZE):
        rows.append(0)
        y=j/(SIZE-1)
        for i in range(SIZE):
            color=artwork(preset,i/(SIZE-1),y)
            # Soft bottom scrim keeps the live XAML labels readable on every cover.
            shade=1-.57*max(0,(y-.34)/.66)**1.05
            rows.extend(max(0,min(255,round(c*shade))) for c in color)
    data=b"\x89PNG\r\n\x1a\n"+block(b"IHDR",struct.pack(">2I5B",SIZE,SIZE,8,2,0,0,0))
    (DEST/f"{preset}.png").write_bytes(data+block(b"IDAT",zlib.compress(rows,9))+block(b"IEND",b""))
