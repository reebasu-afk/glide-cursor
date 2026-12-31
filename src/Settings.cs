using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace GlideType
{
    /// <summary>Plain-text settings stored next to the exe.</summary>
    static class Settings
    {
        public static volatile bool Enabled = true, Blink = true;
        public static volatile bool Recordable = false; // let recordings, screen shares and screenshots show the cursor
        public static volatile bool Updates = true;     // look for a newer version once a day
        public static volatile string Latest = "";      // newest version seen
        public static long Checked;                     // when, in hours
        public static volatile float Stretch = 40;    // 0 none, 100 most
        public static volatile float Speed = 45;      // spring stiffness: higher settles sooner
        public static volatile float Width = 2;       // at 100% scaling
        public static volatile string Color = "blue"; // blue | accent | text | #RRGGBB
        public static volatile HashSet<string> Excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "glidetype.ini");
        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        public static void Load()
        {
            string[] lines;
            try { lines = File.ReadAllLines(FilePath); } catch (Exception) { return; } // none yet, or unreadable
            foreach (string line in lines)
            {
                int i = line.IndexOf('=');
                if (i < 0) continue;
                string k = line.Substring(0, i).Trim().ToLowerInvariant(), v = line.Substring(i + 1).Trim();
                try
                {
                    if (k == "enabled") Enabled = v == "1";
                    else if (k == "stretch") Stretch = v == "1" ? 40 : Math.Max(0, Math.Min(100, Number(v))); // 1 was "on" in early versions
                    else if (k == "blink") Blink = v == "1";
                    else if (k == "recordable") Recordable = v == "1";
                    else if (k == "updates") Updates = v == "1";
                    else if (k == "latest") Latest = v;
                    else if (k == "checked") Checked = long.Parse(v, Inv);
                    else if (k == "speed") Speed = Math.Max(10, Math.Min(200, Number(v)));
                    else if (k == "width") Width = Math.Max(1, Math.Min(12, Number(v)));
                    else if (k == "color") Color = v;
                    else if (k == "excluded") Excluded = new HashSet<string>(v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception) { /* skip a damaged line and keep its default */ }
            }
        }

        static float Number(string s)
        {
            float f = float.Parse(s, Inv);
            if (float.IsNaN(f)) throw new FormatException();
            return f;
        }

        public static void Save()
        {
            try
            {
                File.WriteAllLines(FilePath, new[] {
                    "enabled=" + (Enabled ? 1 : 0), "stretch=" + Stretch.ToString(Inv), "blink=" + (Blink ? 1 : 0),
                    "recordable=" + (Recordable ? 1 : 0), "updates=" + (Updates ? 1 : 0), "latest=" + Latest, "checked=" + Checked.ToString(Inv), "speed=" + Speed.ToString(Inv), "width=" + Width.ToString(Inv), "color=" + Color,
                    "excluded=" + string.Join(",", Excluded) });
            }
            catch (Exception) { /* read-only folder: settings last until exit */ }
        }

        /// <summary>Caret colour (0xRRGGBB) for the given background.</summary>
        public static int Resolve(int background)
        {
            string c = Color;
            if (c == "accent")
            {
                uint argb; bool opaque;
                if (Native.DwmGetColorizationColor(out argb, out opaque) == 0) return (int)(argb & 0xFFFFFF);
            }
            else if (c == "text")
            {
                int lum = ((background >> 16 & 255) * 3 + (background >> 8 & 255) * 6 + (background & 255)) / 10;
                return lum > 127 ? 0x000000 : 0xFFFFFF;
            }
            else if (c.StartsWith("#"))
            {
                try { return ColorTranslator.FromHtml(c).ToArgb() & 0xFFFFFF; } catch (Exception) { }
            }
            return 0x0A84FF;
        }
    }
}
