using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("GlideType Setup")]
[assembly: AssemblyProduct("GlideType")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace GlideTypeSetup
{
    /// <summary>Installs and removes GlideType for the current user. No administrator rights involved.</summary>
    static class Installer
    {
        public const string Version = "1.1.0";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

        public static string Name = "GlideType";
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\GlideType");

        public static string Exe { get { return Path.Combine(Dir, "GlideType.exe"); } }
        static string Ini { get { return Path.Combine(Dir, "glidetype.ini"); } }
        static string Remover { get { return Path.Combine(Dir, "Uninstall.exe"); } }
        static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk"); } }
        public static bool Installed { get { return File.Exists(Exe); } }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFullName(ref int len, System.Text.StringBuilder s);

        /// <summary>True when started from inside a packaged app, where Windows would hide our files from the rest of the PC.</summary>
        public static bool Sandboxed { get { int len = 0; return GetCurrentPackageFullName(ref len, null) != 15700; } }

        public static void Install(IDictionary<string, string> settings, bool startWithWindows)
        {
            Quit("GlideType");
            Directory.CreateDirectory(Dir);
            byte[] app = Resource("GlideType.exe");
            Retry(delegate { File.WriteAllBytes(Exe, app); });
            string self = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(self, Remover, StringComparison.OrdinalIgnoreCase)) Retry(delegate { File.Copy(self, Remover, true); });
            WriteSettings(settings);
            RemoveOldGlide();
            CreateShortcut();

            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (startWithWindows) k.SetValue(Name, "\"" + Exe + "\""); else k.DeleteValue(Name, false);

            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey + Name))
            {
                k.SetValue("DisplayName", Name);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("DisplayIcon", Exe);
                k.SetValue("Publisher", "GlideType");
                k.SetValue("InstallLocation", Dir);
                k.SetValue("UninstallString", "\"" + Remover + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + Remover + "\" --uninstall --silent");
                k.SetValue("EstimatedSize", (int)((app.Length + new FileInfo(self).Length) / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        public static void Launch()
        {
            Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true, WorkingDirectory = Dir });
            // Only say it is on if it stays on: an antivirus program may close a new app straight away.
            Thread.Sleep(1500);
            if (Process.GetProcessesByName("GlideType").Length == 0)
                throw new InvalidOperationException("It was copied, but closed as soon as it started. An antivirus program may have blocked it.");
        }

        /// <summary>Removes only what Install put there, and the folder only if nothing else is in it.</summary>
        public static void Uninstall(bool keepSettings)
        {
            Quit("GlideType");
            foreach (string f in new[] { Exe, Remover, Path.Combine(Dir, "glidetype.log"), Path.Combine(Dir, "glidetype-report.txt") }) { string x = f; Retry(delegate { File.Delete(x); }); }
            if (!keepSettings) File.Delete(Ini);
            if (Directory.Exists(Dir) && Directory.GetFileSystemEntries(Dir).Length == 0) Directory.Delete(Dir);
            // Leave entries alone that belong to a copy in another folder.
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null && ((k.GetValue(Name) as string) ?? "").IndexOf(Exe, StringComparison.OrdinalIgnoreCase) >= 0) k.DeleteValue(Name, false);
            bool ours;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey + Name))
                ours = k != null && string.Equals(k.GetValue("InstallLocation") as string, Dir, StringComparison.OrdinalIgnoreCase);
            if (!ours) return;
            File.Delete(Shortcut);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey + Name, false);
        }

        /// <summary>Settings of the installed copy, or else of a copy running from another folder.</summary>
        public static Dictionary<string, string> CurrentSettings()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string file = Ini;
            if (!File.Exists(file)) file = Path.Combine(OldDir, "glide.ini"); // only our app ever used this file name
            if (!File.Exists(file))
                foreach (Process p in Running("Glide")) file = Path.Combine(Path.GetDirectoryName(p.MainModule.FileName), "glide.ini");
            try
            {
                foreach (string line in File.ReadAllLines(file))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
            }
            catch (Exception) { /* none yet */ }
            return d;
        }

        public static bool StartsWithWindows()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && (k.GetValue(Name) != null || OldInstalled && ((k.GetValue(OldName) as string) ?? "").IndexOf(OldExe, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // Until version 1.0.5 GlideType was called Glide. An unrelated app has the same name and even the same folder,
        // so nothing called Glide is closed, changed or removed unless the file itself proves to be our old app.
        public static string OldDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Glide");
        public static string OldName = "Glide"; // its entries in Windows
        static string OldExe { get { return Path.Combine(OldDir, "Glide.exe"); } }
        public static bool OldInstalled { get { return Ours(OldExe, "Glide"); } }

        static bool Ours(string file, string name)
        {
            try
            {
                AssemblyName n = AssemblyName.GetAssemblyName(file);
                return n.Name == name && n.Version.Major == 1 && n.Version.Minor == 0 && n.Version.Build <= 5;
            }
            catch (Exception) { return false; } // missing, or not a .NET program
        }

        /// <summary>Our own running copies, under the present or the old name.</summary>
        static List<Process> Running(string name)
        {
            var l = new List<Process>();
            foreach (Process p in Process.GetProcessesByName(name))
                try { if (name != "Glide" || Ours(p.MainModule.FileName, name)) l.Add(p); }
                catch (Exception) { /* another user's, or running as administrator */ }
            return l;
        }

        static void RemoveOldGlide()
        {
            Quit("Glide");
            if (!OldInstalled) return;
            string remover = Path.Combine(OldDir, "Uninstall.exe");
            bool removerOurs = Ours(remover, "GlideSetup");
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null && ((k.GetValue(OldName) as string) ?? "").IndexOf(OldExe, StringComparison.OrdinalIgnoreCase) >= 0) k.DeleteValue(OldName, false);
            if (removerOurs)
            {
                bool listed;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey + OldName))
                    listed = k != null && ((k.GetValue("UninstallString") as string) ?? "") == "\"" + remover + "\" --uninstall";
                if (listed)
                {
                    Registry.CurrentUser.DeleteSubKeyTree(UninstallKey + OldName, false);
                    File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), OldName + ".lnk"));
                }
                Retry(delegate { File.Delete(remover); });
            }
            foreach (string f in new[] { "Glide.exe", "glide.ini", "glide.log", "glide-report.txt" }) { string x = Path.Combine(OldDir, f); Retry(delegate { File.Delete(x); }); }
            if (Directory.GetFileSystemEntries(OldDir).Length == 0) Directory.Delete(OldDir);
        }

        static void WriteSettings(IDictionary<string, string> s)
        {
            var lines = new List<string>();
            foreach (var kv in s) lines.Add(kv.Key + "=" + kv.Value);
            File.WriteAllLines(Ini, lines);
        }

        static void Quit(string name)
        {
            List<Process> running = Running(name);
            try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(name + ".Quit")) if (running.Count > 0) e.Set(); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException(name + " is running as administrator. Quit it from its icon by the clock, then try again."); }
            catch (WaitHandleCannotBeOpenedException) { }
            foreach (Process p in running)
                try { p.WaitForExit(4000); } catch (Exception) { /* not ours to wait for */ }
        }

        static void CreateShortcut()
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
            Type l = link.GetType();
            l.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { Exe });
            l.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Dir });
            l.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Smooth text cursor" });
            l.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }

        static void Retry(Action a)
        {
            // A program that just closed, or a virus scanner, can hold a file for a moment.
            for (int i = 0; ; i++)
                try { a(); return; }
                catch (DirectoryNotFoundException) { return; }
                catch (Exception e) { if (i >= 10 || !(e is IOException || e is UnauthorizedAccessException)) throw; Thread.Sleep(200); }
        }

        public static byte[] Resource(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                var b = new byte[s.Length];
                int n = 0;
                while (n < b.Length) n += s.Read(b, n, b.Length - n);
                return b;
            }
        }
    }
}
