using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace GlideTypeSetup
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool silent = Has(args, "--silent"), remove = Has(args, "--uninstall");
            int from = Array.IndexOf(args, "--from");
            if (from >= 0 && from + 1 < args.Length) Installer.Dir = args[from + 1];

            if (remove && from < 0)
            {
                // A program cannot delete itself, or be waiting, so carry on from a temporary copy and leave.
                string self = Assembly.GetExecutingAssembly().Location, temp = Path.Combine(Path.GetTempPath(), "GlideTypeUninstall.exe");
                File.Copy(self, temp, true);
                Process.Start(new ProcessStartInfo(temp, "--uninstall --from \"" + Path.GetDirectoryName(self) + "\"" + (silent ? " --silent" : "")) { UseShellExecute = false });
                return 0;
            }
            try
            {
                if (silent)
                {
                    if (remove) Installer.Uninstall(false);
                    else
                    {
                        Dictionary<string, string> s = Installer.CurrentSettings();
                        Installer.Install(s, Installer.Installed || Installer.OldInstalled ? Installer.StartsWithWindows() : true);
                        Installer.Launch();
                    }
                }
                else new Application().Run(new SetupWindow(remove).Window);
                return 0;
            }
            catch (Exception e)
            {
                if (!silent) MessageBox.Show(e.Message, "GlideType Setup");
                return 1;
            }
            finally { if (remove) DeleteSelfLater(); }
        }

        static bool Has(string[] a, string s) { return Array.IndexOf(a, s) >= 0; }

        static void DeleteSelfLater()
        {
            string self = Assembly.GetExecutingAssembly().Location;
            if (Path.GetFileName(self) != "GlideTypeUninstall.exe") return;
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del \"" + self + "\"") { CreateNoWindow = true, UseShellExecute = false });
        }
    }

    sealed class Choice
    {
        public string Key, Heading;
        public List<string[]> Items = new List<string[]>(); // label, setting value
        public int Picked;
        public Button Word;
        public string Value { get { return Items[Picked][1]; } }
    }

    sealed class SetupWindow
    {
        public readonly Window Window;
        readonly Dictionary<string, string> _settings = Installer.CurrentSettings();
        readonly Choice _color, _width, _speed, _stretch, _blink;
        readonly TextBlock _demo;
        readonly Rectangle _caret;
        Action<Choice> _preview = delegate { };

        T Get<T>(string n) where T : class { return Window.FindName(n) as T; }

        public SetupWindow(bool remove)
        {
            Window = (Window)XamlReader.Parse(Text("Window.xaml").Replace("<!--theme-->", Text("Theme.xaml")));
            Get<Button>("CloseBtn").Click += delegate { Window.Close(); };
            Get<Button>("MinBtn").Click += delegate { Window.WindowState = WindowState.Minimized; };
            Get<Button>("CancelBtn").Click += delegate { Window.Close(); };
            Get<Button>("DoneBtn").Click += delegate { Window.Close(); };
            Get<Button>("ReportBtn").Click += delegate { try { Process.Start(Installer.Exe, "--report"); } catch (Exception e) { MessageBox.Show(Window, "GlideType couldn’t be started. " + e.Message, "GlideType Setup"); } };
            Get<Button>("RemoveBtn").Click += delegate { Remove(); };
            Get<Button>("InstallBtn").Click += delegate { Install(); };
            _demo = Get<TextBlock>("Demo");
            _caret = Get<Rectangle>("DemoCaret");

            _color = Make("color", "blue", "blue=blue", "violet=#7A3FD1", "orange=#D45F00", "text-colored=text");
            _width = Make("width", "2", "thin=1", "medium=2", "bold=3");
            _speed = Make("speed", "70", "snappy=70", "smooth=45", "floaty=26");
            _stretch = Make("stretch", "40", "stretches=40", "keeps its shape=0");
            _blink = Make("blink", "1", "blinks softly=1", "never blinks=0");

            if (remove) { Show("Remove"); return; }

            WrapPanel p = Get<WrapPanel>("Sentence");
            Words(p, "My cursor is "); Word(p, _color); Words(p, " and "); Word(p, _width); Words(p, ". It feels ");
            Word(p, _speed); Words(p, ", "); Word(p, _stretch); Words(p, " as it moves and "); Word(p, _blink); Words(p, ".");
            Open(_speed);
            if (Installer.Installed || Installer.OldInstalled) Get<Button>("InstallBtn").Content = "Update";
            if (Installer.OldInstalled) Get<TextBlock>("Fine").Text = "Glide is now called GlideType. This replaces it and keeps your settings.";
            Get<CheckBox>("AutoStart").IsChecked = !(Installer.Installed || Installer.OldInstalled) || Installer.StartsWithWindows();
            if (Installer.Sandboxed)
            {
                Note("Please open GlideTypeSetup from File Explorer. Started from inside another app like this, Windows would hide GlideType from the rest of your PC.");
                Get<Button>("InstallBtn").IsEnabled = false;
            }
            Animate();
        }

        static string Text(string n) { using (var r = new StreamReader(new MemoryStream(Installer.Resource(n)))) return r.ReadToEnd(); }

        Choice Make(string key, string fallback, params string[] items)
        {
            var c = new Choice { Key = key };
            foreach (string i in items) c.Items.Add(i.Split('='));
            string v;
            if (!_settings.TryGetValue(key, out v) || v == "") v = fallback;
            if (key == "stretch" && v == "1") v = "40"; // early versions only had on and off
            c.Picked = c.Items.FindIndex(x => string.Equals(x[1], v, StringComparison.OrdinalIgnoreCase));
            // Something set up earlier that is not on the list, such as a custom colour, stays available.
            if (c.Picked < 0) { c.Items.Add(new[] { "how I set it", v }); c.Picked = c.Items.Count - 1; }
            return c;
        }

        static void Words(Panel p, string text)
        {
            // One element per word, so that the sentence can wrap anywhere.
            foreach (string w in text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                p.Children.Add(new TextBlock { Text = w, FontSize = 27, Margin = new Thickness(w == "." || w == "," ? 0 : 4, 0, 4, 8) });
        }

        void Word(Panel p, Choice c)
        {
            c.Word = new Button { Style = (Style)Window.Resources["Word"], FontSize = 27, Margin = new Thickness(0, 0, 0, 8) };
            c.Word.Click += delegate { Open(c); };
            p.Children.Add(c.Word);
            Label(c);
        }

        void Label(Choice c)
        {
            c.Word.Content = c.Items[c.Picked][0];
            if (c == _color) c.Word.Foreground = CaretBrush();
        }

        Brush CaretBrush()
        {
            string v = _color.Value;
            try { return (Brush)new BrushConverter().ConvertFromString(v == "blue" || v == "accent" ? "#0A6FD8" : v == "text" ? "#14202E" : v); }
            catch (Exception) { return Brushes.Black; }
        }

        void Open(Choice c)
        {
            foreach (Choice x in new[] { _color, _width, _speed, _stretch, _blink }) x.Word.Tag = x == c ? "on" : null;
            StackPanel p = Get<StackPanel>("Options");
            p.Children.Clear();
            for (int i = 0; i < c.Items.Count; i++)
            {
                int n = i;
                var b = new Button { Style = (Style)Window.Resources["Quiet"], Content = c.Items[i][0], Tag = i == c.Picked ? "on" : null, Margin = new Thickness(0, 0, 10, 0) };
                b.Click += delegate
                {
                    c.Picked = n;
                    Label(c);
                    for (int k = 0; k < p.Children.Count; k++) ((Button)p.Children[k]).Tag = k == n ? "on" : null;
                    _preview(c);
                };
                p.Children.Add(b);
            }
        }

        void Show(string page)
        {
            foreach (string n in new[] { "Welcome", "Done", "Remove" }) Get<Grid>(n).Visibility = n == page ? Visibility.Visible : Visibility.Collapsed;
        }

        void Note(string text) { Get<TextBlock>("Note").Text = text; }

        async void Install()
        {
            Button b = Get<Button>("InstallBtn");
            object label = b.Content;
            b.IsEnabled = false; b.Content = "Installing…"; Note("");
            foreach (Choice c in new[] { _color, _width, _speed, _stretch, _blink }) _settings[c.Key] = c.Value;
            _settings["enabled"] = "1";
            bool auto = Get<CheckBox>("AutoStart").IsChecked == true;
            try
            {
                await Task.Run(delegate { Installer.Install(_settings, auto); Installer.Launch(); });
                Show("Done");
                Get<TextBox>("Try").Focus();
                Get<Button>("InstallBtn").IsDefault = false;
            }
            catch (Exception e) { Note("GlideType couldn’t be installed. " + e.Message); b.Content = label; b.IsEnabled = true; }
        }

        async void Remove()
        {
            Button b = Get<Button>("RemoveBtn");
            bool keep = Get<CheckBox>("KeepSettings").IsChecked == true;
            b.IsEnabled = false; Get<TextBlock>("RemoveNote").Text = "";
            try
            {
                await Task.Run(delegate { Installer.Uninstall(keep); });
                Get<TextBlock>("RemoveTitle").Text = "GlideType is removed.";
                Get<TextBlock>("RemoveText").Text = keep ? "Your settings are saved in case you install it again." : "Nothing is left behind. Thanks for trying it.";
                Get<CheckBox>("KeepSettings").Visibility = Visibility.Hidden;
                b.Visibility = Visibility.Collapsed;
                Get<Button>("CancelBtn").Content = "Close";
            }
            catch (Exception e) { Get<TextBlock>("RemoveNote").Text = "GlideType couldn’t be removed. " + e.Message; b.IsEnabled = true; }
        }

        // The headline types itself, with the cursor behaving the way the sentence below describes.
        static readonly string[] Lines = { "Typing that glides.", "In every app.", "Try each feel below." };

        void Animate()
        {
            bool still = !SystemParameters.ClientAreaAnimation; // then it only moves when a choice is clicked
            _demo.Text = Lines[0];
            double a = -1, va = 0, b = 0, vb = 0, last = 0, moved = 0, next = 2.6;
            int line = 0; bool erasing = true;
            var clock = Stopwatch.StartNew();
            // Clicking a choice shows it at once: the cursor runs back to the start and hops along word by word,
            // or for blinking, rests where it is.
            var stops = new List<double>();
            double began = 0, until = 0;
            _preview = delegate(Choice c)
            {
                string t = _demo.Text = Lines[line];
                double now = clock.Elapsed.TotalSeconds;
                stops.Clear();
                if (c != _blink)
                {
                    stops.Add(3);
                    for (int i = 1; i <= t.Length; i++) if (i == t.Length || t[i] == ' ') stops.Add(Measure(t.Substring(0, i)) + 3);
                }
                began = now;
                moved = c == _blink ? now - 0.3 : now;
                until = now + (c == _blink ? 4 : stops.Count * Hop + 0.4);
                erasing = true; next = until + 2;
            };
            EventHandler tick = delegate
            {
                double now = clock.Elapsed.TotalSeconds, dt = Math.Min(0.03, now - last);
                last = now;
                if (!still && now > next)
                {
                    string t = _demo.Text;
                    if (erasing && t.Length > 0) { _demo.Text = t.Substring(0, t.Length - 1); next = now + 0.032; }
                    else if (erasing) { erasing = false; line = (line + 1) % Lines.Length; next = now + 0.25; }
                    else if (t.Length < Lines[line].Length) { _demo.Text = Lines[line].Substring(0, t.Length + 1); next = now + 0.085; }
                    else { erasing = true; next = now + 2.6; }
                }
                bool showing = now < until, rest = still && !showing;
                int hop = (int)((now - began) / Hop);
                double target = showing && hop < stops.Count ? stops[hop] : Measure(_demo.Text) + 3, w = Number(_speed);
                if (a < 0 || rest) { a = b = target; va = vb = 0; }
                else { Step(ref a, ref va, target, w, dt); Step(ref b, ref vb, target, w * (1 - Number(_stretch) * 0.007), dt); }
                double thick = Number(_width) * 3; // the headline is about three times the size of normal text
                Canvas.SetLeft(_caret, Math.Min(a, b));
                _caret.Width = thick + Math.Min(62 * Number(_stretch) * 0.0075, Math.Abs(a - b));
                _caret.Fill = CaretBrush();
                _caret.Opacity = _blink.Value == "0" || rest ? 1 : Blink(now - moved);
                if (Math.Abs(b - target) > 0.3) moved = now;
            };
            CompositionTarget.Rendering += tick;
            Window.Closed += delegate { CompositionTarget.Rendering -= tick; };
        }

        const double Hop = 0.42; // seconds; long enough for the slowest choice to arrive

        double Measure(string t)
        {
            return new FormattedText(t, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(_demo.FontFamily, _demo.FontStyle, _demo.FontWeight, _demo.FontStretch), _demo.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(_demo).PixelsPerDip).WidthIncludingTrailingWhitespace;
        }

        static double Number(Choice c) { double d; return double.TryParse(c.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : 1; }

        static double Blink(double idle)
        {
            double p = idle % 1.19;
            return p < 0.55 ? 1 : p < 0.71 ? 1 - (p - 0.55) / 0.16 : p < 1.03 ? 0 : (p - 1.03) / 0.16;
        }

        static void Step(ref double p, ref double v, double t, double w, double dt)
        {
            double d = p - t, k = v + w * d, e = Math.Exp(-w * dt);
            p = t + (d + k * dt) * e;
            v = (v - w * k * dt) * e;
        }
    }
}
