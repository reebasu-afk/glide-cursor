using System;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace GlideType
{
    struct Caret { public int X, Y, W, H; public string Source; }

    /// <summary>
    /// Locates the text caret of the focused app from outside its process. Apps expose it in
    /// different ways, so three sources are tried, cheapest first:
    ///   win32 - the system caret (classic apps, WPF, Office, console)
    ///   msaa  - the accessibility caret object (Chromium browsers and Electron apps)
    ///   uia   - UI Automation text ranges (Windows Terminal, WinUI and Store apps)
    ///   visual - the focused text box is known but not the caret, so look for it (native Discord)
    /// </summary>
    sealed class CaretFinder
    {
        const int UIA_TextPattern = 10014, UIA_TextPattern2 = 10024, UIA_ListItem = 50007, UIA_Edit = 50004;
        const uint OBJID_CARET = 0xFFFFFFF8;
        static Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");

        readonly IUIAutomation _uia;
        readonly VisualCaret _visual = new VisualCaret();
        IUIAutomationElement _element; // focused text element
        object _pattern;               // and its text pattern
        bool _hasRects;                // this element reports positions, so never search visually
        Caret _seen;
        RECT _seenBox;
        int _seenTick, _searchTick;
        IntPtr _patternWindow;
        int _patternTick;
        volatile bool _stale;
        bool _editBox;

        /// <summary>Set when the last search was skipped because the app was not answering.</summary>
        public bool Busy { get; private set; }

        public CaretFinder()
        {
            try
            {
                var u = new CUIAutomation8();
                _uia = (IUIAutomation)u;
                var u2 = (IUIAutomation2)u;
                u2.AutoSetFocus = 0;
                u2.ConnectionTimeout = 300;
                u2.TransactionTimeout = 300;
            }
            catch { }
        }

        public void FocusChanged() { _stale = true; }

        public bool Find(IntPtr fg, out Caret c)
        {
            c = new Caret();
            Busy = false;
            uint pid, tid = Native.GetWindowThreadProcessId(fg, out pid);
            var g = new GUITHREADINFO { Size = Marshal.SizeOf(typeof(GUITHREADINFO)) };
            if (tid == 0 || !Native.GetGUIThreadInfo(tid, ref g)) return false;

            if (g.Caret != IntPtr.Zero && FromWin32(ref g, ref c)) return true;
            IntPtr focus = g.Focus != IntPtr.Zero ? g.Focus : fg;
            // The calls below wait on the app, for many seconds if it is frozen.
            if (!Native.Responds(focus)) { Busy = true; return false; }
            if (FromMsaa(focus, ref c)) return true;
            // Asking Chromium for UIA switches on its full accessibility tree and slows pages down.
            if (Native.ClassOf(focus).StartsWith("Chrome_")) return false;
            return FromUia(focus, ref c);
        }

        static bool Usable(int w, int h) { return h >= 6 && h <= 400 && w >= 0 && w <= h * 2; }

        static bool FromWin32(ref GUITHREADINFO g, ref Caret c)
        {
            RECT r = g.CaretRect;
            if (!Usable(r.R - r.L, r.B - r.T)) return false;
            var o = new POINT();
            Native.ClientToScreen(g.Caret, ref o);
            double s = Native.StretchOf(g.Caret);
            c.X = o.X + (int)Math.Round(r.L * s); c.Y = o.Y + (int)Math.Round(r.T * s);
            c.W = (int)Math.Round((r.R - r.L) * s); c.H = (int)Math.Round((r.B - r.T) * s); c.Source = "win32";
            return true;
        }

        static bool FromMsaa(IntPtr h, ref Caret c)
        {
            Accessibility.IAccessible acc = null;
            try
            {
                if (Native.AccessibleObjectFromWindow(h, OBJID_CARET, ref IID_IAccessible, out acc) != 0 || acc == null) return false;
                int x, y, w, ht;
                acc.accLocation(out x, out y, out w, out ht, 0);
                if (!Usable(w, ht) || (x == 0 && y == 0)) return false;
                object state = acc.get_accState(0);
                if (state is int && ((int)state & 0x8000) != 0) return false; // invisible: read-only text, or focus has left
                c.X = x; c.Y = y; c.W = w; c.H = ht; c.Source = "msaa";
                return true;
            }
            catch { return false; }
            finally { Free(acc); }
        }

        bool FromUia(IntPtr h, ref Caret c)
        {
            if (_uia == null) return false;
            IUIAutomationTextRange range = null;
            try
            {
                int now = Environment.TickCount;
                if (_stale || h != _patternWindow || now - _patternTick > 400)
                {
                    _stale = false; _patternWindow = h; _patternTick = now;
                    Refocus();
                }
                if (_pattern == null) return false;

                var p2 = _pattern as IUIAutomationTextPattern2;
                if (p2 != null)
                {
                    int active;
                    try { range = p2.GetCaretRange(out active); } catch { }
                }
                if (range == null)
                {
                    IUIAutomationTextRangeArray sel = ((IUIAutomationTextPattern)_pattern).GetSelection();
                    if (sel != null && sel.Length > 0) range = sel.GetElement(0);
                    Free(sel);
                }
                if (range == null) return false;
                // A range with extent is a selection, not an insertion point.
                if (range.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, range,
                    TextPatternRangeEndpoint.TextPatternRangeEndpoint_End) != 0) return false;
                if (Measure(range, ref c)) { _hasRects = true; return true; }
                // Even boxes that report positions often have none for an empty line.
                return (!_hasRects || _editBox) && Look(h, ref c);
            }
            catch { Forget(); return false; }
            finally { Free(range); }
        }

        void Forget() { Free(_pattern); Free(_element); _pattern = null; _element = null; _seenTick = 0; _hasRects = false; }

        void Refocus()
        {
            IUIAutomationElement el = _uia.GetFocusedElement();
            if (el == null) { Forget(); return; }
            if (_element != null && _uia.CompareElements(el, _element) != 0) { Free(el); return; }
            object p = el.GetCurrentPattern(UIA_TextPattern2) ?? el.GetCurrentPattern(UIA_TextPattern);
            // While you type in a box with suggestions, the highlighted suggestion is reported as focused.
            if (p == null && _element != null && !_hasRects && el.CurrentControlType == UIA_ListItem) { Free(el); return; }
            Forget();
            if (p == null) { Free(el); return; }
            _element = el; _pattern = p;
            _editBox = el.CurrentControlType == UIA_Edit;
        }

        /// <summary>Searches the focused box for its caret, allowing for the time it is blinked off.</summary>
        bool Look(IntPtr h, ref Caret c)
        {
            int now = Environment.TickCount;
            bool active = Native.IdleTime() < 700;
            bool recent = _seenTick != 0 && now - _seenTick < 1500;
            if (active || now - _searchTick > 90 || !recent)
            {
                _searchTick = now;
                tagRECT r = _element.CurrentBoundingRectangle;
                var box = new RECT { L = r.left, T = r.top, R = r.right, B = r.bottom };
                box.L -= 4; box.R += 4; // an empty box can have its caret right on the edge
                // While it is blinked off, let the last position follow the box as the window moves.
                if (recent) { _seen.X += box.L - _seenBox.L; _seen.Y += box.T - _seenBox.T; }
                _seenBox = box;
                Caret found;
                // Once its height is known, the caret cannot be confused with a letter.
                if (_visual.Find(box, Native.GetDpiForWindow(h) / 96.0, recent ? _seen.H : 0, out found))
                {
                    _seen = found; _seenTick = now == 0 ? 1 : now; recent = true;
                }
            }
            if (recent) c = _seen;
            return recent;
        }

        /// <summary>An empty range usually has no rectangle, so measure the neighbouring character.</summary>
        static bool Measure(IUIAutomationTextRange r, ref Caret c)
        {
            double[] b = Rect(r, false);
            if (b != null && b[2] <= b[3]) return Set(ref c, b[0], b, 1);

            IUIAutomationTextRange probe = r.Clone();
            try
            {
                if (probe.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, TextUnit.TextUnit_Character, 1) == 1)
                {
                    string s = probe.GetText(2);
                    if (s != "\r" && s != "\n" && s != "\r\n" && (b = Rect(probe, false)) != null) return Set(ref c, b[0], b, 1);
                }
            }
            finally { Free(probe); }

            probe = r.Clone();
            try
            {
                if (probe.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, TextUnit.TextUnit_Character, -1) == -1)
                {
                    string s = probe.GetText(2);
                    if (s != "\r" && s != "\n" && s != "\r\n" && (b = Rect(probe, true)) != null) return Set(ref c, b[0] + b[2], b, 1);
                }
            }
            finally { Free(probe); }
            return false;
        }

        static bool Set(ref Caret c, double x, double[] b, int w)
        {
            if (!Usable(w, (int)b[3])) return false;
            c.X = (int)Math.Round(x); c.Y = (int)Math.Round(b[1]); c.W = w; c.H = (int)Math.Round(b[3]); c.Source = "uia";
            return true;
        }

        static double[] Rect(IUIAutomationTextRange r, bool last)
        {
            Array a = r.GetBoundingRectangles();
            if (a == null || a.Length < 4) return null;
            var d = new double[4];
            Array.Copy(a, last ? a.Length - 4 : 0, d, 0, 4);
            return d;
        }

        static void Free(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
    }
}
