# Builds "FlipNotch.dmg" on Windows: FlipNotch.app + an Applications shortcut to drag it onto.
# shortcut: the image is ISO 9660 + Rock Ridge (keeps the exec bit and the symlink), which macOS mounts
# as a read-only disk; build with hdiutil on a Mac if you need a compressed UDIF / custom window background.
# Needs: pip install pycdlib
import io, os, struct, sys
import pycdlib

HERE = os.path.dirname(os.path.abspath(__file__))
DIST = os.path.join(HERE, "..", "dist"); os.makedirs(DIST, exist_ok=True)
sys.path.insert(0, os.path.join(HERE, "..", "assets"))
from make_logo import png
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(DIST, "FlipNotch.dmg")

def icns():
    body = b"".join(t + struct.pack(">I", len(p) + 8) + p for t, p in ((b"ic07", png(128, .09)), (b"ic08", png(256, .09)), (b"ic09", png(512, .09))))
    return b"icns" + struct.pack(">I", len(body) + 8) + body

PLIST = b"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>FlipNotch</string>
  <key>CFBundleDisplayName</key><string>FlipNotch</string>
  <key>CFBundleIdentifier</key><string>local.flipnotch.mac</string>
  <key>CFBundleExecutable</key><string>FlipNotch</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSArchitecturePriority</key><array><string>arm64</string></array>
</dict></plist>
"""

README = b"""FLIPNOTCH FOR MAC (Apple Silicon, macOS 12 or newer)

1. Drag "FlipNotch" onto "Applications".
2. Once: open Terminal and run
      brew install m1ddc
   (No Homebrew? Get it from brew.sh first.)
3. Open FlipNotch from Applications. macOS blocks it the first time:
   - macOS 15 or newer: System Settings > Privacy & Security > scroll down > "Open Anyway".
   - older macOS: right-click the app > Open > Open.
4. Choose the socket the PC is plugged into, then click PC or Mac.

Chose the wrong socket? In Terminal run
      rm ~/.flipnotch-inputs
and open FlipNotch again.
"""

sh = open(os.path.join(HERE, "FlipNotch.sh"), "rb").read().replace(b"\r\n", b"\n")
assert sh.startswith(b"#!/bin/bash\n") and b"\r" not in sh
icon = icns(); assert icon[:4] == b"icns" and struct.unpack(">I", icon[4:8])[0] == len(icon)

iso = pycdlib.PyCdlib()
iso.new(interchange_level=4, rock_ridge="1.09", joliet=3, vol_ident="FlipNotch")
def d(p, rr): iso.add_directory(p, rr_name=rr, joliet_path=p)
def f(data, p, rr, mode): iso.add_fp(io.BytesIO(data), len(data), p, rr_name=rr, joliet_path=p, file_mode=mode)
d("/FLIPNOTCH.APP", "FlipNotch.app")
d("/FLIPNOTCH.APP/CONTENTS", "Contents")
d("/FLIPNOTCH.APP/CONTENTS/MACOS", "MacOS")
d("/FLIPNOTCH.APP/CONTENTS/RESOURCES", "Resources")
f(PLIST, "/FLIPNOTCH.APP/CONTENTS/INFO.PLIST;1", "Info.plist", 0o100644)
f(b"APPL????", "/FLIPNOTCH.APP/CONTENTS/PKGINFO.;1", "PkgInfo", 0o100644)
f(sh, "/FLIPNOTCH.APP/CONTENTS/MACOS/FLIPNOTCH.;1", "FlipNotch", 0o100755)
f(icon, "/FLIPNOTCH.APP/CONTENTS/RESOURCES/APPICON.ICNS;1", "AppIcon.icns", 0o100644)
f(README, "/READ_ME.TXT;1", "Read me.txt", 0o100644)
iso.add_symlink("/APPLICATIONS.;1", rr_symlink_name="Applications", rr_path="/Applications", joliet_path="/Applications")
iso.write(OUT); iso.close()

# self-check: reopen and confirm names, exec bit and symlink survived
chk = pycdlib.PyCdlib(); chk.open(OUT)
rec = chk.get_record(rr_path="/FlipNotch.app/Contents/MacOS/FlipNotch")
assert rec.rock_ridge.get_file_mode() & 0o111, "exec bit lost"
assert chk.get_record(rr_path="/Applications").rock_ridge.symlink_path() == b"/Applications"
chk.close()
print("built", OUT, os.path.getsize(OUT), "bytes")
