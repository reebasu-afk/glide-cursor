using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GlideType
{
    static class Program
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static Tracker _tracker;
        static Overlay _overlay;
        static NotifyIcon _tray;
        static Mutex _mutex;
        static Native.WinEventProc _hookProc; // held so the callback is not collected

        [STAThread]
        static void Main(string[] args)
        {
            EventWaitHandle quit;
            try { quit = new EventWaitHandle(false, EventResetMode.AutoReset, "GlideType.Quit"); }
            catch (UnauthorizedAccessException)
            {
                MessageBox.Show("GlideType is already running as administrator. Use its tray icon to quit it first.", "GlideType");
                return;
            }
            if (Array.IndexOf(args, "--quit") >= 0) { quit.Set(); return; }
            if (Array.IndexOf(args, "--report") >= 0)
            {
                EventWaitHandle ask;
                if (EventWaitHandle.TryOpenExisting("GlideType.Report", out ask)) ask.Set();
                else { Settings.Load(); Report.Open(false); }
                return;
            }
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Report.Error = "CRASH " + e.ExceptionObject;
                try { Report.Write(true); } catch (Exception) { }
            };
            // Opening GlideType again (say, from the Start menu) points to the copy that is already running.
            var show = new EventWaitHandle(false, EventResetMode.AutoReset, "GlideType.Show");
            bool first;
            _mutex = new Mutex(true, "GlideType.Instance", out first);
            if (!first)
            {
                // "Restart as administrator" starts us while the old copy is still closing.
                try { if (!_mutex.WaitOne(Array.IndexOf(args, "--wait") >= 0 ? 5000 : 0)) { show.Set(); return; } }
                catch (AbandonedMutexException) { }
            }
            quit.Reset();
            show.Reset();

            Settings.Load();
            Native.timeBeginPeriod(1);
            Application.EnableVisualStyles();

            StreamWriter log = Array.IndexOf(args, "--log") >= 0
                ? new StreamWriter(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "glidetype.log")) : null;
            _tracker = new Tracker(log);
            _overlay = new Overlay(_tracker, Array.IndexOf(args, "--capturable") >= 0);

            _hookProc = OnWinEvent;
            var hooks = new List<IntPtr>();
            foreach (uint ev in new uint[] { 0x0003, 0x8005, 0x800B, 0x8014 }) // foreground, focus, location, text selection
                hooks.Add(Native.SetWinEventHook(ev, ev, IntPtr.Zero, _hookProc, 0, 0, 0x2)); // out of context, skip own process

            _tray = new NotifyIcon { Icon = MakeIcon(), Text = "GlideType", Visible = true, ContextMenuStrip = new ContextMenuStrip() };
            _tray.ContextMenuStrip.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e) { e.Cancel = false; BuildMenu(); };
            _tray.MouseUp += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) OpenPanel(); };
            BuildMenu();
            RefreshAutoStart();

            var ctx = new ApplicationContext();
            SynchronizationContext ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            ThreadPool.RegisterWaitForSingleObject(quit, delegate { ui.Post(delegate { Application.Exit(); }, null); }, null, -1, true);

            ThreadPool.RegisterWaitForSingleObject(show, delegate { ui.Post(delegate { OpenPanel(); }, null); }, null, -1, false);

            var report = new EventWaitHandle(false, EventResetMode.AutoReset, "GlideType.Report");
            ThreadPool.RegisterWaitForSingleObject(report, delegate { ui.Post(delegate { Report.Open(true); }, null); }, null, -1, false);

            Updates.Start(ui);
            _tracker.Start();
            _overlay.Start();
            Application.Run(ctx);

            _tray.Visible = false;
            foreach (IntPtr h in hooks) Native.UnhookWinEvent(h);
            _tracker.Stop();
            _overlay.Stop();
        }

        static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (ev == 0x800B) { if (obj == -8) _tracker.Poke(); }      // the caret moved
            else if (ev == 0x8014) _tracker.Poke();
            else _tracker.FocusChanged();
        }

        public static void Set(Action a) { a(); Settings.Save(); _tracker.Poke(); _tracker.Changed.Set(); }

        static ToolStripMenuItem Item(string text, bool on, Action click)
        {
            var m = new ToolStripMenuItem(text) { Checked = on };
            m.Click += delegate { click(); };
            return m;
        }

        static void BuildMenu()
        {
            ToolStripItemCollection m = _tray.ContextMenuStrip.Items;
            m.Clear();
            m.Add(Item("GlideType on", Settings.Enabled, delegate { Set(delegate { Settings.Enabled = !Settings.Enabled; }); }));
            m.Add(Item("All settings", false, OpenSettings));
            if (Updates.Available != null) m.Add(Item("Get GlideType " + Updates.Available, false, Updates.OpenPage));
            m.Add(new ToolStripSeparator());
            m.Add(Item("Quit", false, Application.Exit));
        }

        static void OpenPanel() { Panel.Toggle(_tracker.LastApp); }
        public static void OpenSettings() { SettingsWindow.Open(); }

        public static void Exclude(string app, bool off)
        {
            var s = new HashSet<string>(Settings.Excluded, StringComparer.OrdinalIgnoreCase);
            if (off) s.Add(app); else s.Remove(app);
            Set(delegate { Settings.Excluded = s; });
        }

        /// <summary>Lets the user mix a colour. Returns false if they cancel.</summary>
        public static bool PickColor()
        {
            using (var d = new ColorDialog { FullOpen = true, Color = Color.FromArgb(255, Color.FromArgb(Settings.Resolve(0))) })
            {
                if (d.ShowDialog() != DialogResult.OK) return false;
                string c = "#" + (d.Color.ToArgb() & 0xFFFFFF).ToString("X6");
                Set(delegate { Settings.Color = c; });
                return true;
            }
        }

        public static bool AutoStart() { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("GlideType") != null; }
        static void WriteAutoStart() { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue("GlideType", "\"" + Application.ExecutablePath + "\""); }
        static void RefreshAutoStart() { if (AutoStart()) WriteAutoStart(); } // keeps working if the folder is moved

        public static void ToggleAutoStart()
        {
            int len = 0;
            if (Native.GetCurrentPackageFullName(ref len, null) != 15700)
            {
                // Started from inside a packaged app: Windows would keep our registry change private to it.
                MessageBox.Show("Quit GlideType, open GlideType.exe from File Explorer, then turn this on.", "GlideType");
                return;
            }
            if (AutoStart()) using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true)) k.DeleteValue("GlideType", false);
            else WriteAutoStart();
        }

        public static void Elevate()
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--wait") { Verb = "runas", UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { return; } // the prompt was declined
            Application.Exit();
        }

        static Icon MakeIcon()
        {
            using (var b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var p = new Pen(Color.FromArgb(70, 10, 132, 255), 5) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, 7, 6, 7, 26);
                    using (var p = new Pen(Color.FromArgb(140, 10, 132, 255), 5) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, 14, 6, 14, 26);
                    using (var p = new Pen(Color.FromArgb(255, 10, 132, 255), 6) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, 23, 5, 23, 27);
                }
                return Icon.FromHandle(b.GetHicon()); // lives as long as the tray icon does
            }
        }
    }
}
