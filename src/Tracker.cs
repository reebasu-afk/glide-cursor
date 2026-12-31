using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace GlideType
{
    /// <summary>What the overlay should show. Written by the tracker, read by the renderer.</summary>
    struct Target
    {
        public bool Visible, Snap;     // Snap: appear at the new place instead of gliding there
        public int X, Y, W, H;
        public int Background;         // colour around the caret, used to hide the app's own caret
        public int BlankTo;            // empty space runs from the caret to this x
        public int BarL, BarR;         // where the app really draws its caret, measured from X
        public bool Reveal;            // the caret is moving into that space, so uncover text as it passes
        public float Scale;
        public int Version;
        public int ShiftX, ShiftY;     // running total of window movement
    }

    /// <summary>Follows the caret on its own thread, so a hung app can never stall the animation.</summary>
    sealed class Tracker
    {
        // Keys that legitimately move the caret straight up or down. Anything else that does so is scrolling.
        static readonly int[] VerticalKeys = { 0x26, 0x28, 0x0D, 0x08, 0x2E, 0x21, 0x22, 0x23, 0x24, 0x01, 0x56, 0x5A, 0x59 };

        readonly object _lock = new object();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly StreamWriter _log;
        Target _t;
        CaretFinder _finder;
        long _queryStart;
        volatile bool _quit;

        public readonly AutoResetEvent Changed = new AutoResetEvent(false);
        public volatile string CurrentApp = "";
        public volatile string LastApp = "";   // last foreground app that was not the Windows shell

        public Tracker(StreamWriter log) { _log = log; }

        public void Start()
        {
            var th = new Thread(Loop) { IsBackground = true, Name = "tracker" };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
        }

        public void Stop() { _quit = true; _wake.Set(); }
        public void Poke() { _wake.Set(); }

        public void FocusChanged()
        {
            CaretFinder f = _finder;
            if (f != null) f.FocusChanged();
            _wake.Set();
        }

        public Target Read()
        {
            // If the app has not answered for a while, treat its caret as gone.
            long q = Interlocked.Read(ref _queryStart);
            lock (_lock)
            {
                Target t = _t;
                if (q != 0 && Stopwatch.GetTimestamp() - q > Stopwatch.Frequency / 4) t.Visible = false;
                return t;
            }
        }

        void Loop()
        {
            _finder = new CaretFinder();
            var sampler = new BackgroundSampler();
            IntPtr lastFg = IntPtr.Zero, lastRoot = IntPtr.Zero;
            RECT lastWin = new RECT();
            int lastMove = 0, lastSeen = 0, lastSample = 0, shrunkAt = 0;
            bool snapNext = true, found = false, missed = false;
            int arrived = 0;

            while (!_quit)
            {
                try
                {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg != lastFg) { lastFg = fg; CurrentApp = NameOf(fg); if (!IsShell(CurrentApp)) LastApp = CurrentApp; snapNext = true; Hide(); missed = false; arrived = Environment.TickCount; }

                Caret c = new Caret();
                found = false;
                if (fg != IntPtr.Zero && Settings.Enabled && !Settings.Excluded.Contains(CurrentApp))
                {
                    Interlocked.Exchange(ref _queryStart, Stopwatch.GetTimestamp());
                    try { found = _finder.Find(fg, out c) && OnTop(fg, c); }
                    finally { Interlocked.Exchange(ref _queryStart, 0); }
                }

                int now = Environment.TickCount;
                if (!found && !missed && fg != IntPtr.Zero && now - arrived > 1500)
                {
                    missed = true;
                    Report.Count(CurrentApp + " (" + Native.ClassOf(fg) + ") no cursor found");
                }
                if (found && lastSeen != 0 && (c.X != _t.X || c.Y != _t.Y)) lastMove = now;
                if (found)
                {
                    RECT win; Native.GetWindowRect(fg, out win);
                    lastSeen = now;
                    Target t;
                    lock (_lock) t = _t;

                    // Dragging a window carries the caret with it rather than making it glide behind.
                    if (fg == lastRoot && (win.L != lastWin.L || win.T != lastWin.T))
                    {
                        int dx = win.L - lastWin.L, dy = win.T - lastWin.T;
                        t.ShiftX += dx; t.ShiftY += dy; t.X += dx; t.Y += dy; t.BlankTo += dx;
                    }
                    lastRoot = fg; lastWin = win;

                    bool moved = !t.Visible || c.X != t.X || c.Y != t.Y || c.H != t.H;
                    if (moved || now - lastSample > (shrunkAt != 0 ? 30 : 100))
                    {
                        int bg = t.Background, blankTo;
                        t.Snap = snapNext || !t.Visible || (c.X == t.X && c.Y != t.Y && !VerticalKeyDown());
                        bool snap = t.Snap;
                        if (moved)
                        {
                            snapNext = false;
                            shrunkAt = 0;
                            // Typing at the end of a line: this spot was seen to be empty a moment ago.
                            t.Reveal = !snap && c.Y == t.Y && c.H == t.H && c.X > t.X && c.X <= t.BlankTo;
                            if (!t.Reveal) t.BlankTo = c.X;
                            t.Visible = true; t.X = c.X; t.Y = c.Y; t.W = c.W; t.H = c.H;
                            t.Scale = Math.Max(1f, Native.GetDpiForWindow(fg) / 96f);
                            sampler.For(fg, c.H, t.Scale);
                            t.Version++;
                            if (snap) { t.Background = bg = sampler.Sample(c, bg, c.X, out blankTo); t.BlankTo = blankTo; }
                            t.BarL = sampler.BarL; t.BarR = sampler.BarR;
                            Publish(t);
                            Report.Count(CurrentApp + " (" + Native.ClassOf(fg) + ") via " + c.Source);
                            Log("{0} {1} {2},{3} {4}x{5}{6}", CurrentApp, c.Source, c.X, c.Y, c.W, c.H, snap ? " snap" : "");
                        }
                        lastSample = now;
                        t.Background = sampler.Sample(c, bg, t.Reveal && moved ? t.BlankTo : c.X, out blankTo);
                        t.BarL = sampler.BarL; t.BarR = sampler.BarR;
                        if (blankTo >= t.BlankTo) { t.BlankTo = blankTo; shrunkAt = 0; }
                        else if (shrunkAt == 0) shrunkAt = now;
                        // Text showed up ahead of a resting caret (a suggestion, say), so uncover it. The short
                        // wait tells this apart from a letter just typed, whose caret move is still on its way.
                        else if (now - shrunkAt >= 30) { t.BlankTo = blankTo; shrunkAt = 0; }
                        Publish(t);
                    }
                    else Publish(t);
                }
                else if (now - lastSeen > (_finder.Busy ? 400 : 90)) { snapNext = true; Hide(); }

                }
                catch (Exception e) { Report.Error = e.ToString(); Log("error {0}", e); }
                _wake.WaitOne(Delay(found, Environment.TickCount - lastMove));
            }
        }

        /// <summary>Poll quickly just after input, and barely at all when the PC is idle.</summary>
        static int Delay(bool found, int sinceMove)
        {
            int idle = Native.IdleTime();
            if (found) return idle < 700 ? 6 : idle < 5000 || sinceMove < 3000 ? 40 : 120;
            return idle < 700 ? 40 : 200;
        }

        void Publish(Target t)
        {
            bool diff;
            lock (_lock) { diff = !t.Equals(_t); _t = t; }
            if (diff) Changed.Set();
        }

        void Hide()
        {
            Target t;
            lock (_lock) t = _t;
            if (!t.Visible) return;
            t.Visible = false; t.Version++;
            Publish(t);
            Log("hide");
        }

        /// <summary>False when the caret is scrolled out of view or covered by another window.</summary>
        static bool OnTop(IntPtr fg, Caret c)
        {
            IntPtr hit = Native.WindowFromPoint(new POINT { X = c.X, Y = c.Y + c.H / 2 });
            if (hit == IntPtr.Zero) return false;
            uint a, b;
            Native.GetWindowThreadProcessId(hit, out a);
            Native.GetWindowThreadProcessId(fg, out b);
            return a == b || Native.GetAncestor(hit, 2) == Native.GetAncestor(fg, 2);
        }

        static bool VerticalKeyDown()
        {
            foreach (int k in VerticalKeys) if (Native.GetAsyncKeyState(k) != 0) return true;
            return false;
        }

        static bool IsShell(string n)
        {
            return n == "" || n == "explorer" || n == "GlideType" || n == "ShellExperienceHost" || n == "ShellHost" || n == "StartMenuExperienceHost" || n == "SearchHost";
        }

        static string NameOf(IntPtr h)
        {
            uint pid; Native.GetWindowThreadProcessId(h, out pid);
            try { using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch (Exception) { return ""; }
        }

        void Log(string f, params object[] a)
        {
            if (_log == null) return;
            _log.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ") + string.Format(f, a)); _log.Flush();
        }
    }

    /// <summary>Reads the pixels around the caret: the background colour, and how much empty space follows.</summary>
    sealed unsafe class BackgroundSampler
    {
        const int Reach = 10, W = 420, MaxH = 100;
        readonly IntPtr _dc, _bits;
        readonly Dictionary<int, int> _count = new Dictionary<int, int>();

        /// <summary>The extent of the caret the app draws, from c.X. Some apps draw it a pixel or two beside the place they report.</summary>
        public int BarL, BarR;
        IntPtr _window;
        int _height;
        double _scale = 1;

        /// <summary>What was learned about the caret holds for one window and text size.</summary>
        public void For(IntPtr window, int height, double scale)
        {
            if (window != _window || height != _height) BarL = BarR = 0;
            _window = window; _height = height; _scale = scale;
        }

        /// <summary>Looks for a thin line, solid over the full caret height, at the reported place or just beside it.</summary>
        void FindBar(int* p, Caret c, int h, int w, int bg)
        {
            if (c.H > MaxH || c.W > Math.Max(3, c.H / 6)) return; // a block caret
            int own = !Overlay.Hidden ? Settings.Resolve(bg) : -1; // then our own cursor is in the picture
            int from = -1, to = (int)Math.Ceiling(Math.Max(1, c.W) + 2 * _scale), l = 99, r = -99;
            int y0 = Math.Max(1, h / 10), y1 = h - y0;
            for (int o = from; o <= to && Reach + o < w; o++)
            {
                int col = Reach + o, v = p[(h / 2) * W + col] & 0xFFFFFF, y = y0;
                if (Same(v, bg) || own >= 0 && Same(v, own)) continue;
                while (y < y1 && Same(p[y * W + col], v)) y++;
                if (y < y1) continue;
                l = Math.Min(l, o); r = Math.Max(r, o + 1);
            }
            if (r < l || r - l > Math.Ceiling(2 * _scale) + 1) return;
            // Its rounding varies from letter to letter, so keep the widest extent seen.
            BarL = Math.Min(BarL, l); BarR = Math.Max(BarR, r);
        }

        public BackgroundSampler() { _dc = Native.CreateCanvas(W, MaxH, out _bits); }

        /// <param name="knownBlankTo">Space up to here is already known to be empty and is not rechecked.</param>
        public int Sample(Caret c, int fallback, int knownBlankTo, out int blankTo)
        {
            blankTo = c.X;
            int h = Math.Min(c.H, MaxH), x0 = c.X - Reach, after = Reach + Math.Max(1, c.W) + 1;
            int w = Math.Min(W, after + c.H * 3);
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            bool ok = Native.BitBlt(_dc, 0, 0, w, h, screen, x0, c.Y, 0x00CC0020);
            Native.ReleaseDC(IntPtr.Zero, screen);
            if (!ok) return fallback;

            _count.Clear();
            int best = fallback, n = 0, near = Math.Min(w, after + 14);
            int* p = (int*)_bits;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < near; x++)
                {
                    if (x >= Reach - 1 && x < after) continue; // the app's own caret
                    int v = p[y * W + x] & 0xFFFFFF, k;
                    _count.TryGetValue(v, out k);
                    _count[v] = ++k;
                    if (k > n) { n = k; best = v; }
                }

            FindBar(p, c, h, w, best);
            after = Math.Max(after, Reach + BarR);
            int col = Math.Max(after, Math.Min(w, knownBlankTo - x0));
            for (; col < w; col++)
            {
                int y = 0;
                while (y < h && Same(p[y * W + col], best)) y++;
                if (y < h) break;
            }
            // No clear space, or a block caret sitting on a letter: cover nothing beyond the caret line itself.
            blankTo = col <= after || c.H > MaxH || c.W > Math.Max(3, c.H / 6) ? c.X : x0 + col;
            return best;
        }

        static bool Same(int a, int b)
        {
            return Math.Abs((a >> 16 & 255) - (b >> 16 & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a & 255) - (b & 255)) <= 6;
        }
    }
}
