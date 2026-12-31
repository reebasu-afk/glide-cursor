using System;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace GlideType
{
    /// <summary>
    /// Looks up the number of the newest release on GitHub. It sends nothing about the user, and never downloads
    /// or runs anything: a newer version only adds a link to the download page.
    /// </summary>
    static class Updates
    {
        const string Page = "https://github.com/reebasu-afk/glidetype/releases/latest";
        static string _address = Page; // tests point this at a local server
        static SynchronizationContext _ui;
        static System.Windows.Forms.Timer _timer;
        static bool _busy;

        public static string Status = "";
        public static event Action Changed;

        static Version Current { get { return Three(typeof(Updates).Assembly.GetName().Version); } }
        public static string CurrentText { get { return Current.ToString(3); } }

        /// <summary>The newer version's number, or null.</summary>
        public static string Available
        {
            get
            {
                Version v;
                return Version.TryParse(Settings.Latest, out v) && Three(v) > Current ? Three(v).ToString(3) : null;
            }
        }

        static Version Three(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }

        public static void Start(SynchronizationContext ui)
        {
            _ui = ui;
            _timer = new System.Windows.Forms.Timer { Interval = 60 * 1000 }; // not while Windows is still starting up
            _timer.Tick += delegate
            {
                _timer.Interval = 60 * 60 * 1000;
                long since = Hour() - Settings.Checked;
                if (Settings.Updates && (since >= 24 || since < 0)) Check();
            };
            _timer.Start();
        }

        static long Hour() { return DateTime.UtcNow.Ticks / TimeSpan.TicksPerHour; }

        public static void Check()
        {
            if (_busy) return;
            _busy = true;
            Tell("Checking…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string found = null;
                try { found = Ask(); } catch (Exception) { /* offline, most likely */ }
                _ui.Post(delegate
                {
                    _busy = false;
                    Settings.Checked = Hour(); // also after a failure, so that being offline does not mean asking all day
                    if (found != null) Settings.Latest = found;
                    Settings.Save();
                    Tell(found == null ? "Couldn't check. Try again later." : Available == null ? "You have the newest version." : "");
                }, null);
            });
        }

        /// <summary>GitHub forwards the "latest" address to one that ends in the version, such as /releases/tag/v1.0.4.</summary>
        static string Ask()
        {
            var r = (HttpWebRequest)WebRequest.Create(_address);
            r.Method = "HEAD";
            r.UserAgent = "GlideType";
            r.Timeout = 10000;
            using (WebResponse a = r.GetResponse())
            {
                Match m = Regex.Match(a.ResponseUri.AbsolutePath, @"/releases/tag/v?(\d{1,5}(\.\d{1,5}){1,3})$");
                return m.Success ? m.Groups[1].Value : null;
            }
        }

        static void Tell(string s) { Status = s; if (Changed != null) Changed(); }

        public static void OpenPage()
        {
            try { Process.Start(new ProcessStartInfo(Page) { UseShellExecute = true }); }
            catch (Exception e) { MessageBox.Show("The download page couldn't be opened. " + e.Message + "\n\n" + Page, "GlideType"); }
        }
    }
}
