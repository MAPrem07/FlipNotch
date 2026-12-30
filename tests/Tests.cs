// Runs the real app code against a fake monitor (see run.ps1), so no real screen is switched or dimmed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Fake {
    public static string Id = "";
    public static bool failRead, failSet; public static int delay, keyDown, flaky, calls, ignoreSets;
    public static uint input = 17, bright = 70, contrast = 50, max = 100;
    public static string caps = "(vcp(10 12 60(0F 11 12) D6))";
    public static DateTime Now = new DateTime(2026, 1, 1, 12, 0, 0);
    public static Point Cursor = new Point(5, 900);
    public static bool Get(byte c, out uint v, out uint m) { Thread.Sleep(delay); m = max; if (flaky > 0 && ++calls % flaky != 0) { v = 0; return false; } v = c == 0x60 ? input : c == 0x10 ? bright : contrast; return !failRead; }
    public static bool Set(byte c, uint v) { Thread.Sleep(delay); if (failSet || flaky > 0 && ++calls % flaky != 0) return false; if (c == 0x60) { if (ignoreSets-- > 0) return true; input = v; } else if (c == 0x10) bright = v; else contrast = v; return true; }
    public static bool Caps(StringBuilder s) { Thread.Sleep(delay); if (failRead) return false; s.Append(caps); return true; }
    public static short Key(int vk) { return (short)(vk == keyDown ? 0x8000 : 0); }
}

static class Tests {
    const BindingFlags BF = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    static Notch n; static bool bad;
    static object F(object o, string f) { return o.GetType().GetField(f, BF).GetValue(o); }
    static void SetF(string f, object v) { typeof(Notch).GetField(f, BF).SetValue(n, v); }
    static object Call(string m, params object[] a) { return typeof(Notch).GetMethod(m, BF).Invoke(n, a); }
    static object M { get { return typeof(Notch).GetProperty("M", BF).GetValue(n, null); } }
    static void Pump(int ms) { var s = Stopwatch.StartNew(); while (s.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(5); } }
    static void Is(string what, object got, object want) { bool ok = Equals(got, want); bad |= !ok; Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what + (ok ? "" : ": got " + got + ", want " + want)); }
    static string dir;
    static void Start(string ini) { if (ini != null) { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "settings.ini"), ini); } n = new Notch(); n.Show(); Pump(600); }
    static string Ini() { return File.ReadAllText(Path.Combine(dir, "settings.ini")); }
    static void OpenNotch() { Fake.Cursor = new Point(Screen.PrimaryScreen.Bounds.X + Screen.PrimaryScreen.Bounds.Width / 2, 1); Pump(700); }
    const string KNOWN = "mon0.pc=17\nmon0.mac=15\nnight=0\n";

    static void Shot(string file, bool settings, int theme) {
        Call("ApplyTheme", theme); SetF("settings", settings); Call("PaintStatic");
        SetF("state", 1); SetF("slideP", 1.0); SetF("onAt", -1e9); SetF("swAt", -1e9); SetF("dissAt", -1e9); SetF("statusText", null); SetF("hover", -1);
        Save(file, 1800.0);
    }
    static void Save(string file, double now) {
        var wb = (int[])F(n, "wb"); Array.Clear(wb, 0, wb.Length);
        Call("ComposeCrt", now); Call("DrawNotch", now);
        int w = (int)F(n, "WW"), h = (int)F(n, "WH");
        using (var b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb)) {
            var d = b.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, b.PixelFormat);
            Marshal.Copy(wb, 0, d.Scan0, wb.Length); b.UnlockBits(d); b.Save(file);
        }
    }

    [STAThread]
    static int Main(string[] a) {
        string t = a[0]; Fake.Id = t + Process.GetCurrentProcess().Id;
        dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FNTest" + Fake.Id);
        try {
            if (t == "night") {
                Start(KNOWN.Replace("night=0", "night=1"));
                Fake.Now = Fake.Now.Date.AddHours(22); SetF("nextNight", 0.0); Pump(500); Is("dims to 30% at night", Fake.bright, 30u);
                Fake.Now = Fake.Now.Date.AddHours(32); SetF("nextNight", 0.0); Pump(500); Is("restores 70% in the morning", Fake.bright, 70u);
            } else if (t == "night-asleep") {
                Fake.failRead = true; Fake.Now = Fake.Now.Date.AddHours(22);
                Start(KNOWN.Replace("night=0", "night=1"));
                Fake.failRead = false; Fake.Now = Fake.Now.Date.AddHours(32); SetF("nextNight", 0.0); Pump(500);
                Is("monitor silent at 21:00: brightness still right in the morning", Fake.bright, 70u);
            } else if (t == "night-dark") {
                Fake.bright = 20; Fake.Now = Fake.Now.Date.AddHours(22);
                Start(KNOWN.Replace("night=0", "night=1")); Pump(300); Is("night mode never makes a darker screen brighter", Fake.bright, 20u);
            } else if (t == "scale") {
                Fake.max = 255; Fake.bright = 128; Start(KNOWN); Is("shows 50% on a 0-255 monitor", F(M, "bright"), 50);
                Call("SetLevel", M, true, 100); Pump(300); Is("100% reaches the monitor's maximum", Fake.bright, 255u);
            } else if (t == "first-run") {
                Start("night=0\n"); string s = Ini(); Is("first run finds PC=17, Mac=15", s.Contains("mon0.pc=17") && s.Contains("mon0.mac=15"), true);
            } else if (t == "first-run-silent") {
                Fake.failRead = true; Start("night=0\n"); Is("silent monitor: no guess is saved", Ini().Contains("mon0.pc"), false);
            } else if (t == "typing") {
                Start(KNOWN); OpenNotch(); Is("notch opens", F(n, "state"), 1);
                Fake.keyDown = 0x27; Pump(150); Fake.keyDown = 0; Is("arrow key switches while the mouse is in use", Fake.input, 15u);
                Pump(2300); Fake.keyDown = 0x25; Pump(200); Fake.keyDown = 0; Pump(100); Is("typing with the mouse parked does not switch", Fake.input, 15u);
            } else if (t == "switch") {
                Start(KNOWN); Call("Pick", 1, true); Pump(1600); Is("switches to the Mac input", Fake.input, 15u); Is("then says OK", F(n, "statusText"), "OK");
                Call("Pick", 0, true); Pump(300); Is("and back to the PC", Fake.input, 17u);
            } else if (t == "weak-cable") {
                Fake.flaky = 3; Start("night=0\n"); Pump(1500); Is("weak cable (2 of 3 messages lost): inputs still found", Ini().Contains("mon0.mac=15"), true);
                Call("Pick", 1, true); Pump(500); Is("weak cable: still switches", Fake.input, 15u);
            } else if (t == "lazy-monitor") {
                Start(KNOWN); Fake.ignoreSets = 1; Call("Pick", 1, true); Pump(3000); Is("monitor that ignores the first request still switches", Fake.input, 15u); Is("lazy monitor ends with OK", F(n, "statusText"), "OK");
            } else if (t == "odd-inputs") {
                Fake.caps = "(vcp(60(0F 11 90)))"; Start(KNOWN); Call("SyncMenu"); var items = ((ToolStripMenuItem[])F(n, "miInput"))[1].DropDownItems;
                Is("unusual input is offered in the menu", items[2].Text, "Other input (code 144)"); Is("no cable warning on a working cable", ((ToolStripItem)F(n, "miBlocked")).Available, false);
            } else if (t == "blocked-cable") {
                Fake.failRead = Fake.failSet = true; Start(KNOWN); Pump(600); Call("SyncMenu"); Is("blocked cable is explained in the menu", ((ToolStripItem)F(n, "miBlocked")).Available, true);
            } else if (t == "switch-fail") {
                Start(KNOWN); Fake.failSet = Fake.failRead = true; Call("Pick", 1, true); Pump(5100);
                Is("rejected switch says FAIL", F(n, "statusText"), "FAIL");
            } else if (t == "close-mid-switch") {
                Start(KNOWN); Fake.failSet = true; Call("Pick", 1, true); Pump(200); n.Close(); n.Dispose(); Thread.Sleep(4000); Is("closing during a failed switch does not crash", true, true);
            } else if (t == "slow-monitor") {
                Fake.delay = 300; var s = Stopwatch.StartNew(); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "settings.ini"), "night=0\n");
                n = new Notch(); n.Show(); Console.WriteLine("      ready after " + s.ElapsedMilliseconds + " ms with a slow monitor"); Is("ready in under a second with a slow monitor", s.ElapsedMilliseconds < 1000, true);
                Pump(3000);
            } else if (t == "cpu-open") {
                Start(KNOWN); OpenNotch(); Pump(1000); var p = Process.GetCurrentProcess(); double c = p.TotalProcessorTime.TotalMilliseconds; Pump(8000); p.Refresh();
                Console.WriteLine("      CPU while open: " + ((p.TotalProcessorTime.TotalMilliseconds - c) / 80).ToString("0.0") + "% of one core");
            } else if (t == "inputs") {
                Start(KNOWN); Call("SetInput", 1, 18u); Is("choosing HDMI 2 for the Mac is saved", Ini().Contains("mon0.mac=18"), true);
                Call("SetInput", 1, 17u); Is("choosing the PC's input for the Mac swaps them", Ini().Contains("mon0.mac=17") && Ini().Contains("mon0.pc=18"), true);
                foreach (var c in new[] { "vcp(60(11 0F))|17 15", "vcp(60 ( 11 12 ))|17 18", "vcp(10 60(01 11 1B 90) 62)|1 17 27 144", "|" }) { var q = c.Split('|'); Is("reads '" + q[0] + "'", string.Join(" ", Notch.Inputs(q[0])), q[1]); }
            } else if (t == "frames") {   // README animation: opens, flips to the Mac and back, closes; 15 frames a second
                Start(KNOWN); Directory.CreateDirectory(a[1]); ((System.Windows.Forms.Timer)F(n, "timer")).Stop();
                foreach (var g in (byte[][])F(n, "noise")) for (int i = 0; i < g.Length; i++) g[i] = 128;   // no grain: keeps the GIF small
                const double T0 = 10000; SetF("state", 1); SetF("onAt", T0);
                for (int f = 0; f < 90; f++) {
                    double ms = f * 1000.0 / 15, now = T0 + ms;
                    if (f == 22 || f == 52) { int side = f == 22 ? 1 : 0; Call("Pick", side, false); SetF("swAt", now); SetF("dissAt", now); SetF("statusText", side == 1 ? "MAC" : "PC"); SetF("statusUntil", now + 900); SetF("statusBlink", true); }
                    if (f == 36 || f == 66) { SetF("statusText", "OK"); SetF("statusUntil", now + 700); SetF("statusBlink", false); }
                    if (f == 80) { SetF("state", 2); SetF("closeAt", now); }
                    SetF("slideP", f < 80 ? Math.Min(1.0, ms / 220) : Math.Max(0.0, 1 - Math.Max(0, (f - 82) * 1000.0 / 15) / 220));
                    Save(Path.Combine(a[1], f.ToString("000") + ".png"), now);
                }
            } else if (t == "shots") {
                Fake.bright = 80; Start(KNOWN); Directory.CreateDirectory(a[1]);
                string[] names = { "amber", "green", "gameboy", "paper" };
                for (int i = 0; i < 4; i++) { Shot(Path.Combine(a[1], "notch-" + names[i] + ".png"), false, i); Shot(Path.Combine(a[1], "settings-" + names[i] + ".png"), true, i); }
                var menu = (ContextMenuStrip)F(n, "menu"); Call("SyncMenu"); menu.Show(new Point(-3000, -3000)); Pump(200);
                using (var b = new Bitmap(menu.Width, menu.Height)) { menu.DrawToBitmap(b, new Rectangle(Point.Empty, menu.Size)); b.Save(Path.Combine(a[1], "tray-menu.png")); }
                var sub = ((ToolStripMenuItem[])F(n, "miInput"))[1]; sub.ShowDropDown(); Pump(150);
                using (var b = new Bitmap(sub.DropDown.Width, sub.DropDown.Height)) { sub.DropDown.DrawToBitmap(b, new Rectangle(Point.Empty, sub.DropDown.Size)); b.Save(Path.Combine(a[1], "tray-sockets.png")); }
                for (int i = 0; i < 4; i++) { Call("ApplyTheme", i); using (var ic = (Icon)Call("TrayIcon")) using (var b = ic.ToBitmap()) b.Save(Path.Combine(a[1], "tray-icon-" + i + ".png")); }
                menu.Close();
            }
        } catch (Exception e) { Console.WriteLine("FAIL  " + t + ": " + e); bad = true; }
        finally { try { if (n != null && !n.IsDisposed) n.Close(); } catch { } if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        return bad ? 1 : 0;
    }
}
