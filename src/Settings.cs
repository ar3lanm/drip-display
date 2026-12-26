using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace DripDisplay
{
    /// <summary>User choices, kept in settings.ini next to the program (or in AppData if that folder is read-only).</summary>
    sealed class Settings
    {
        public volatile bool Glass = true, HideLabels = false, Split = true;
        /// <summary>The look of the glass, 0..100 each.</summary>
        public volatile int Frost = 30, Shine = 65, Opacity = 15;
        /// <summary>Culture code from Texts; English until the user picks another one.</summary>
        public volatile string Language = "en";
        /// <summary>Changes whenever the look changes, so the glass knows to redraw.</summary>
        public volatile int Stamp = 1;

        public static readonly string ExePath = Assembly.GetExecutingAssembly().Location;
        public static readonly string Folder = FindFolder();
        static readonly string FilePath = Path.Combine(Folder, "settings.ini");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Drip Display";

        static string FindFolder()
        {
            string own = Path.GetDirectoryName(ExePath);
            try
            {
                using (new FileStream(Path.Combine(own, "write.test"), FileMode.Create, FileAccess.Write, FileShare.None, 8, FileOptions.DeleteOnClose)) { }
                return own;
            }
            catch (Exception)
            {
                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Drip Display");
                try { Directory.CreateDirectory(data); } catch (Exception) { }
                return data;
            }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                var d = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
                s.Glass = Get(d, "glass", 1, 1) == 1;
                s.HideLabels = Get(d, "hideLabels", 0, 1) == 1;
                s.Split = Get(d, "split", 1, 1) == 1;
                s.Frost = Get(d, "frost", s.Frost, 100);
                s.Shine = Get(d, "shine", s.Shine, 100);
                s.Opacity = Get(d, "opacity", s.Opacity, 100);
                string code;
                if (d.TryGetValue("language", out code)) s.Language = Texts.Find(code).Code;
            }
            catch (Exception x) { Log.Write(x); }
            return s;
        }

        static int Get(Dictionary<string, string> d, string k, int def, int max)
        {
            string t; int v;
            if (!d.TryGetValue(k, out t) || !int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return def;
            return Math.Max(0, Math.Min(max, v));
        }

        public void Save()
        {
            try
            {
                Func<string, int, string> line = delegate(string k, int v) { return k + "=" + v.ToString(CultureInfo.InvariantCulture); };
                File.WriteAllLines(FilePath, new[] {
                    line("glass", Glass ? 1 : 0), line("hideLabels", HideLabels ? 1 : 0), line("split", Split ? 1 : 0),
                    line("frost", Frost), line("shine", Shine), line("opacity", Opacity), "language=" + Language });
            }
            catch (Exception x) { Log.Write(x); }
        }

        static string RunCommand { get { return "\"" + ExePath + "\" --tray"; } }

        public static bool Autostart
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(RunName) != null;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue(RunName, RunCommand);
                    else k.DeleteValue(RunName, false);
            }
        }

        /// <summary>If the program was moved to another folder, Windows should start it from there.</summary>
        public static void RepairAutostart()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k != null && k.GetValue(RunName) != null && !RunCommand.Equals(k.GetValue(RunName) as string, StringComparison.OrdinalIgnoreCase))
                        k.SetValue(RunName, RunCommand);
            }
            catch (Exception x) { Log.Write(x); }
        }
    }

    static class Log
    {
        static readonly object gate = new object();
        public static void Write(Exception x)
        {
            try
            {
                string f = Path.Combine(Settings.Folder, "error.log");
                lock (gate)
                {
                    if (File.Exists(f) && new FileInfo(f).Length > 200000) File.Delete(f);
                    File.AppendAllText(f, DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " " + x + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}
