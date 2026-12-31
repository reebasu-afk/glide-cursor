using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace GlideType
{
    /// <summary>Critically damped spring, solved exactly, so it behaves the same at any refresh rate.</summary>
    struct Spring
    {
        public double Pos, Vel;
        public void Step(double target, double w, double dt)
        {
            double d = Pos - target, k = Vel + w * d, e = Math.Exp(-w * dt);
            Pos = target + (d + k * dt) * e;
            Vel = (Vel - w * k * dt) * e;
        }
        public void Set(double v) { Pos = v; Vel = 0; }
        public bool Settled(double t) { return Math.Abs(Pos - t) < 0.05 && Math.Abs(Vel) < 2; }
    }

    /// <summary>Click-through window that draws the caret, one frame per screen refresh.</summary>
    sealed unsafe class Overlay : NativeWindow
    {
        const int CanvasW = 1400, CanvasH = 900, Pad = 3;
        const double MaxGlide = 900, HoldOn = 0.55, Fade = 0.16, HoldOff = 0.32;

        readonly Tracker _tracker;
        IntPtr _dc, _bits;
        volatile bool _quit;
        Thread _thread;

        readonly bool _capturable;
        static volatile bool _hidden;
        bool _refused; // hidden from recordings; or Windows would not have it

        /// <summary>False when screen reads, our own included, see what we draw.</summary>
        public static bool Hidden { get { return _hidden; } }

        /// <summary>Windows 10 is reported to have trouble hiding a see-through window, so there it always shows.</summary>
        public static bool CanHide { get { return Environment.OSVersion.Version.Build >= 22000; } }

        public Overlay(Tracker t, bool capturable) { _tracker = t; _capturable = capturable; }

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "render", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void Stop() { _quit = true; _tracker.Changed.Set(); _thread.Join(500); }

        void Loop()
        {
            // LAYERED | TRANSPARENT | TOPMOST | TOOLWINDOW | NOACTIVATE
            CreateHandle(new CreateParams { Caption = "GlideType caret", Style = unchecked((int)0x80000000), ExStyle = 0x80000 | 0x20 | 0x8 | 0x80 | 0x8000000 });
            // Hide our own drawing from screen reads, so the tracker sees what the app really shows underneath.
            // The user can turn this off to show GlideType in a recording or a call.
            ApplyHiding();
            _dc = Native.CreateCanvas(CanvasW, CanvasH, out _bits);

            // The leading edge moves first and the trailing edge follows, which gives the stretch.
            Spring lead = new Spring(), trail = new Spring(), top = new Spring(), height = new Spring();
            var clock = Stopwatch.StartNew();
            double last = 0, movedAt = 0;
            int version = -1, shiftX = 0, shiftY = 0;
            bool shown = false;
            double snappedAt = 0, checkedAt = 0, typedAt = -9;

            while (!_quit)
            {
                Application.DoEvents();
                ApplyHiding();
                Target t = _tracker.Read();
                if (!t.Visible)
                {
                    if (shown) { Native.ShowWindow(Handle, 0); shown = false; }
                    version = t.Version;
                    shiftX = t.ShiftX; shiftY = t.ShiftY;
                    _tracker.Changed.WaitOne(500);
                    last = clock.Elapsed.TotalSeconds;
                    continue;
                }

                double now = clock.Elapsed.TotalSeconds, dt = Math.Min(now - last, 0.02);
                last = now;
                if (t.ShiftX != shiftX || t.ShiftY != shiftY)
                {
                    lead.Pos += t.ShiftX - shiftX; trail.Pos += t.ShiftX - shiftX; top.Pos += t.ShiftY - shiftY;
                    shiftX = t.ShiftX; shiftY = t.ShiftY;
                }
                if (!shown || t.Version != version)
                {
                    double far = Math.Abs(lead.Pos - t.X) + Math.Abs(top.Pos - t.Y);
                    if (!shown || t.Snap || far > MaxGlide) { lead.Set(t.X); trail.Set(t.X); top.Set(t.Y); height.Set(t.H); }
                    if (t.Snap) { snappedAt = now; typedAt = -9; } else typedAt = now;
                    version = t.Version;
                    movedAt = now;
                }

                // With text already to the right there is nothing to hide behind, so keep up more closely.
                double w = Settings.Speed;
                if (!t.Reveal && Math.Abs(t.X - lead.Pos) < t.H * 2) w *= 1.6;
                bool sameLine = Math.Abs(top.Pos - t.Y) < 1;
                lead.Step(t.X, w, dt);
                if (Settings.Stretch > 0 && sameLine) trail.Step(t.X, w * (1 - Settings.Stretch * 0.007), dt); else trail.Step(t.X, w, dt);
                top.Step(t.Y, w, dt);
                height.Step(t.H, w, dt);

                // Keep the stretch subtle, so a long jump never smears a block across the text.
                double most = t.H * Settings.Stretch * 0.0075, gap = trail.Pos - lead.Pos;
                if (Math.Abs(gap) > most) trail.Pos = lead.Pos + Math.Sign(gap) * most;

                bool settled = lead.Settled(t.X) && trail.Settled(t.X) && top.Settled(t.Y) && height.Settled(t.H);
                if (settled) { lead.Set(t.X); trail.Set(t.X); top.Set(t.Y); height.Set(t.H); }
                else movedAt = now;

                double hold;
                double alpha = BlinkAlpha(now - movedAt, out hold);
                // Cover the space ahead only while typing, or once the colour there is certain: a window that just opened
                // may not be painted yet, and what we cover ourselves we cannot check again.
                double uncover = _hidden ? 0 : typedAt + 0.4 - now;
                bool ahead = uncover > 0 || _hidden && (typedAt > snappedAt || now - snappedAt > 0.15);
                Draw(t, lead.Pos, trail.Pos, top.Pos, height.Pos, alpha, ahead);
                if (uncover > 0) hold = Math.Min(hold, uncover + 0.005);
                // An always-on-top window comes in front of us when it is opened, sometimes a moment after it gets focus.
                bool check = now - checkedAt > 0.09;
                if (check) checkedAt = now;
                if (!shown || check && Covered())
                {
                    Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x40);
                    shown = true;
                }

                // Nothing changes until the next fade, so sleep instead of redrawing.
                if (settled && hold > 0.02)
                {
                    _tracker.Changed.WaitOne((int)(Math.Min(hold, now - snappedAt < 1 ? 0.1 : 0.5) * 1000));
                    last = clock.Elapsed.TotalSeconds - 0.004;
                }
                else
                {
                    double before = clock.Elapsed.TotalSeconds;
                    if (Native.DwmFlush() != 0 || clock.Elapsed.TotalSeconds - before < 0.0003) Thread.Sleep(2);
                }
            }
            Native.ShowWindow(Handle, 0);
            DestroyHandle();
        }

        /// <summary>True when the window being typed in is in front of ours.</summary>
        bool Covered()
        {
            IntPtr fg = Native.GetForegroundWindow(), h = Handle;
            for (int i = 0; i < 200 && (h = Native.GetWindow(h, 3)) != IntPtr.Zero; i++) if (h == fg) return true;
            return false;
        }

        void ApplyHiding()
        {
            bool hide = CanHide && !_capturable && !_refused && !Settings.Recordable;
            if (hide == _hidden) return;
            if (Native.SetWindowDisplayAffinity(Handle, hide ? 0x11u : 0)) { _hidden = hide; Report.Exclusion = hide ? "on" : "off"; }
            else { _refused = true; Report.Exclusion = "refused, error " + Marshal.GetLastWin32Error(); }
        }

        static double BlinkAlpha(double idle, out double hold)
        {
            hold = 0;
            if (!Settings.Blink) { hold = 1; return 1; }
            double p = idle % (HoldOn + Fade + HoldOff + Fade);
            if (p < HoldOn) { hold = HoldOn - p; return 1; }
            p -= HoldOn;
            if (p < Fade) return 1 - Ease(p / Fade);
            p -= Fade;
            if (p < HoldOff) { hold = HoldOff - p; return 0; }
            return Ease((p - HoldOff) / Fade);
        }

        static double Ease(double x) { return x * x * (3 - 2 * x); }

        void Draw(Target t, double lead, double trail, double top, double height, double alpha, bool ahead)
        {
            double cw = Math.Max(1, Math.Round(Settings.Width * t.Scale));
            double l = Math.Min(lead, trail), r = Math.Max(lead, trail) + cw, b = top + height;
            int maskW = Math.Max(1, Math.Min(t.W, (int)Math.Ceiling(3 * t.Scale)));
            // At the end of a line also cover the space ahead, so a new letter (and the app's own caret after
            // it) is never seen before our caret has reached it.
            int maskL = t.Reveal && ahead ? Math.Min(t.X, (int)Math.Floor(r - cw / 2)) : t.X;
            maskL = Math.Min(maskL, t.X + t.BarL);
            int maskR = Math.Max(t.X + Math.Max(maskW, t.BarR), ahead ? t.BlankTo : t.X);

            int x0 = (int)Math.Floor(Math.Min(l, t.X)) - Pad, y0 = (int)Math.Floor(Math.Min(top, t.Y)) - Pad;
            int wpx = Math.Min(CanvasW, (int)Math.Ceiling(Math.Max(r, maskR)) + Pad - x0);
            int hpx = Math.Min(CanvasH, (int)Math.Ceiling(Math.Max(b, t.Y + t.H)) + Pad - y0);

            uint* px = (uint*)_bits;
            for (int y = 0; y < hpx; y++)
            {
                uint* row = px + y * CanvasW;
                for (int x = 0; x < wpx; x++) row[x] = 0;
            }

            // Paint over the app's own caret, which has already jumped to the destination.
            uint bg = 0xFF000000u | (uint)t.Background;
            for (int y = Math.Max(0, t.Y - y0); y < Math.Min(hpx, t.Y - y0 + t.H); y++)
                for (int x = Math.Max(0, maskL - x0); x < Math.Min(wpx, maskR - x0); x++) px[y * CanvasW + x] = bg;

            int color = Settings.Resolve(t.Background);
            double cr = color >> 16 & 255, cg = color >> 8 & 255, cb = color & 255;
            double hw = (r - l) / 2, hh = height / 2, cx = l + hw - x0, cy = top + hh - y0;
            double rad = Math.Min(cw / 2, hh);
            int fx = Math.Max(0, (int)(cx - hw) - 1), tx = Math.Min(wpx, (int)(cx + hw) + 2);
            int fy = Math.Max(0, (int)(cy - hh) - 1), ty = Math.Min(hpx, (int)(cy + hh) + 2);
            for (int y = fy; y < ty; y++)
            {
                double qy = Math.Abs(y + 0.5 - cy) - (hh - rad);
                for (int x = fx; x < tx; x++)
                {
                    double qx = Math.Abs(x + 0.5 - cx) - (hw - rad);
                    double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
                    double d = Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - rad;
                    double a = Math.Max(0, Math.Min(1, 0.5 - d)) * alpha;
                    if (a <= 0) continue;
                    uint u = px[y * CanvasW + x];
                    double k = 1 - a;
                    px[y * CanvasW + x] =
                        (uint)(255 * a + (u >> 24) * k + 0.5) << 24 | (uint)(cr * a + (u >> 16 & 255) * k + 0.5) << 16 |
                        (uint)(cg * a + (u >> 8 & 255) * k + 0.5) << 8 | (uint)(cb * a + (u & 255) * k + 0.5);
                }
            }

            var pos = new POINT { X = x0, Y = y0 };
            var size = new SIZE { W = wpx, H = hpx };
            var src = new POINT();
            var bf = new BLENDFUNCTION { Alpha = 255, Format = 1 };
            if (Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref size, _dc, ref src, 0, ref bf, 2)) { Report.Drawn++; return; }

            // Without this the cursor would silently never appear. Start the window afresh, with nothing optional, and retry.
            Report.LastError = Marshal.GetLastWin32Error();
            if (Report.Failed++ % 60 > 4) return;
            Native.SetWindowDisplayAffinity(Handle, 0);
            _hidden = false; _refused = true;
            IntPtr style = Native.GetWindowLongPtr(Handle, -20);
            Native.SetWindowLongPtr(Handle, -20, new IntPtr(style.ToInt64() & ~0x80000L));
            Native.SetWindowLongPtr(Handle, -20, new IntPtr(style.ToInt64() | 0x80000L));
            bool ok = Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref size, _dc, ref src, 0, ref bf, 2);
            if (ok) Report.Drawn++;
            Report.Recovery = ok ? "worked" : "failed, error " + Marshal.GetLastWin32Error();
        }
    }
}
