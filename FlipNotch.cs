// FlipNotch: a hidden retro-CRT notch at the top of the screen that flips the monitor input
// between PC and Mac over DDC/CI, plus a settings page (brightness, contrast, theme, night mode, monitor),
// and a tray icon. Build: build.ps1 (C# 5 compiler that ships with Windows).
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
using Microsoft.Win32;

[assembly: AssemblyTitle("FlipNotch")]
[assembly: AssemblyProduct("FlipNotch")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Program {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static void Main() {
        bool first;
        using (var m = new Mutex(true, "FlipNotch", out first)) {
            if (!first) return; // already running
            SetProcessDPIAware();
            Notch.SelfCheck();
            Application.Run(new Notch());
        }
    }
}

// One physical monitor and what we know about it.
class Mon {
    public IntPtr h; public string name;
    public uint pc, mac;                 // VCP 0x60 input codes for each side
    public int cur;                      // 0 pc, 1 mac
    public bool answers;                 // false: the cable, adapter or dock blocks monitor control
    public List<int> inputs = new List<int>();   // input codes the monitor itself reports
    public int bright = -1, con = -1;    // percent, -1 = unknown
    public int dayBright = -1;           // brightness to restore in the morning; -1 = not dimmed now
    public int maxB = 100, maxC = 100;   // the monitor's own scale
    public volatile int wantB = -1, wantC = -1;   // pending writes for the background writer
}

static class Ddc {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PM { public IntPtr h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string d; }
    delegate bool EnumProc(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumProc cb, IntPtr data);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr h, out uint n);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr h, uint n, [Out] PM[] a);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint cur, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint val);
    [DllImport("dxva2.dll")] static extern bool GetCapabilitiesStringLength(IntPtr h, out uint len);
    [DllImport("dxva2.dll", CharSet = CharSet.Ansi)] static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr h, StringBuilder s, uint len);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, PM[] a);
    public static readonly object gate = new object();   // DDC is slow and not reentrant
    static readonly List<PM[]> held = new List<PM[]>();

    public static List<KeyValuePair<IntPtr, string>> Enumerate() {
        lock (gate) {
            Release();
            var mons = new List<IntPtr>();
            EnumProc cb = (h, a, b, c) => { mons.Add(h); return true; };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            var r = new List<KeyValuePair<IntPtr, string>>();
            foreach (var m in mons) {
                uint n;
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(m, out n) || n == 0) continue;
                var arr = new PM[n];
                if (!GetPhysicalMonitorsFromHMONITOR(m, n, arr)) continue;
                held.Add(arr);
                foreach (var p in arr) r.Add(new KeyValuePair<IntPtr, string>(p.h, p.d));
            }
            return r;
        }
    }
    public static void Release() { lock (gate) { foreach (var a in held) DestroyPhysicalMonitors((uint)a.Length, a); held.Clear(); } }
    public static int Get(IntPtr h, byte code) { int mx = 0; return Get(h, code, ref mx); }
    // Adapters, docks and long cables drop single messages, so every command gets three tries.
    static bool Try(Func<bool> f) { for (int i = 0; ; i++) { if (f()) return true; if (i == 2) return false; Thread.Sleep(50); } }
    static int Get(IntPtr h, byte code, ref int max) {
        lock (gate) {
            uint c = 0, mx = 0;
            if (!Try(() => GetVCPFeatureAndVCPFeatureReply(h, code, IntPtr.Zero, out c, out mx))) return -1;
            if ((mx & 0xFFFF) > 0) max = (int)(mx & 0xFFFF);
            return (int)(c & 0xFFFF);
        }
    }
    public static int GetPct(IntPtr h, byte code, ref int max) {
        int v = Get(h, code, ref max);
        return v < 0 ? -1 : Math.Min(100, (int)Math.Round(v * 100.0 / max));
    }
    public static bool SetPct(IntPtr h, byte code, int pct, int max) { return Set(h, code, (uint)Math.Round(pct * max / 100.0)); }
    public static bool Set(IntPtr h, byte code, uint v) {
        lock (gate) return Try(() => SetVCPFeature(h, code, v));
    }
    public static string Caps(IntPtr h) {
        lock (gate) {
            uint len = 0;
            if (!Try(() => GetCapabilitiesStringLength(h, out len)) || len == 0) return "";
            var sb = new StringBuilder((int)len + 1);
            return Try(() => CapabilitiesRequestAndCapabilitiesReply(h, sb, len)) ? sb.ToString() : "";
        }
    }
}

// key=value file in %APPDATA%\FlipNotch; locked because monitor detection reads it off the UI thread
static class Cfg {
    static readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlipNotch");
    static readonly string file = Path.Combine(dir, "settings.ini");
    static readonly Dictionary<string, string> d = new Dictionary<string, string>();
    public static readonly bool FirstRun = !File.Exists(file);
    static Cfg() {
        try { foreach (var l in File.ReadAllLines(file)) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1); } } catch { }
    }
    public static string Get(string k, string def) { string v; lock (d) return d.TryGetValue(k, out v) ? v : def; }
    public static int GetInt(string k, int def) { int v; return int.TryParse(Get(k, ""), out v) ? v : def; }
    public static void Set(string k, object v) { lock (d) d[k] = Convert.ToString(v); }
    public static void Save() {
        var lines = new List<string>();
        lock (d) foreach (var kv in d) lines.Add(kv.Key + "=" + kv.Value);
        try { Directory.CreateDirectory(dir); File.WriteAllLines(file, lines.ToArray()); } catch { }
    }
}

class Notch : Form {
    static readonly IntPtr NOMON = new IntPtr(-1);   // 0 is a valid physical-monitor handle, so "no monitor" must be something else

    // ---- pixel art (logical pixels) ----
    const int W = 86, H = 41, TW = 31, TH = 37, TY = 2;
    static readonly int[] TX = { 2, 53 }, OFFX = { 3, 6 }, OFFY = { 4, 2 }, KX = { 39, 44 };
    static readonly string[] LABEL = { "PC", "MAC" };
    static readonly Dictionary<char, string> F = new Dictionary<char, string> {
        {'P',"11110100011000111110100001000010000"},{'C',"01110100011000010000100001000101110"},{'M',"10001110111010110101100011000110001"},
        {'A',"01110100011000111111100011000110001"},{'S',"01111100001000001110000010000111110"},{'I',"01110001000010000100001000010001110"},
        {'T',"11111001000010000100001000010000100"},{'N',"10001110011010110011100011000110001"},{'O',"01110100011000110001100011000101110"},
        {'K',"10001100101010011000101001001010001"},{'L',"10000100001000010000100001000011111"},{'E',"11111100001000011110100001000011111"},
        {'F',"11111100001000011110100001000010000"},{'-',"00000000000000011111000000000000000"},
        {'0',"01110100011001110101110011000101110"},{'1',"00100011000010000100001000010001110"},{'2',"01110100010000100010001000100011111"},
        {'3',"11110000010000101110000010000111110"},{'4',"00010001100101010010111110001000010"},{'5',"11111100001111000001000011000101110"},
        {'6',"00110010001000011110100011000101110"},{'7',"11111000010001000100010000100001000"},{'8',"01110100011000101110100011000101110"},
        {'9',"01110100011000101111000010001001100"},{' ',"00000000000000000000000000000000000"}};
    static readonly Dictionary<string, string[]> ICON = new Dictionary<string, string[]> {
        {"sun", new[]{"...1...",".1...1.","..111..","1.111.1","..111..",".1...1.","...1..."}},
        {"con", new[]{"..111..",".1.111.","1..1111","1..1111","1..1111",".1.111.","..111.."}},
        {"moon",new[]{".111.","11...","1....","1....","1....","11...",".111."}},
        {"gear",new[]{"..1.1..",".11111.","111.111",".1...1.","111.111",".11111.","..1.1.."}},
        {"mon", new[]{"1111111","1.....1","1.....1","1111111","...1...",".11111."}},
        {"left",new[]{"..1",".11","111",".11","..1"}}, {"right",new[]{"1..","11.","111","11.","1.."}},
        {"swap",new[]{".1......","11111111",".1......","......1.","11111111","......1."}}};
    static readonly string[][] LOGO = {
        new[]{
        "..................KKKKKKK",".............KKKKKGGGGGGK","K.K.KK.KK.KKKRRRRKGGGGGGK","..........KRRRRRRKGGGGGGK",
        "R.R.RR.RR.KRRRRRRKGGGGGGK","..........KRRRRRRKGGGGGGK","R.R.RR.RR.KRRRRRRKGGGGGGK","..........KRRRRRRKKKKKKKK",
        "..........KRRKKKKKYYYYYYK","K.K.KK.KK.KKKBBBBKYYYYYYK","..........KBBBBBBKYYYYYYK","B.B.BB.BB.KBBBBBBKYYYYYYK",
        "..........KBBBBBBKYYYYYYK","B.B.BB.BB.KBBBBBBKYYYYYYK","..........KBBBBBBKKKKKKKK","..........KBBKKKKK.......",
        "K.K.KK.KK.KKK............"},
        new[]{
        "...........gg.....","..........ggg.....",".........ggg......",".........gg.......","....gggg...gggg...",
        "..gggggggggggggg..",".ggggggggggggggg..","yyyyyyyyyyyyyyy...","yyyyyyyyyyyyyy....","yyyyyyyyyyyyy.....",
        "oooooooooooo......","oooooooooooo......","oooooooooooo......","rrrrrrrrrrrrr.....","rrrrrrrrrrrrrr....",
        "rrrrrrrrrrrrrrrr..",".pppppppppppppppp.",".ppppppppppppppp..","..ppppppppppppp...","..bbbbbbbbbbbbb...",
        "...bbbbb..bbbbb...","....bbb....bbb...."}};
    static readonly Dictionary<char, int> COL = new Dictionary<char, int> {
        {'R',0xF0562A},{'G',0x4CAF50},{'B',0x1572C4},{'Y',0xFFC21A},
        {'g',0x61BB46},{'y',0xFDB827},{'o',0xF5821F},{'r',0xE03A3E},{'p',0x963D97},{'b',0x009DDC}};
    // themes: screen BG, ink ON, glow
    static readonly string[] TNAME = { "Amber LCD", "Green phosphor", "Game Boy", "IBM paper white" };
    static readonly int[,] THEME = { { 0xF07A0F, 0x140900, 0xFF8A1A }, { 0x061A0B, 0x5DFF6A, 0x3DFF5A }, { 0x9BBC0F, 0x0F380F, 0xC4E04A }, { 0xDCDCD0, 0x16161A, 0xFFFFFF } };
    int theme, BG, ON, GLOW;
    // settings page layout
    const int FX = 15, FLEN = 46, TROW = 23, TROWH = 16;
    static readonly int[] FROW = { 2, 12 };       // bright, contrast
    // hover / hit ids
    const int Z_NONE = -1, Z_PC = 0, Z_MAC = 1, Z_SW = 2, Z_GEAR = 3, Z_BRIGHT = 10, Z_CON = 11, Z_THEME = 12, Z_NIGHT = 13, Z_MON = 14, Z_MONL = 15, Z_MONR = 16, Z_BACK = 17;

    public static void SelfCheck() {
        foreach (var l in LOGO) foreach (var r in l) if (r.Length != l[0].Length) throw new Exception("logo rows uneven");
        foreach (var g in F.Values) if (g.Length != 35) throw new Exception("glyph size");
        foreach (var ic in ICON.Values) foreach (var r in ic) if (r.Length != ic[0].Length) throw new Exception("icon rows uneven");
        if (TX[1] + TW > W || TY + TH > H || TROW + TROWH > H) throw new Exception("layout overflow");
    }

    // ---- device-pixel geometry ----
    readonly int S, cw, ch, padT, padX, padB, notchW, notchH, ear, rad, gpad, WW, WH, nx, lineH;
    readonly double k;
    readonly int[] stat, old, fb, post, bloom, wb, order;
    readonly byte[][] noise; readonly int nw;
    readonly Random rnd = new Random();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly AutoResetEvent writeKick = new AutoResetEvent(false);
    IntPtr memDC, dib, bits;

    // ---- state ----
    List<Mon> mons = new List<Mon>(); int mi;
    Mon M { get { return mons[mi]; } }
    int hover = Z_NONE, state, drag = Z_NONE, pickSeq; // state: 0 hidden, 1 open, 2 closing
    bool settings, nightMode, hotkeysOk, detected;
    double swAt = -1e9, dissAt = -1e9, kFrom = KX[0], kTo = KX[0], onAt, closeAt, leaveAt = -1, last, slideP, lineOp, lastPick = -1e9, nextNight;
    string statusText; double statusUntil; bool statusBlink; int revertTo = -1;
    bool dirty = true; readonly bool[] keyDown = new bool[4];
    Point lastCursor; double lastMove; int nightJobs; readonly object loadLock = new object();

    public Notch() {
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96.0;
        S = Math.Max(2, (int)Math.Round(3 * k));
        double u = S / 3.0;
        cw = W * S; ch = H * S;
        padT = (int)Math.Round(3 * u); padX = (int)Math.Round(5 * u); padB = padX;
        notchW = cw + 2 * padX; notchH = ch + padT + padB;
        ear = (int)Math.Round(8 * u); rad = (int)Math.Round(5 * u); gpad = (int)Math.Round(24 * u);
        lineH = Math.Max(2, (int)Math.Round(2 * u));
        WW = notchW + 2 * gpad; WH = notchH + gpad; nx = gpad;
        stat = new int[cw * ch]; old = new int[cw * ch]; fb = new int[cw * ch]; post = new int[cw * ch]; bloom = new int[cw * ch];
        wb = new int[WW * WH];
        order = new int[W * H];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        for (int i = order.Length - 1; i > 0; i--) { int j = rnd.Next(i + 1); int t = order[i]; order[i] = order[j]; order[j] = t; }
        nw = (cw + 1) / 2;
        noise = new byte[4][];
        for (int f = 0; f < 4; f++) { noise[f] = new byte[nw * ((ch + 1) / 2)]; rnd.NextBytes(noise[f]); }

        theme = Math.Max(0, Math.Min(3, Cfg.GetInt("theme", 0)));
        nightMode = Cfg.Get("night", "1") == "1";
        ApplyTheme(theme);
        mons.Add(NoMonitor());   // until Detect() answers: talking to a monitor takes seconds, so never on the UI thread

        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual;
        PlaceWindow();
        SystemEvents.DisplaySettingsChanged += DisplayChanged;

        BuildMenu();
        tray.ContextMenuStrip = menu; tray.Text = "FlipNotch"; tray.Visible = true;
        tray.Icon = TrayIcon();

        PaintStatic();
        timer.Interval = 15; timer.Tick += Tick;
        var wt = new Thread(Writer) { IsBackground = true }; wt.Start();
    }

    void PlaceWindow() {
        var scr = Screen.PrimaryScreen.Bounds;
        Bounds = new Rectangle(scr.X + (scr.Width - WW) / 2, scr.Y, WW, WH);
    }

    // ---------- monitors ----------
    void DisplayChanged(object s, EventArgs e) { UI(delegate { PlaceWindow(); LoadAsync(); }); }
    void LoadAsync() { ThreadPool.QueueUserWorkItem(delegate { Detect(-1); }); }
    static Mon NoMonitor() { return new Mon { h = NOMON, pc = (uint)Cfg.GetInt("mon0.pc", 0x11), mac = (uint)Cfg.GetInt("mon0.mac", 0x0F) }; }

    // input codes in the monitor's capabilities string, e.g. "60(01 11)"
    public static List<int> Inputs(string caps) {
        var r = new List<int>();
        var m = System.Text.RegularExpressions.Regex.Match(caps, @"\b60\s*\(([0-9A-Fa-f ]+)\)");
        foreach (var t in m.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) {
            int c; if (int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out c) && c > 0 && c < 256 && !r.Contains(c)) r.Add(c);
        }
        return r;
    }

    // Background threads only. side >= 0 marks that side as the one being switched to.
    List<Mon> Detect(int side) {
        lock (loadLock) {
            var list = new List<Mon>();
            var found = Ddc.Enumerate();
            for (int i = 0; i < found.Count; i++) {
                var m = new Mon { h = found[i].Key, name = found[i].Value };
                string p = "mon" + i + ".";
                int now = Ddc.Get(m.h, 0x60); now = now > 0 && (now & 0xFF) > 0 ? now & 0xFF : -1;
                int pc = Cfg.GetInt(p + "pc", -1), mac = Cfg.GetInt(p + "mac", -1);
                string known = Cfg.Get(p + "inputs", "");
                if (known == "" && now > 0) { known = string.Join(" ", Inputs(Ddc.Caps(m.h))); if (known != "") Cfg.Set(p + "inputs", known); }
                foreach (var t in known.Split(' ')) { int c; if (int.TryParse(t, out c)) m.inputs.Add(c); }
                m.answers = now > 0 || Ddc.Get(m.h, 0x10) >= 0;
                if (pc < 0 || mac < 0 || pc == mac) {   // first time: PC = the input showing now, Mac = the other supported input
                    int other = now > 0 ? m.inputs.Find(c => c != now) : 0;   // 0 = none
                    pc = now > 0 ? now : 0x11;
                    mac = other > 0 ? other : pc == 0x11 ? 0x0F : 0x11;
                    if (other > 0) { Cfg.Set(p + "pc", pc); Cfg.Set(p + "mac", mac); }   // save only a real answer, never a guess
                }
                m.pc = (uint)pc; m.mac = (uint)mac; m.cur = now == mac ? 1 : 0;
                list.Add(m);
            }
            // no DDC monitor right now (e.g. mid input change): keep the UI usable with the saved inputs; Pick re-opens it
            if (list.Count == 0) list.Add(NoMonitor());
            if (side >= 0) list[Math.Min(mi, list.Count - 1)].cur = side;
            UI(delegate {
                detected = true; mons = list; mi = Math.Min(mi, mons.Count - 1); kFrom = kTo = KX[M.cur];
                for (int i = 0; i < mons.Count; i++) { mons[i].dayBright = Cfg.GetInt("mon" + i + ".day", -1); ReadLevelsAsync(mons[i]); }
                Cfg.Save(); nextNight = 0; PaintStatic(); dirty = true;
            });
            return list;
        }
    }
    void ReadLevelsAsync(Mon m) {
        ThreadPool.QueueUserWorkItem(delegate {
            int b = Ddc.GetPct(m.h, 0x10, ref m.maxB), c = Ddc.GetPct(m.h, 0x12, ref m.maxC);
            UI(delegate {
                if (b >= 0 && m.wantB < 0) m.bright = b;
                if (c >= 0 && m.wantC < 0) m.con = c;
                PaintStatic(); dirty = true;
            });
        });
    }
    void ReadInputAsync() {
        var m = M;
        ThreadPool.QueueUserWorkItem(delegate {
            int v = Ddc.Get(m.h, 0x60);
            if (v < 0) return;
            int side = (uint)(v & 0xFF) == m.pc ? 0 : (uint)(v & 0xFF) == m.mac ? 1 : -1;
            if (side >= 0) UI(delegate { if (m == M && clock.Elapsed.TotalMilliseconds - lastPick > 3000) Pick(side, false); });
        });
    }
    // background writer: brightness/contrast drags send only the latest value
    void Writer() {
        while (true) {
            writeKick.WaitOne();
            foreach (var m in mons.ToArray()) {
                int b = m.wantB; if (b >= 0) { m.wantB = -1; Ddc.SetPct(m.h, 0x10, b, m.maxB); }
                int c = m.wantC; if (c >= 0) { m.wantC = -1; Ddc.SetPct(m.h, 0x12, c, m.maxC); }
            }
        }
    }
    void SetLevel(Mon m, bool brightness, int v) {
        v = Math.Max(0, Math.Min(100, v));
        if (brightness) { if (m.bright == v) return; m.bright = v; m.wantB = v; } else { if (m.con == v) return; m.con = v; m.wantC = v; }
        writeKick.Set(); PaintStatic(); dirty = true;
    }
    void UI(MethodInvoker a) { try { if (!IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }

    // ---------- night mode: dim to 30% from 21:00 to 07:00 ----------
    void CheckNight(double now) {
        if (now < nextNight) return;
        if (nightJobs > 0) { nextNight = now + 500; return; }
        nextNight = now + 30000;
        int hr = DateTime.Now.Hour;
        bool night = nightMode && (hr >= 21 || hr < 7);
        for (int i = 0; i < mons.Count; i++) {
            var m = mons[i]; string key = "mon" + i + ".day"; int day = m.dayBright;
            if (m.h == NOMON || night == (day >= 0)) continue;
            nightJobs++;
            ThreadPool.QueueUserWorkItem(delegate {
                if (night) day = Ddc.GetPct(m.h, 0x10, ref m.maxB);
                int target = night ? Math.Min(day, 30) : day;
                bool ok = day >= 0 && Ddc.SetPct(m.h, 0x10, target, m.maxB);
                UI(delegate {
                    nightJobs--;
                    if (!ok) return;   // monitor asleep or busy: state unchanged, so it is tried again in 30 s
                    m.dayBright = night ? day : -1; m.bright = target;
                    Cfg.Set(key, m.dayBright); Cfg.Save(); PaintStatic(); dirty = true;
                });
            });
        }
    }

    // ---------- tray + menu ----------
    ToolStripMenuItem miNight, miStart; ToolStripMenuItem[] miTheme = new ToolStripMenuItem[4], miInput = new ToolStripMenuItem[2]; ToolStripItem miKeys;
    ToolStripItem miBlocked;
    // MCCS standard names; 27 is what most USB-C monitors use although it is not in the standard
    static readonly int[] COMMON = { 17, 18, 15, 16, 27, 1, 3 };
    static string InputName(int c) {
        switch (c) {
            case 1: return "VGA"; case 2: return "VGA 2"; case 3: return "DVI"; case 4: return "DVI 2";
            case 5: case 6: return "Composite " + (c - 4); case 7: case 8: return "S-Video " + (c - 6);
            case 9: case 10: case 11: return "TV tuner " + (c - 8); case 12: case 13: case 14: return "Component " + (c - 11);
            case 15: case 16: return "DisplayPort " + (c - 14); case 17: case 18: return "HDMI " + (c - 16); case 27: return "USB-C";
            default: return "Other input (code " + c + ")";
        }
    }
    const string RUNKEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string RunCmd { get { return "\"" + Application.ExecutablePath + "\""; } }
    void BuildMenu() {
        menu.Items.Add("Switch to PC", null, delegate { Pick(0, true); });
        menu.Items.Add("Switch to Mac", null, delegate { Pick(1, true); });
        menu.Items.Add(new ToolStripSeparator());
        var th = new ToolStripMenuItem("Theme");
        for (int i = 0; i < 4; i++) { int t = i; miTheme[i] = new ToolStripMenuItem(TNAME[i], null, delegate { SetTheme(t); }); th.DropDownItems.Add(miTheme[i]); }
        menu.Items.Add(th);
        for (int s = 0; s < 2; s++) {
            miInput[s] = new ToolStripMenuItem(s == 0 ? "PC is plugged into" : "Mac is plugged into");
            menu.Items.Add(miInput[s]);
        }
        miNight = new ToolStripMenuItem("Dim at night (21:00-07:00, 30%)", null, delegate { ToggleNight(); });
        menu.Items.Add(miNight);
        miStart = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
        menu.Items.Add(miStart);
        menu.Items.Add(new ToolStripSeparator());
        miBlocked = menu.Items.Add("This cable or dock blocks monitor control"); miBlocked.Enabled = false;
        miKeys = menu.Items.Add(""); miKeys.Enabled = false;
        menu.Items.Add("Exit", null, delegate { Close(); });
        menu.Opening += delegate { SyncMenu(); };
        SyncMenu();
    }
    void SyncMenu() {
        for (int i = 0; i < 4; i++) miTheme[i].Checked = i == theme;
        miNight.Checked = nightMode;
        miKeys.Text = hotkeysOk ? "Ctrl+Alt+P = PC    Ctrl+Alt+M = Mac" : "Shortcuts are in use by another app";
        miBlocked.Visible = detected && !M.answers;
        for (int s = 0; s < 2; s++) {   // the monitor's own inputs first, then the common ones it didn't mention
            int side = s; uint cur = s == 0 ? M.pc : M.mac; var codes = new List<int>(M.inputs);
            foreach (int c in COMMON) if (!codes.Contains(c)) codes.Add(c);
            if (!codes.Contains((int)cur)) codes.Insert(0, (int)cur);
            var items = miInput[s].DropDownItems; items.Clear();
            for (int i = 0; i < codes.Count; i++) {
                if (i == M.inputs.Count && i > 0) items.Add(new ToolStripSeparator());
                uint code = (uint)codes[i];
                items.Add(new ToolStripMenuItem(InputName(codes[i]), null, delegate { SetInput(side, code); }) { Checked = code == cur });
            }
        }
        using (var rk = Registry.CurrentUser.OpenSubKey(RUNKEY)) miStart.Checked = rk != null && rk.GetValue("FlipNotch") as string == RunCmd;
    }
    void ToggleStartup() {
        using (var rk = Registry.CurrentUser.CreateSubKey(RUNKEY)) {
            if (rk.GetValue("FlipNotch") as string == RunCmd) rk.DeleteValue("FlipNotch");
            else rk.SetValue("FlipNotch", RunCmd);
        }
        SyncMenu();
    }
    void SetInput(int side, uint code) {
        var m = M; uint was = side == 0 ? m.pc : m.mac;
        if (side == 0) { if (m.mac == code) m.mac = was; m.pc = code; } else { if (m.pc == code) m.pc = was; m.mac = code; }
        Cfg.Set("mon" + mi + ".pc", m.pc); Cfg.Set("mon" + mi + ".mac", m.mac); Cfg.Save();
    }
    void ToggleNight() {
        nightMode = !nightMode; Cfg.Set("night", nightMode ? 1 : 0); Cfg.Save();
        nextNight = 0; CheckNight(clock.Elapsed.TotalMilliseconds);
        if (settings) Freeze();
        PaintStatic(); dirty = true; SyncMenu();
    }
    void ApplyTheme(int t) { theme = t; BG = THEME[t, 0]; ON = THEME[t, 1]; GLOW = THEME[t, 2]; }
    void SetTheme(int t) {
        if (settings) Freeze();
        ApplyTheme(t); Cfg.Set("theme", t); Cfg.Save();
        PaintStatic(); dirty = true; SyncMenu();
        var oldIcon = tray.Icon; tray.Icon = TrayIcon(); if (oldIcon != null) DestroyIcon(oldIcon.Handle);
    }
    Icon TrayIcon() {
        // the logo from assets\make_logo.py in the theme's colours: O screen, D ink, C notch
        string[] ic = { "OOOOOOCCCCOOOOOO", "OOOOOOCCCCDDDDDO", "OOOOOOOODDDDDDDO", "OOOODOOODDDODDDO", "OOODDOOODDDOODDO", "OODDDOOODDDOOODO",
                        "OOODDOOODDDOODDO", "OOOODOOODDDODDDO", "OOOOOOOODDDDDDDO", "OOOOOOOOOOOOOOOO", ".....OOOOOO.....", "...OOOOOOOOOO..." };
        int sz = SystemInformation.SmallIconSize.Width, p = Math.Max(1, sz / 16);
        int screen = theme == 1 ? ON : BG, ink = theme == 1 ? BG : ON;   // green theme is light on dark
        using (var bmp = new Bitmap(16 * p, 16 * p)) {
            using (var g = Graphics.FromImage(bmp))
                for (int y = 0; y < ic.Length; y++) for (int x = 0; x < 16; x++) if (ic[y][x] != '.')
                    using (var b = new SolidBrush(Color.FromArgb(255, Color.FromArgb(ic[y][x] == 'O' ? screen : ic[y][x] == 'D' ? ink : 0xFFF0DC)))) g.FillRectangle(b, x * p, (y + 2) * p, p, p);
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
    // ---------- window plumbing ----------
    protected override CreateParams CreateParams {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x8000000 | 0x8; return cp; } // layered, toolwindow, noactivate, topmost
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = WW, biHeight = -WH, biPlanes = 1, biBitCount = 32 };
        memDC = CreateCompatibleDC(IntPtr.Zero);
        dib = CreateDIBSection(memDC, ref bi, 0, out bits, IntPtr.Zero, 0);
        SelectObject(memDC, dib);
        bool p = RegisterHotKey(Handle, 1, 0x4003, 'P'), q = RegisterHotKey(Handle, 2, 0x4003, 'M'); // Ctrl+Alt, no repeat
        hotkeysOk = p && q;
        timer.Start();
        LoadAsync();
        if (Cfg.FirstRun) tray.ShowBalloonTip(10000, "FlipNotch is running", "Move the mouse to the top centre of the screen. Right-click this icon for settings.", ToolTipIcon.Info);
    }
    protected override void OnFormClosed(FormClosedEventArgs e) {
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        timer.Stop(); tray.Visible = false; tray.Dispose();
        UnregisterHotKey(Handle, 1); UnregisterHotKey(Handle, 2);
        DeleteDC(memDC); DeleteObject(dib); Ddc.Release();
        base.OnFormClosed(e);
    }
    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x312) Pick(m.WParam.ToInt32() == 1 ? 0 : 1, true);
        base.WndProc(ref m);
    }

    // ---------- switching ----------
    void Freeze() { Array.Copy(stat, old, stat.Length); dissAt = clock.Elapsed.TotalMilliseconds; }
    void GoPage(bool toSettings) {
        if (settings == toSettings) return;
        Freeze(); settings = toSettings; hover = Z_NONE;
        if (settings) ReadLevelsAsync(M);
        PaintStatic(); dirty = true;
    }
    void Pick(int side, bool send) {
        var m = M;
        if (side == m.cur && !send) return;
        double now = clock.Elapsed.TotalMilliseconds; int prev = m.cur;
        if (side != m.cur) {
            if (!settings) Freeze();
            double kk = Math.Min(1, (now - swAt) / 260);
            kFrom = kFrom + (kTo - kFrom) * (1 - Math.Pow(1 - kk, 3)); kTo = KX[side]; swAt = now;
            m.cur = side; PaintStatic(); dirty = true;
        }
        if (!send) return;
        lastPick = now;
        int seq = ++pickSeq;
        statusText = LABEL[side]; statusUntil = now + 1300; statusBlink = true; revertTo = -1;
        uint code = side == 0 ? m.pc : m.mac;
        ThreadPool.QueueUserWorkItem(delegate {
            bool ok = Ddc.Set(m.h, 0x60, code);
            // handle went stale (the input change made Windows drop/re-detect the monitor): re-open it fresh and retry
            for (int tries = 0; tries < 3 && !ok; tries++) {
                Thread.Sleep(tries * 700);
                var list = Detect(side);
                m = list[Math.Min(mi, list.Count - 1)]; code = side == 0 ? m.pc : m.mac;
                ok = Ddc.Set(m.h, 0x60, code);
            }
            Thread.Sleep(1200);
            int v = Ddc.Get(m.h, 0x60);
            if (ok && v >= 0 && (uint)(v & 0xFF) != code && seq == pickSeq) {   // some monitors miss the first request
                Ddc.Set(m.h, 0x60, code); Thread.Sleep(1200); v = Ddc.Get(m.h, 0x60);
            }
            UI(delegate {
                if (seq != pickSeq || m != M) return;   // a newer switch superseded this one
                if (!ok) { statusText = "FAIL"; if (prev != side) revertTo = prev; }
                else if (v < 0) statusText = "SENT";    // monitor can't report back; assume it worked
                else if ((uint)(v & 0xFF) == code) statusText = "OK";
                else { statusText = "FAIL"; uint got = (uint)(v & 0xFF); revertTo = got == m.pc ? 0 : got == m.mac ? 1 : 1 - side; }
                statusUntil = clock.Elapsed.TotalMilliseconds + 1500; statusBlink = false; dirty = true;
            });
        });
    }

    static readonly string[] TILES1 = { "theme", "night", "back" }, TILES2 = { "theme", "night", "mon", "back" };
    string[] Tiles() { return mons.Count > 1 ? TILES2 : TILES1; }
    Rectangle TileRect(int i) { int n = Tiles().Length, w = (82 - (n - 1) * 2) / n; return new Rectangle(2 + i * (w + 2), TROW, w, TROWH); }
    int TileZone(string t) { return t == "theme" ? Z_THEME : t == "night" ? Z_NIGHT : t == "mon" ? Z_MON : Z_BACK; }

    int Zone(int lx, int ly) {   // lx/ly in canvas pixels
        int x = lx / S, y = ly / S;
        if (lx < 0 || ly < 0 || lx >= cw || ly >= ch) return Z_NONE;
        if (!settings) { if (x >= 35 && x <= 52 && y < 13) return Z_GEAR; return x < 35 ? Z_PC : x > 52 ? Z_MAC : Z_SW; }
        if (y < 11) return Z_BRIGHT;
        if (y < TROW - 1) return Z_CON;
        var t = Tiles();
        for (int i = 0; i < t.Length; i++) {
            var r = TileRect(i);
            if (x >= r.X && x < r.Right) return t[i] == "mon" ? (x < r.X + r.Width / 2 ? Z_MONL : Z_MONR) : TileZone(t[i]);
        }
        return Z_NONE;
    }
    int FaderValue(int lx) { return Math.Max(0, Math.Min(100, (int)Math.Round(((double)lx / S - FX - 1) / (FLEN - 3) * 20) * 5)); }

    protected override void OnMouseDown(MouseEventArgs e) {
        if (state != 1) return;
        if (e.Button == MouseButtons.Right) { menu.Show(Cursor.Position); return; }
        if (e.Button != MouseButtons.Left) return;
        int lx = e.X - nx - padX, ly = e.Y - SlideY() - padT, z = Zone(lx, ly);
        var m = M;
        if (z == Z_PC || z == Z_MAC) Pick(z, true);
        else if (z == Z_SW) Pick(1 - m.cur, true);
        else if (z == Z_GEAR) GoPage(true);
        else if (z == Z_BACK) GoPage(false);
        else if (z == Z_BRIGHT || z == Z_CON) { drag = z; SetLevel(m, z == Z_BRIGHT, FaderValue(lx)); }
        else if (z == Z_THEME) SetTheme((theme + 1) % 4);
        else if (z == Z_NIGHT) ToggleNight();
        else if (z == Z_MONL || z == Z_MONR) {
            Freeze(); mi = (mi + (z == Z_MONR ? 1 : mons.Count - 1)) % mons.Count;
            kFrom = kTo = KX[M.cur]; ReadLevelsAsync(M); PaintStatic(); dirty = true;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        if (drag != Z_NONE) SetLevel(M, drag == Z_BRIGHT, FaderValue(e.X - nx - padX));
    }
    protected override void OnMouseUp(MouseEventArgs e) { drag = Z_NONE; }
    protected override void OnMouseCaptureChanged(EventArgs e) { drag = Z_NONE; }
    protected override void OnMouseWheel(MouseEventArgs e) {
        if (state != 1 || (hover != Z_BRIGHT && hover != Z_CON)) return;
        var m = M; int cur = hover == Z_BRIGHT ? m.bright : m.con; if (cur < 0) cur = 50;
        SetLevel(m, hover == Z_BRIGHT, cur + (e.Delta > 0 ? 5 : -5));
    }

    static double EaseBack(double p) { const double c = 0.8; double q = p - 1; return 1 + (c + 1) * q * q * q + c * q * q; }
    int SlideY() { return -(int)Math.Round(notchH * 1.05 * (1 - EaseBack(slideP))); }

    void Open(double now) { state = 1; onAt = now; leaveAt = -1; lineOp = 0; dirty = true; ReadInputAsync(); }

    void Tick(object sender, EventArgs e) {
        double now = clock.Elapsed.TotalMilliseconds, dt = Math.Min(50, now - last); last = now;
        CheckNight(now);
        Point c = Cursor.Position;
        if (c != lastCursor) { lastCursor = c; lastMove = now; }
        int lx0 = Left + nx, lx1 = lx0 + notchW;
        bool inZone = c.Y - Top < Math.Max(6, 2 * S) && c.X >= lx0 && c.X <= lx1;
        bool inNotch = c.X >= lx0 - ear && c.X <= lx1 + ear && c.Y >= Top && c.Y < Top + SlideY() + notchH;

        if (state == 0) {
            int dx = Math.Max(Math.Max(lx0 - c.X, c.X - lx1), 0), dy = c.Y - Top;
            double op = Math.Max(0, 1 - Math.Sqrt(dx * dx + dy * dy) / (140 * k));
            if (Math.Abs(op - lineOp) > 0.01 || (op == 0 && lineOp != 0)) { lineOp = op; dirty = true; }
            if (inZone) Open(now);
        } else if (state == 1) {
            slideP = Math.Min(1, slideP + dt / 220);
            if (inZone || inNotch || drag != Z_NONE || menu.Visible) leaveAt = -1;
            else if (leaveAt < 0) leaveAt = now;
            else if (now - leaveAt > 300) { state = 2; closeAt = now; }
            hover = inNotch && slideP >= 1 ? Zone(c.X - lx0 - padX, c.Y - Top - SlideY() - padT) : Z_NONE;
            Keys(inNotch && !settings && slideP >= 1 && now - lastMove < 2000);
        } else {
            hover = Z_NONE;
            if (inZone) Open(now);
            else if (now - closeAt > 160) {
                slideP = Math.Max(0, slideP - dt / 220);
                if (slideP <= 0) { state = 0; dirty = true; if (settings) { settings = false; PaintStatic(); } }
            }
        }
        if (state != 0 || dirty) { Render(now); dirty = false; }
        // full speed only while something moves: 60 fps animating, 30 fps open, 16 checks/s when the mouse is elsewhere
        bool still = state == 1 && slideP >= 1 && now - Math.Max(onAt, Math.Max(dissAt, swAt)) > 400 && drag == Z_NONE;
        int want = state == 0 && lineOp == 0 ? 60 : still ? 30 : 15;
        if (timer.Interval != want) timer.Interval = want;
    }

    // arrow keys / space / enter while the mouse is being used on the open notch (rising edge only).
    // A mouse merely parked there must not turn typing in another app into a switch.
    static readonly int[] VK = { 0x25, 0x27, 0x20, 0x0D };
    void Keys(bool act) {
        for (int i = 0; i < 4; i++) {
            bool d = (GetAsyncKeyState(VK[i]) & 0x8000) != 0;
            if (act && d && !keyDown[i]) Pick(i == 0 ? 0 : i == 1 ? 1 : 1 - M.cur, true);
            keyDown[i] = d;
        }
    }

    // ---------- drawing helpers (logical pixels) ----------
    static int Mix(int a, int b, double t) {
        int r = (int)(((a >> 16) & 255) * (1 - t) + ((b >> 16) & 255) * t);
        int g = (int)(((a >> 8) & 255) * (1 - t) + ((b >> 8) & 255) * t);
        int bl = (int)((a & 255) * (1 - t) + (b & 255) * t);
        return (r << 16) | (g << 8) | bl;
    }
    void Fill(int[] buf, int x, int y, int w, int h, int col) {
        int x0 = Math.Max(0, x), y0 = Math.Max(0, y), x1 = Math.Min(cw, x + w), y1 = Math.Min(ch, y + h);
        for (int yy = y0; yy < y1; yy++) for (int xx = x0; xx < x1; xx++) buf[yy * cw + xx] = col;
    }
    void L(int[] b, int x, int y, int w, int h, int col) { Fill(b, x * S, y * S, w * S, h * S, col); }
    void Pill(int[] b, int x, int y, int w, int h, int col) { L(b, x + 1, y, w - 2, h, col); L(b, x, y + 1, w, h - 2, col); }
    void Bits(int[] b, string[] rows, int x, int y, int col) { for (int j = 0; j < rows.Length; j++) for (int i = 0; i < rows[j].Length; i++) if (rows[j][i] == '1') L(b, x + i, y + j, 1, 1, col); }
    void Label(int[] b, string s, int x, int y, int col) {
        foreach (char chr in s) { string g; if (!F.TryGetValue(chr, out g)) g = F[' ']; for (int i = 0; i < 35; i++) if (g[i] == '1') L(b, x + i % 5, y + i / 5, 1, 1, col); x += 6; }
    }
    static int Tw(string s) { return s.Length * 6 - 1; }
    void Marching(int[] b, int x0, int y0, int w, int h, int ph) {
        for (int i = 0; i < 2 * (w + h); i++) if ((i + ph) % 4 < 2) {
            int x, y;
            if (i < w) { x = x0 + i; y = y0; }
            else if (i < w + h) { x = x0 + w - 1; y = y0 + i - w; }
            else if (i < 2 * w + h) { x = x0 + w - 1 - (i - w - h); y = y0 + h - 1; }
            else { x = x0; y = y0 + h - 1 - (i - 2 * w - h); }
            L(b, x, y, 1, 1, ON);
        }
    }

    // ---------- static layer ----------
    void PaintStatic() {
        L(stat, 0, 0, W, H, BG);
        if (settings) PaintSettings(); else PaintMain();
        Blur(stat, bloom, cw, ch, (int)Math.Round(4 * k));
    }
    void PaintMain() {
        int cur = M.cur;
        for (int n = 0; n < 2; n++) {
            bool on = n == cur; int x = TX[n], fg = on ? BG : ON;
            Pill(stat, x, TY, TW, TH, ON); if (!on) Pill(stat, x + 1, TY + 1, TW - 2, TH - 2, BG);
            for (int i = x + 3; i < x + TW - 3; i += 2) L(stat, i, TY + TH - 2, 1, 1, fg);
            var lg = LOGO[n]; int ox = x + OFFX[n], oy = TY + OFFY[n];
            for (int j = 0; j < lg.Length; j++) for (int i = 0; i < lg[j].Length; i++) {
                char ck = lg[j][i]; if (ck == '.') continue;
                int col = ck == 'K' ? (on ? BG : ON) : COL[ck];
                L(stat, ox + i, oy + j, 1, 1, on ? col : Mix(col, ON, .5));
            }
            Label(stat, LABEL[n], x + ((TW - Tw(LABEL[n])) >> 1), TY + 27, fg);
        }
        Bits(stat, ICON["gear"], 41, 3, ON);
        Pill(stat, 37, 15, 14, 9, ON); Pill(stat, 38, 16, 12, 7, BG);
        for (int x = 40; x < 49; x += 2) L(stat, x, 19, 1, 1, ON);
        Bits(stat, ICON["swap"], 40, 27, ON);
    }
    void Fader(int which, string icon, int val) {
        int y = FROW[which], mid = y + 4, kx = FX + (int)Math.Round(Math.Max(0, val) / 100.0 * (FLEN - 3));
        Pill(stat, 2, y, 82, 9, ON); Pill(stat, 3, y + 1, 80, 7, BG);
        Pill(stat, 2, y, 11, 9, ON); Bits(stat, ICON[icon], 4, y + 1, BG);
        Pill(stat, 64, y, 20, 9, ON); string v = val < 0 ? "--" : val.ToString(); Label(stat, v, 82 - Tw(v), y + 1, BG);
        for (int x = FX; x < FX + FLEN; x++) if (x >= kx && x % 2 == 0) L(stat, x, mid, 1, 1, Mix(BG, ON, .45));
        if (kx > FX) L(stat, FX, mid - 1, kx - FX, 3, ON);
        Pill(stat, kx, y + 1, 3, 7, ON); L(stat, kx + 1, y + 3, 1, 3, BG);
    }
    void PaintSettings() {
        var m = M;
        Fader(0, "sun", m.bright); Fader(1, "con", m.con);
        var t = Tiles();
        for (int i = 0; i < t.Length; i++) {
            var r = TileRect(i); bool inv = t[i] == "back"; int fg = inv ? BG : ON, cx = r.X + (r.Width >> 1);
            Pill(stat, r.X, r.Y, r.Width, r.Height, ON); if (!inv) Pill(stat, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2, BG);
            for (int x = r.X + 3; x < r.Right - 3; x += 2) L(stat, x, r.Bottom - 2, 1, 1, fg);
            if (t[i] == "theme") for (int q = 0; q < 4; q++) {
                int sx = cx - 6 + (q % 2) * 7, sy = r.Y + 2 + (q / 2) * 5;
                Pill(stat, sx, sy, 6, 4, THEME[q, 1]); L(stat, sx + 1, sy + 1, 4, 2, THEME[q, 0]);
                if (q == theme) L(stat, sx + 2, sy + 1, 2, 2, THEME[q, 1]);
            }
            if (t[i] == "night") {
                Bits(stat, ICON["moon"], cx - 2, r.Y + 2, fg); int sy = r.Y + 10;
                Pill(stat, cx - 5, sy, 11, 5, fg); Pill(stat, cx - 4, sy + 1, 9, 3, nightMode ? fg : BG);
                Pill(stat, nightMode ? cx + 1 : cx - 4, sy + 1, 4, 3, nightMode ? BG : fg);
            }
            if (t[i] == "mon") {
                Bits(stat, ICON["mon"], cx - 3, r.Y + 2, fg); Bits(stat, ICON["left"], cx - 7, r.Y + 9, fg);
                Label(stat, ((mi + 1) % 10).ToString(), cx - 2, r.Y + 8, fg); Bits(stat, ICON["right"], cx + 5, r.Y + 9, fg);
            }
            if (inv) {
                var a = ICON["left"];
                for (int j = 0; j < a.Length; j++) for (int q = 0; q < 3; q++) if (a[j][q] == '1') L(stat, cx - 5 + q * 2, r.Y + 2 + j * 2, 2, 2, fg);
                L(stat, cx + 1, r.Y + 6, 5, 2, fg);
            }
        }
    }
    static void Blur(int[] src, int[] dst, int w, int h, int r) {
        var tmp = new int[w * h];
        Pass(src, tmp, w, h, r, true); Pass(tmp, dst, w, h, r, false);
        Pass(dst, tmp, w, h, r, true); Pass(tmp, dst, w, h, r, false);
    }
    static void Pass(int[] s, int[] d, int w, int h, int r, bool horiz) {
        int n = horiz ? w : h, lines = horiz ? h : w;
        for (int l = 0; l < lines; l++) {
            int sr = 0, sg = 0, sb = 0, cnt = 0;
            for (int i = 0; i <= r && i < n; i++) { int c = s[horiz ? l * w + i : i * w + l]; sr += (c >> 16) & 255; sg += (c >> 8) & 255; sb += c & 255; cnt++; }
            for (int i = 0; i < n; i++) {
                d[horiz ? l * w + i : i * w + l] = ((sr / cnt) << 16) | ((sg / cnt) << 8) | (sb / cnt);
                int o = i - r, a = i + r + 1;
                if (o >= 0) { int c = s[horiz ? l * w + o : o * w + l]; sr -= (c >> 16) & 255; sg -= (c >> 8) & 255; sb -= c & 255; cnt--; }
                if (a < n) { int c = s[horiz ? l * w + a : a * w + l]; sr += (c >> 16) & 255; sg += (c >> 8) & 255; sb += c & 255; cnt++; }
            }
        }
    }

    // ---------- per-frame ----------
    void ComposeCrt(double now) {
        double tt = now / 1000; int ph = (int)(tt * 12) % 4;
        Array.Copy(stat, fb, stat.Length);
        double dp = (now - dissAt) / 220;     // pixel dissolve after a switch / page change
        if (dp < 1) for (int i = (int)(dp * order.Length); i < order.Length; i++) {
            int c = order[i], x0 = (c % W) * S, y0 = (c / W) * S;
            for (int y = y0; y < y0 + S; y++) Array.Copy(old, y * cw + x0, fb, y * cw + x0, S);
        }
        var m = M;
        if (!settings) {
            double kk = Math.Min(1, (now - swAt) / 260), e = 1 - Math.Pow(1 - kk, 3);
            int nudge = hover == Z_SW && kk >= 1 ? (m.cur == 0 ? S : -S) : 0;
            int kx = (int)((kFrom + (kTo - kFrom) * e) * S) + nudge;
            Fill(fb, kx, 17 * S, 5 * S, 5 * S, ON); Fill(fb, kx + S, 16 * S, 3 * S, 7 * S, ON);
            Fill(fb, kx + S, 18 * S, S, 3 * S, BG); Fill(fb, kx + 3 * S, 18 * S, S, 3 * S, BG);
            int tgt = hover == Z_SW ? 1 - m.cur : hover;
            if ((tgt == Z_PC || tgt == Z_MAC) && tgt != m.cur) Marching(fb, TX[tgt] + 1, TY + 1, TW - 2, TH - 2, ph);
            if (hover == Z_GEAR) Marching(fb, 39, 1, 11, 11, ph);
            // switch feedback on the active tile's label
            if (statusText != null && now < statusUntil) {
                int x = TX[m.cur], ly = TY + 27;
                L(fb, x + 2, ly - 1, TW - 4, 9, ON);
                if (!(statusBlink && ((int)(now / 250)) % 2 == 1)) Label(fb, statusText, x + ((TW - Tw(statusText)) >> 1), ly, BG);
            } else if (statusText != null) {
                statusText = null;
                if (revertTo >= 0) { int r = revertTo; revertTo = -1; Pick(r, false); Array.Copy(stat, fb, stat.Length); }
            }
            var lg = LOGO[m.cur]; int ox = TX[m.cur] + OFFX[m.cur], oy = TY + OFFY[m.cur];
            double sp = (tt % 2.4) / 2.4 * 52 - 12;       // diagonal shine across the active logo
            for (int j = 0; j < lg.Length; j++) for (int i = 0; i < lg[j].Length; i++) {
                double d = i + j - sp;
                if (lg[j][i] != '.' && d >= 0 && d < 2.5)
                    for (int y = (oy + j) * S; y < (oy + j + 1) * S; y++) for (int x = (ox + i) * S; x < (ox + i + 1) * S; x++) fb[y * cw + x] = Mix(fb[y * cw + x], 0xFFFFFF, .4);
            }
        } else {
            if (hover == Z_BRIGHT || hover == Z_CON) Marching(fb, 1, FROW[hover - Z_BRIGHT] - 1, 84, 11, ph);
            var t = Tiles();
            for (int i = 0; i < t.Length; i++) {
                int z = TileZone(t[i]);
                if (hover == z || (z == Z_MON && (hover == Z_MONL || hover == Z_MONR))) { var r = TileRect(i); Marching(fb, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2, ph); }
            }
        }

        // CRT post: bloom + red/cyan fringe (screen), scanlines, rolling band, grain (overlay), flicker
        int jit = (int)Math.Round((rnd.NextDouble() < .03 ? 2 : 1) * k);
        int scanP = Math.Max(3, (int)Math.Round(3 * k));
        double cyc = (now % 3300) / 3300, fl = cyc > .31 && cyc < .33 ? .92 : cyc > .71 && cyc < .73 ? .96 : 1;
        double bandTop = ((now % 4500) / 4500 * 1.25 - .25) * ch, bandH = .25 * ch;
        byte[] nz = noise[(int)(now / 80) % 4];
        for (int y = 0; y < ch; y++) {
            bool scan = y % scanP == scanP - 1;
            double bp = (y - bandTop) / bandH, band = bp >= 0 && bp < 1 ? .08 * (1 - Math.Abs(bp * 2 - 1)) : 0;
            for (int x = 0; x < cw; x++) {
                int i = y * cw + x, c = fb[i], bl = bloom[i];
                int cr = fb[y * cw + Math.Min(cw - 1, x + jit)], cc = fb[y * cw + Math.Max(0, x - jit)];
                double r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
                r = Scr(r, (bl >> 16) & 255, .35); g = Scr(g, (bl >> 8) & 255, .35); b = Scr(b, bl & 255, .35);
                r = Scr(r, (cr >> 16) & 255, .22); g = Scr(g, (cc >> 8) & 255, .22); b = Scr(b, cc & 255, .22);
                if (scan) { r *= .67; g *= .67; b *= .67; }
                if (band > 0) { r += (255 - r) * band; g += (255 - g) * band; b += (255 - b) * band; }
                double n = nz[(y >> 1) * nw + (x >> 1)];
                r = Ovl(r, n); g = Ovl(g, n); b = Ovl(b, n);
                post[i] = ((int)(r * fl) << 16) | ((int)(g * fl) << 8) | (int)(b * fl);
            }
        }
    }
    static double Scr(double a, double b, double al) { return a + (255 - a) * b / 255 * al; }
    static double Ovl(double a, double n) { double o = a < 128 ? 2 * a * n / 255 : 255 - 2 * (255 - a) * (255 - n) / 255; return a + (o - a) * .06; }

    void Put(int x, int y, int rgb, double a) {
        if (x < 0 || y < 0 || x >= WW || y >= WH || a <= 0) return;
        if (a > 1) a = 1;
        int A = (int)(a * 255);
        wb[y * WW + x] = (A << 24) | ((((rgb >> 16) & 255) * A / 255) << 16) | ((((rgb >> 8) & 255) * A / 255) << 8) | ((rgb & 255) * A / 255);
    }

    void DrawLine(double now) {
        int gl = (int)Math.Round(20 * k);
        double xs = nx - .25 * notchW + 1.5 * notchW * ((now % 1600) / 1600);
        for (int y = 0; y < gl; y++) for (int x = nx - gl; x < nx + notchW + gl; x++) {
            int dx = Math.Max(Math.Max(nx - x, x - (nx + notchW - 1)), 0), dy = Math.Max(0, y - (lineH - 1));
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d == 0) { double m = Math.Exp(-Math.Pow((x - xs) / (.08 * notchW), 2)); Put(x, y, Mix(GLOW, 0xFFF0E0, m * .7), lineOp); }
            else Put(x, y, GLOW, lineOp * Math.Min(1, .9 * Math.Exp(-d / (3 * k)) + .4 * Math.Exp(-d / (8 * k))));
        }
    }

    void DrawNotch(double now) {
        int sy = SlideY();
        double sx = 1, sYs = 1, br = 1, glowK = 1;   // CRT power on/off
        if (state == 1) {
            double t = Math.Min(1, (now - onAt) / 380);
            if (t < .35) { double q = t / .35; sx = .15 + .85 * q; sYs = .02; br = 4 - q; glowK = 0; }
            else { double q = 1 - Math.Pow(1 - (t - .35) / .65, 3); sYs = .02 + .98 * q; br = 3 - 2 * q; glowK = q; }
        } else if (state == 2) {
            double t = Math.Min(1, (now - closeAt) / 160);
            if (t < .6) { double q = t / .6; sYs = 1 - .98 * q; br = 1 + 2 * q; glowK = 1 - q; }
            else { double q = (t - .6) / .4; sx = 1 - q; sYs = .02; br = 3 + q; glowK = 0; }
        }
        double ccx = padX + cw / 2.0, ccy = padT + ch / 2.0;
        for (int y = 0; y < notchH; y++) {
            int wy = sy + y; if (wy < 0 || wy >= WH) continue;
            for (int x = -ear; x < notchW + ear; x++) {
                int wx = nx + x;
                if (x < 0 || x >= notchW) {   // concave ears melting into the screen edge
                    if (y >= ear) continue;
                    double ex = x < 0 ? x + ear + .5 : x - notchW + .5, ey = ear - (y + .5);
                    double d = x < 0 ? Math.Sqrt(ex * ex + ey * ey) : Math.Sqrt((ear - ex) * (ear - ex) + ey * ey);
                    Put(wx, wy, 0, d - ear + .5);
                    continue;
                }
                double a = 1;   // rounded bottom corners
                if (y >= notchH - rad && (x < rad || x >= notchW - rad)) {
                    double cxr = x < rad ? rad - .5 : notchW - rad - .5, cyr = notchH - rad - .5;
                    double d = Math.Sqrt((x - cxr) * (x - cxr) + (y - cyr) * (y - cyr));
                    a = Math.Max(0, Math.Min(1, rad - d + .5));
                }
                int col = 0;
                int px = x - padX, py = y - padT;
                if (px >= 0 && px < cw && py >= 0 && py < ch) {
                    if (sx > 0) {
                        int u = (int)Math.Floor((x - ccx) / sx + cw / 2.0), v = (int)Math.Floor((y - ccy) / sYs + ch / 2.0);
                        if (u >= 0 && u < cw && v >= 0 && v < ch) {
                            int c = post[v * cw + u];
                            col = (Math.Min(255, (int)(((c >> 16) & 255) * br)) << 16) | (Math.Min(255, (int)(((c >> 8) & 255) * br)) << 8) | Math.Min(255, (int)((c & 255) * br));
                        }
                    }
                } else if (glowK > 0) {   // soft glow around the screen
                    int dx = Math.Max(Math.Max(-px, px - cw + 1), 0), dy = Math.Max(Math.Max(-py, py - ch + 1), 0);
                    col = Mix(0, GLOW, glowK * .6 * Math.Exp(-Math.Sqrt(dx * dx + dy * dy) / (1.5 * k)));
                }
                Put(wx, wy, col, a);
            }
        }
    }

    void Render(double now) {
        Array.Clear(wb, 0, wb.Length);
        if (state == 0) { if (lineOp > 0) DrawLine(now); }
        else { ComposeCrt(now); DrawNotch(now); }
        Marshal.Copy(wb, 0, bits, wb.Length);
        var dst = new PT { x = Left, y = Top }; var src = new PT(); var sz = new SZ { cx = WW, cy = WH };
        var bf = new BLEND { op = 0, flags = 0, alpha = 255, fmt = 1 };
        UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref sz, memDC, ref src, 0, ref bf, 2);
    }

    // ---------- Win32 ----------
    [StructLayout(LayoutKind.Sequential)] struct PT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct SZ { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte op, flags, alpha, fmt; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
}
