# Draws the README headings and download buttons as SVGs, in the app's pixel font and amber screen look.
import os
G = {
 "A":"01110 10001 10001 11111 10001 10001 10001","B":"11110 10001 10001 11110 10001 10001 11110","C":"01110 10001 10000 10000 10001 10001 01110",
 "D":"11110 10001 10001 10001 10001 10001 11110","E":"11111 10000 10000 11110 10000 10000 11111","F":"11111 10000 10000 11110 10000 10000 10000",
 "G":"01110 10001 10000 10111 10001 10001 01111","H":"10001 10001 10001 11111 10001 10001 10001","I":"01110 00100 00100 00100 00100 00100 01110",
 "K":"10001 10010 10100 11000 10100 10010 10001","L":"10000 10000 10000 10000 10000 10000 11111","M":"10001 11011 10101 10101 10001 10001 10001",
 "N":"10001 11001 10101 10011 10001 10001 10001","O":"01110 10001 10001 10001 10001 10001 01110","P":"11110 10001 10001 11110 10000 10000 10000",
 "R":"11110 10001 10001 11110 10100 10010 10001","S":"01111 10000 10000 01110 00001 00001 11110","T":"11111 00100 00100 00100 00100 00100 00100",
 "U":"10001 10001 10001 10001 10001 10001 01110","V":"10001 10001 10001 10001 10001 01010 00100","W":"10001 10001 10001 10101 10101 11011 10001",
 "X":"10001 10001 01010 00100 01010 10001 10001","Y":"10001 10001 01010 00100 00100 00100 00100",".":"00000 00000 00000 00000 00000 01100 01100"," ":" ".join(["00000"] * 7)}
AMBER, INK = "#f07a0f", "#140900"

def text(s, x, y, p, col):
    out = []
    for ch in s:
        for j, row in enumerate(G[ch].split()):
            i = 0
            while i < 5:                       # merge neighbouring pixels into one rectangle
                n = i
                while n < 5 and row[n] == "1": n += 1
                if n > i: out.append(f"M{x + i * p} {y + j * p}h{(n - i) * p}v{p}h-{(n - i) * p}z")
                i = max(n, i + 1)
        x += 6 * p
    return f'<path fill="{col}" d="{"".join(out)}"/>'

def width(s, p): return (len(s) * 6 - 1) * p

def screen(name, w, h, body, bg, line):
    svg = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{w}" height="{h}" viewBox="0 0 {w} {h}" shape-rendering="crispEdges">'
           f'<defs><pattern id="s" width="6" height="6" patternUnits="userSpaceOnUse"><path fill="#000" opacity=".16" d="M0 4h6v2H0z"/></pattern></defs>'
           f'<path fill="{line}" d="M4 0h{w - 8}v4h4v{h - 8}h-4v4H4v-4H0V4h4z"/><path fill="{bg}" d="M8 4h{w - 16}v4h4v{h - 16}h-4v4H8v-4H4V8h4z"/>'
           f'{body}<path fill="url(#s)" d="M4 4h{w - 8}v{h - 8}H4z"/></svg>')
    open(os.path.join(os.path.dirname(os.path.abspath(__file__)), name + ".svg"), "w", newline="\n").write(svg)

def heading(name, s):   # dark bar, amber text, dotted footer like the app's tiles
    w, h = 880, 60
    dots = "".join(f"M{x} 46h4v4h-4z" for x in range(24 + width(s, 4) + 24, w - 20, 12))
    screen("h-" + name, w, h, text(s, 24, 16, 4, AMBER) + f'<path fill="{AMBER}" opacity=".55" d="{dots}"/>', INK, AMBER)

def button(name, top, bottom):
    w, h = 280, 92
    screen("b-" + name, w, h, text(top, (w - width(top, 4)) // 2, 20, 4, INK) + text(bottom, (w - width(bottom, 2)) // 2, 62, 2, INK), AMBER, INK)

for n, s in {"download": "DOWNLOAD", "need": "WHAT YOU NEED", "windows": "SET UP WINDOWS", "mac": "SET UP MAC", "use": "HOW TO USE IT",
             "themes": "FOUR THEMES", "uninstall": "UNINSTALL", "build": "BUILD IT", "credits": "CREDITS"}.items(): heading(n, s)
button("windows", "WINDOWS", "DOWNLOAD .EXE"); button("mac", "MAC", "DOWNLOAD .DMG"); button("guide", "GUIDE", "PICTURES .PDF")
