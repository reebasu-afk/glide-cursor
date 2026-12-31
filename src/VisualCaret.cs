using System;

namespace GlideType
{
    /// <summary>
    /// Last resort for apps (such as the native Discord client) that say which text box has focus but
    /// not where its caret is: look for the caret itself, a thin solid upright bar, inside that box.
    /// Pixels are examined in memory and never stored.
    /// </summary>
    sealed unsafe class VisualCaret
    {
        const int MaxW = 3000, MaxH = 500;
        readonly int[] _run = new int[MaxW], _start = new int[MaxW], _color = new int[MaxW];
        readonly System.Collections.Generic.Dictionary<int, int> _count = new System.Collections.Generic.Dictionary<int, int>();
        IntPtr _dc, _bits;

        static int Diff(int a, int b)
        {
            return Math.Abs((a >> 16 & 255) - (b >> 16 & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a & 255) - (b & 255));
        }

        public bool Find(RECT box, double scale, int wantHeight, out Caret c)
        {
            c = new Caret();
            int w = Math.Min(MaxW, box.R - box.L), h = Math.Min(MaxH, box.B - box.T);
            if (w < 8 || h < 10) return false;
            if (_dc == IntPtr.Zero) _dc = Native.CreateCanvas(MaxW, MaxH, out _bits);
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            bool ok = Native.BitBlt(_dc, 0, 0, w, h, screen, box.L, box.T, 0x00CC0020);
            Native.ReleaseDC(IntPtr.Zero, screen);
            if (!ok) return false;

            int* px = (int*)_bits;
            int minH = (int)(14 * scale), maxH = (int)(48 * scale), maxW = (int)Math.Ceiling(2.5 * scale);

            // The box background is whatever colour is most common along its middle rows.
            int bg = px[(h / 2) * MaxW + w / 2], most = 0;
            _count.Clear();
            for (int y = h / 4; y < h; y += Math.Max(1, h / 4))
                for (int x = 0; x < w; x += 3)
                {
                    int v = px[y * MaxW + x] & 0xFFFFFF, k;
                    _count.TryGetValue(v, out k);
                    _count[v] = ++k;
                    if (k > most) { most = k; bg = v; }
                }

            // Longest solid vertical run in each column that stands out from the pixels beside it.
            for (int x = 0; x < w; x++)
            {
                int best = 0, bestY = 0, y0 = 0;
                for (int y = 1; y <= h; y++)
                {
                    if (y < h && Diff(px[y * MaxW + x], px[y0 * MaxW + x]) <= 24) continue;
                    if (y - y0 > best && y0 > 0 && y < h && Diff(px[y0 * MaxW + x], bg) > 90) { best = y - y0; bestY = y0; }
                    y0 = y;
                }
                _run[x] = best >= minH && best <= maxH ? best : 0;
                _start[x] = bestY;
                _color[x] = px[(bestY + best / 2) * MaxW + x];
            }

            int bestScore = 0;
            for (int x = 1; x < w - 1; x++)
            {
                if (_run[x] == 0) continue;
                int e = x + 1;
                while (e < w - 1 && _run[e] == _run[x] && _start[e] == _start[x]) e++;
                int width = e - x, len = _run[x], top = _start[x];
                if (width <= maxW && (wantHeight == 0 || Math.Abs(len - wantHeight) <= 2) && len > bestScore)
                {
                    int clear = 0;
                    for (int y = top; y < top + len; y++)
                    {
                        if (Diff(px[y * MaxW + x - 1], _color[x]) > 60) clear++;
                        if (Diff(px[y * MaxW + e], _color[x]) > 60) clear++;
                    }
                    if (clear >= len * 1.7)
                    {
                        bestScore = len;
                        c.X = box.L + x; c.Y = box.T + top; c.W = width; c.H = len; c.Source = "visual";
                    }
                }
                x = e - 1;
            }
            return bestScore > 0;
        }
    }
}
