using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace GlideType
{
    /// <summary>
    /// A short text file that shows why GlideType has no effect on someone's PC. It names the apps where a
    /// cursor was looked for, and never contains anything that was typed.
    /// </summary>
    static class Report
    {
        static readonly object Gate = new object();
        static readonly Dictionary<string, int> Seen = new Dictionary<string, int>();
        public static volatile int Drawn, Failed, LastError;
        public static volatile string Exclusion = "off", Recovery = "not needed", Error = "none";

        public static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "glidetype-report.txt"); } }

        public static void Count(string what)
        {
            lock (Gate)
            {
                int n;
                if (!Seen.TryGetValue(what, out n) && Seen.Count >= 60) return;
                Seen[what] = n + 1;
            }
        }

        public static void Write(bool running)
        {
            var s = new StringBuilder();
            s.AppendLine("GlideType " + typeof(Report).Assembly.GetName().Version + " report. Lists app names, never what you type.").AppendLine();
            s.AppendLine("GlideType running: " + (running ? "yes" : "NO"));
            s.AppendLine("Windows: " + Environment.OSVersion.Version + ", .NET " + Environment.Version);
            foreach (Screen c in Screen.AllScreens) s.AppendLine("Screen: " + c.Bounds + (c.Primary ? " main" : ""));
            s.AppendLine("Remote session: " + SystemInformation.TerminalServerSession);
            s.AppendLine("Settings: enabled=" + Settings.Enabled + " speed=" + Settings.Speed + " stretch=" + Settings.Stretch + " width=" + Settings.Width + " color=" + Settings.Color + " off in=" + string.Join(",", Settings.Excluded));
            if (running)
            {
                s.AppendLine("Frames drawn: " + Drawn + ", refused by Windows: " + Failed + " (last error " + LastError + ")");
                s.AppendLine("Hidden from capture: " + Exclusion + ", recovery: " + Recovery);
            }
            s.AppendLine("Last error: " + Error).AppendLine().AppendLine("Cursor moves per app:");
            lock (Gate)
            {
                if (Seen.Count == 0) s.AppendLine("  none");
                foreach (var kv in Seen) s.AppendLine("  " + kv.Key + ": " + kv.Value);
            }
            File.WriteAllText(FilePath, s.ToString());
        }

        public static void Open(bool running)
        {
            try { Write(running); Process.Start("notepad.exe", "\"" + FilePath + "\""); }
            catch (Exception e) { MessageBox.Show("The report couldn't be written. " + e.Message, "GlideType"); }
        }
    }
}
