using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace GlideType
{
    static class Ui
    {
        public static Window Load(string name)
        {
            string x = Text(name).Replace("<!--theme-->", Text("Theme.xaml"));
            var w = (Window)XamlReader.Parse(x);
            ElementHost.EnableModelessKeyboardInterop(w); // the app's message loop is a Windows Forms one
            return w;
        }

        static string Text(string name)
        {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name))) return r.ReadToEnd();
        }

        public static Brush Paint(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        /// <summary>Follows the box itself, not clicks on it, so screen readers can switch it too.</summary>
        public static void Bind(CheckBox c, Func<bool> now, Action flip)
        {
            RoutedEventHandler h = delegate { if ((c.IsChecked == true) != now()) flip(); };
            c.Checked += h; c.Unchecked += h;
        }

        public static Button Tile(Window w, string style, object content, string name, bool on, Action click)
        {
            var b = new Button { Style = (Style)w.Resources[style], Content = content, Tag = on ? "on" : null };
            AutomationProperties.SetName(b, name + (on ? ", selected" : ""));
            b.Click += delegate { click(); };
            return b;
        }

        static bool HasWindow(Process p) { try { return p.MainWindowHandle != IntPtr.Zero; } catch (Exception) { return false; } }

        /// <summary>The name people know an app by: "Microsoft Edge" rather than "msedge".</summary>
        public static string Friendly(string process)
        {
            Process[] all = Process.GetProcessesByName(process);
            // Prefer the copy with a window: helpers and command-line tools can share the name.
            Array.Sort(all, (a, b) => (HasWindow(b) ? 1 : 0) - (HasWindow(a) ? 1 : 0));
            foreach (Process p in all)
                using (p)
                    try
                    {
                        string d = p.MainModule.FileVersionInfo.FileDescription;
                        if (!string.IsNullOrWhiteSpace(d) && d.Length <= 40) return d.Trim();
                    }
                    catch (Exception) { }
            return process.Length > 0 ? char.ToUpper(process[0]) + process.Substring(1) : process;
        }
    }

    /// <summary>The everyday controls, next to the clock.</summary>
    sealed class Panel
    {
        static Panel _open;
        static int _closedAt;
        readonly Window _w;
        readonly string _app;
        bool _busy, _closing;

        public static void Toggle(string app)
        {
            if (_open != null) { _open.Close(); return; }
            // The click on the tray icon that dismissed the panel must not bring it straight back.
            if (unchecked(Environment.TickCount - _closedAt) < 300 && _closedAt != 0) return;
            _open = new Panel(app);
            _open.Show();
        }

        T Get<T>(string n) where T : class { return _w.FindName(n) as T; }

        internal Panel(string app)
        {
            _app = app;
            _w = Ui.Load("Panel.xaml");
            _w.Deactivated += delegate { if (!_busy) Close(); };
            _w.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); };
            _w.Closed += delegate { _open = null; _closedAt = Environment.TickCount; };
            Ui.Bind(Get<CheckBox>("On"), () => Settings.Enabled, delegate { Program.Set(delegate { Settings.Enabled = !Settings.Enabled; }); Refresh(); });
            Ui.Bind(Get<CheckBox>("AppOn"), () => !Settings.Excluded.Contains(_app), delegate { Program.Exclude(_app, !Settings.Excluded.Contains(_app)); Refresh(); });
            Get<Button>("All").Click += delegate { Close(); Program.OpenSettings(); };
            Get<Button>("Quit").Click += delegate { Close(); System.Windows.Forms.Application.Exit(); };
            Get<Button>("Update").Click += delegate { Close(); Updates.OpenPage(); };
            if (Updates.Available != null)
            {
                Get<Border>("UpdateRow").Visibility = Visibility.Visible;
                Get<TextBlock>("UpdateText").Text = "GlideType " + Updates.Available + " is available";
                AutomationProperties.SetName(Get<Button>("Update"), "Get GlideType " + Updates.Available);
            }
            if (_app == "") Get<Border>("AppRow").Visibility = Visibility.Collapsed;
            else Get<TextBlock>("AppName").Text = "Use in " + Ui.Friendly(_app);
            Refresh();
        }

        void Close() { if (_closing) return; _closing = true; _w.Close(); }

        void Show()
        {
            var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            _w.WindowStartupLocation = WindowStartupLocation.Manual;
            _w.Opacity = 0;
            IntPtr h = new WindowInteropHelper(_w).EnsureHandle();
            // Move to the right monitor first, so the window takes on its scaling before it is measured.
            Native.SetWindowPos(h, IntPtr.Zero, area.Right - 420, area.Bottom - 500, 0, 0, 0x1 | 0x4 | 0x10);
            _w.Show();
            _w.UpdateLayout();
            RECT r; Native.GetWindowRect(h, out r);
            Native.SetWindowPos(h, IntPtr.Zero, area.Right - (r.R - r.L), area.Bottom - (r.B - r.T), 0, 0, 0x1 | 0x4);
            _w.Opacity = 1;
            _w.Activate();
        }

        void Refresh()
        {
            bool appOn = !Settings.Excluded.Contains(_app);
            Get<CheckBox>("On").IsChecked = Settings.Enabled;
            Get<CheckBox>("AppOn").IsChecked = appOn;
            Get<CheckBox>("AppOn").IsEnabled = Settings.Enabled;
            AutomationProperties.SetName(Get<CheckBox>("AppOn"), Get<TextBlock>("AppName").Text);
            Get<TextBlock>("AppNote").Text = appOn ? "The app you were just in" : "Showing its own cursor";

            var speeds = Get<System.Windows.Controls.Primitives.UniformGrid>("Speeds");
            speeds.Children.Clear();
            Speed(speeds, "Snappy", 70, "M4,21 C12,21 11,4 22,4 H60");
            Speed(speeds, "Smooth", 45, "M4,21 C18,21 20,4 38,4 H60");
            Speed(speeds, "Floaty", 26, "M4,21 C26,21 32,4 60,4");

            StackPanel colors = Get<StackPanel>("Colors");
            colors.Children.Clear();
            bool known = false;
            foreach (string[] c in new[] { new[] { "Blue", "blue", "#0A84FF" }, new[] { "Violet", "#7A3FD1", "#7A3FD1" }, new[] { "Orange", "#D45F00", "#D45F00" }, new[] { "Match the text", "text", "#14202E" } })
            {
                string value = c[1];
                bool on = string.Equals(Settings.Color, value, StringComparison.OrdinalIgnoreCase);
                known |= on;
                Swatch(colors, c[0], c[2], on, delegate { Program.Set(delegate { Settings.Color = value; }); Refresh(); });
            }
            if (!known) Swatch(colors, "Your color", "#" + Settings.Resolve(0).ToString("X6"), true, delegate { });
            var plus = new Path { Data = Geometry.Parse("M0,6 H12 M6,0 V12"), Stroke = Ui.Paint("#43546A"), StrokeThickness = 2 };
            Add(colors, Ui.Tile(_w, "Tile", plus, "Mix a color", false, delegate { _busy = true; try { Program.PickColor(); } finally { _busy = false; } _w.Activate(); Refresh(); }), 34);

            StackPanel widths = Get<StackPanel>("Widths");
            widths.Children.Clear();
            foreach (float f in new float[] { 1, 2, 3 })
            {
                float width = f;
                var bar = new Rectangle { Width = 1 + width * 1.4, Height = 20, RadiusX = 1.5, RadiusY = 1.5, Fill = Ui.Paint("#14202E") };
                Add(widths, Ui.Tile(_w, "Tile", bar, width == 1 ? "Thin" : width == 2 ? "Medium" : "Bold", Settings.Width == width, delegate { Program.Set(delegate { Settings.Width = width; }); Refresh(); }), 36);
            }
        }

        static void Add(StackPanel p, Button b, double width) { b.Width = width; b.Height = 40; p.Children.Add(b); }

        void Swatch(StackPanel p, string name, string hex, bool on, Action click)
        {
            var bar = new Rectangle { Width = 7, Height = 24, RadiusX = 3, RadiusY = 3, Fill = Ui.Paint(hex) };
            Add(p, Ui.Tile(_w, "Tile", bar, name, on, click), 34);
        }

        void Speed(System.Windows.Controls.Primitives.UniformGrid g, string name, float v, string curve)
        {
            bool on = Math.Abs(Settings.Speed - v) < 0.5;
            var s = new StackPanel();
            s.Children.Add(new Path { Data = Geometry.Parse(curve), Stroke = Ui.Paint(on ? "#0A6FD8" : "#52657A"), StrokeThickness = 2.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 64, Height = 25 });
            s.Children.Add(new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 0) });
            Button b = Ui.Tile(_w, "Tile", s, name, on, delegate { Program.Set(delegate { Settings.Speed = v; }); Refresh(); });
            b.Margin = new Thickness(2, 0, 2, 0);
            g.Children.Add(b);
        }
    }

    /// <summary>Everything else: fine control over the feel, and how GlideType runs.</summary>
    sealed class SettingsWindow
    {
        static SettingsWindow _open;
        const float SlowSpeed = 18, SpeedStep = 0.72f; // slider 0..100 covers speeds 18..90
        const double Inset = 20, Travel = 280;         // how far the dot moves within the 320 px pad
        readonly Window _w;
        bool _loading, _dirty;

        public static void Open()
        {
            if (_open == null) { _open = new SettingsWindow(); _open._w.Show(); }
            if (_open._w.WindowState == WindowState.Minimized) _open._w.WindowState = WindowState.Normal;
            _open._w.Activate();
        }

        T Get<T>(string n) where T : class { return _w.FindName(n) as T; }

        internal SettingsWindow()
        {
            _w = Ui.Load("SettingsWindow.xaml");
            Action told = ShowUpdate;
            Updates.Changed += told;
            _w.Closed += delegate { Updates.Changed -= told; _open = null; Save(); };
            Ui.Bind(Get<CheckBox>("AutoUpdate"), () => Settings.Updates, delegate { Program.Set(delegate { Settings.Updates = !Settings.Updates; }); });
            Get<Button>("UpdateBtn").Click += delegate { if (Updates.Available != null) Updates.OpenPage(); else Updates.Check(); };
            _w.Activated += delegate { Refresh(); };
            Get<Button>("CloseBtn").Click += delegate { _w.Close(); };
            Get<Button>("MinBtn").Click += delegate { _w.WindowState = WindowState.Minimized; };
            Get<Slider>("SpeedS").ValueChanged += delegate { if (!_loading) Feel(SlowSpeed + (float)Get<Slider>("SpeedS").Value * SpeedStep, Settings.Stretch); };
            Get<Slider>("StretchS").ValueChanged += delegate { if (!_loading) Feel(Settings.Speed, (float)Get<Slider>("StretchS").Value); };

            Canvas pad = Get<Canvas>("Pad");
            pad.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { pad.CaptureMouse(); Drag(e.GetPosition(pad)); };
            pad.MouseMove += delegate(object s, MouseEventArgs e) { if (pad.IsMouseCaptured) Drag(e.GetPosition(pad)); };
            pad.MouseLeftButtonUp += delegate { pad.ReleaseMouseCapture(); Save(); };

            Ui.Bind(Get<CheckBox>("Auto"), Program.AutoStart, delegate { Program.ToggleAutoStart(); Refresh(); });
            Ui.Bind(Get<CheckBox>("Blink"), () => Settings.Blink, delegate { Program.Set(delegate { Settings.Blink = !Settings.Blink; }); });
            Ui.Bind(Get<CheckBox>("Recordable"), () => Settings.Recordable || !Overlay.CanHide, delegate { Program.Set(delegate { Settings.Recordable = !Settings.Recordable; }); });
            if (!Overlay.CanHide)
            {
                Get<CheckBox>("Recordable").IsEnabled = false;
                Get<CheckBox>("Recordable").ToolTip = "Always on in Windows 10.";
            }
            Get<Button>("ReportBtn").Click += delegate { Report.Open(true); };
            Get<Button>("Admin").Click += delegate { Save(); Program.Elevate(); };
            Get<Button>("Jump").Click += delegate
            {
                TextBox t = Get<TextBox>("Try");
                t.Focus();
                t.Select(t.CaretIndex > t.Text.Length / 2 ? 0 : t.Text.Length, 0);
            };
            Refresh();
        }

        static double Clamp(double v) { return Math.Max(0, Math.Min(100, v)); }

        void Drag(Point p)
        {
            Feel(SlowSpeed + (float)Clamp((p.X - Inset) / Travel * 100) * SpeedStep, (float)Clamp((320 - Inset - p.Y) / Travel * 100));
        }

        void Feel(float speed, float stretch)
        {
            Settings.Speed = speed; Settings.Stretch = stretch; // applied live, written to disk when done
            _dirty = true;
            Refresh();
            if (!Get<Canvas>("Pad").IsMouseCaptured) Save();
        }

        void Save() { if (_dirty) { _dirty = false; Settings.Save(); } }

        void Refresh()
        {
            _loading = true;
            double x = Clamp((Settings.Speed - SlowSpeed) / SpeedStep), y = Settings.Stretch;
            Get<Slider>("SpeedS").Value = x; Get<Slider>("StretchS").Value = y;
            double px = Inset + x / 100 * Travel, py = 320 - Inset - y / 100 * Travel;
            Canvas.SetLeft(Get<Ellipse>("Dot"), px - 14); Canvas.SetTop(Get<Ellipse>("Dot"), py - 14);
            Get<Line>("VLine").X1 = Get<Line>("VLine").X2 = px; Get<Line>("HLine").Y1 = Get<Line>("HLine").Y2 = py;
            Get<CheckBox>("Auto").IsChecked = Program.AutoStart();
            Get<CheckBox>("Blink").IsChecked = Settings.Blink;
            Get<CheckBox>("AutoUpdate").IsChecked = Settings.Updates;
            ShowUpdate();
            Get<CheckBox>("Recordable").IsChecked = Settings.Recordable || !Overlay.CanHide;
            _loading = false;

            StackPanel presets = Get<StackPanel>("Presets");
            presets.Children.Clear();
            Preset(presets, "Snappy", 70, 40); Preset(presets, "Smooth", 45, 40); Preset(presets, "Floaty", 26, 40); Preset(presets, "No stretch", 70, 0);

            WrapPanel off = Get<WrapPanel>("Off");
            off.Children.Clear();
            foreach (string s in Settings.Excluded)
            {
                string app = s;
                Button b = Ui.Tile(_w, "Quiet", Ui.Friendly(app) + "  ×", "Turn GlideType back on in " + app, false, delegate { Program.Exclude(app, false); Refresh(); });
                b.Background = Brushes.White; b.Margin = new Thickness(0, 0, 8, 0);
                off.Children.Add(b);
            }
            Get<TextBlock>("OffLabel").Text = Settings.Excluded.Count == 0 ? "On in every app. To turn it off in one, click the GlideType icon while you are using that app." : "Turned off in";
            DrawFilm();
        }

        void ShowUpdate()
        {
            string v = Updates.Available;
            Get<Button>("UpdateBtn").Content = v != null ? "Get GlideType " + v : "Check now";
            Get<TextBlock>("UpdateText").Text = v != null ? "" : Updates.Status != "" ? Updates.Status : "Version " + Updates.CurrentText;
        }

        void Preset(StackPanel p, string name, float speed, float stretch)
        {
            bool on = Math.Abs(Settings.Speed - speed) < 0.5 && Math.Abs(Settings.Stretch - stretch) < 0.5;
            Button b = Ui.Tile(_w, "Quiet", name, name, on, delegate { Feel(speed, stretch); });
            b.Margin = new Thickness(8, 0, 0, 0);
            p.Children.Add(b);
        }

        /// <summary>Where the cursor is on each frame of a jump, using the overlay's own motion.</summary>
        void DrawFilm()
        {
            Canvas film = Get<Canvas>("Film");
            film.Children.Clear();
            const double end = 448, height = 128, fps = 60;
            Spring lead = new Spring(), trail = new Spring();
            lead.Set(2); trail.Set(2);
            Brush blue = Ui.Paint("#0A6FD8"), ink = Ui.Paint("#52657A");
            film.Children.Add(new Line { X1 = 0, X2 = 456, Y1 = height + 18, Y2 = height + 18, Stroke = Ui.Paint("#A9BACB") });
            int ms = 0;
            for (int n = 0; n < 90; n++)
            {
                if (n < 24)
                {
                    double back = Math.Max(0, lead.Pos - trail.Pos);
                    var r = new Rectangle { Width = 4 + back, Height = height, RadiusX = 2, RadiusY = 2, Fill = blue, Opacity = Math.Min(1, 0.18 + n * 0.05) };
                    Canvas.SetLeft(r, lead.Pos - back); Canvas.SetTop(r, 6);
                    film.Children.Add(r);
                    film.Children.Add(new Line { X1 = lead.Pos + 2, X2 = lead.Pos + 2, Y1 = height + 13, Y2 = height + 23, Stroke = ink, StrokeThickness = 1.5 });
                }
                lead.Step(end, Settings.Speed, 1 / fps); trail.Step(end, Settings.Speed * (1 - Settings.Stretch * 0.007), 1 / fps);
                double most = height * Settings.Stretch * 0.0075;
                if (lead.Pos - trail.Pos > most) trail.Pos = lead.Pos - most;
                if (ms == 0 && end - trail.Pos < 4) ms = (int)Math.Round((n + 1) * 1000 / fps);
            }
            Get<TextBlock>("Ms").Text = "lands in " + ms + " ms";
        }
    }
}
