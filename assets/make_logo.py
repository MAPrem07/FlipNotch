# Draws the FlipNotch logo: one screen split between two computers, with the notch on top.
# Writes logo.png and FlipNotch.ico next to this file; mac/build_dmg.py uses png() for the Mac icon.
import os, struct, zlib

ART = ["................",
       "................",
       ".OOOOOCCCCOOOOO.",
       ".OOOOOCCCCDDDDO.",
       ".OOOOOOODDDDDDO.",
       ".OOODOOODDODDDO.",
       ".OODDOOODDOODDO.",
       ".ODDDOOODDOOODO.",
       ".OODDOOODDOODDO.",
       ".OOODOOODDODDDO.",
       ".OOOOOOODDDDDDO.",
       ".OOOOOOOOOOOOOO.",
       "......OOOO......",
       "....OOOOOOOO....",
       "................",
       "................"]
COL = {"O": (255, 154, 46), "D": (24, 14, 6), "C": (255, 240, 220), ".": (24, 14, 6)}

def png(size, margin=0.0):
    m = round(size * margin); inner = size - 2 * m
    cell = max(1, inner // 16 if size <= 48 else int(inner * .9) // 16)
    off = (size - 16 * cell) // 2; r = inner * .22
    rows = []
    for y in range(size):
        row = bytearray([0])
        for x in range(size):
            dx = max(m + r - x - .5, x + .5 - (size - m - r), 0); dy = max(m + r - y - .5, y + .5 - (size - m - r), 0)
            a = max(0, min(1, r - (dx * dx + dy * dy) ** .5 + .5)) if m <= x < size - m and m <= y < size - m else 0
            cx, cy = (x - off) // cell, (y - off) // cell
            row += bytes(COL[ART[cy][cx] if 0 <= cx < 16 and 0 <= cy < 16 else "."]) + bytes([round(a * 255)])
        rows.append(bytes(row))
    def chunk(t, d): return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"".join(rows), 9)) + chunk(b"IEND", b""))

if __name__ == "__main__":
    here = os.path.dirname(os.path.abspath(__file__))
    assert all(len(r) == 16 for r in ART) and len(ART) == 16
    open(os.path.join(here, "logo.png"), "wb").write(png(512))
    sizes = [16, 32, 48, 256]; imgs = [png(s) for s in sizes]; pos = 6 + 16 * len(sizes)
    ico = struct.pack("<HHH", 0, 1, len(sizes))
    for s, p in zip(sizes, imgs):
        ico += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(p), pos); pos += len(p)
    open(os.path.join(here, "FlipNotch.ico"), "wb").write(ico + b"".join(imgs))
