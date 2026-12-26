using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DripDisplay
{
    /// <summary>
    /// Installs and removes the program for the current user; no administrator needed.
    ///
    /// There is no separate setup program: DripDisplay-Setup.exe is this same file under another
    /// name, and that name is what makes it install itself instead of just running.
    /// </summary>
    static class Installer
    {
        const string AppName = "Drip Display", ExeName = "DripDisplay.exe";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DripDisplay";

        static readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
        static readonly string target = Path.Combine(folder, ExeName);
        static readonly string shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");

        public static bool IsSetup
        {
            get { return Path.GetFileNameWithoutExtension(Settings.ExePath).IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        /// <summary>Copies the program into place, adds it to Start and to the list of installed apps, and starts it.</summary>
        public static void Install(Action askToQuit)
        {
            try
            {
                WaitForOthers(askToQuit);
                Directory.CreateDirectory(folder);
                Retry(delegate { File.Copy(Settings.ExePath, target, true); });
                // A downloaded file carries a "from the internet" mark, and Windows would ask again at every start.
                Native.DeleteFile(target + ":Zone.Identifier");
                MakeShortcut();
                using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", AppName);
                    k.SetValue("DisplayIcon", target);
                    k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
                    k.SetValue("Publisher", AppName);
                    k.SetValue("InstallLocation", folder);
                    k.SetValue("UninstallString", "\"" + target + "\" --uninstall");
                    k.SetValue("EstimatedSize", (int)(new FileInfo(target).Length / 1024), RegistryValueKind.DWord);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = folder })) { }
            }
            catch (Exception x)
            {
                MessageBox.Show("Drip Display could not be installed.\n\n" + x.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>Puts Windows back to normal and removes everything Install made, and nothing else.</summary>
        public static void Uninstall(Action askToQuit)
        {
            WaitForOthers(askToQuit);
            Quietly(delegate { Settings.Autostart = false; });
            Quietly(delegate { File.Delete(shortcut); });
            Quietly(delegate { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); });
            foreach (string name in new[] { "settings.ini", "error.log" })
            {
                string f = Path.Combine(folder, name);
                Quietly(delegate { File.Delete(f); });
            }
            // A running program cannot delete itself, so a command prompt does it a moment later.
            // "rd" without /s removes the folder only if nothing else is in it.
            if (string.Equals(Settings.ExePath, target, StringComparison.OrdinalIgnoreCase))
                Quietly(delegate
                {
                    using (Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del \"" + target + "\" & rd \"" + folder + "\"")
                        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() })) { }
                });
        }

        /// <summary>Asks running copies to quit, which restores the taskbar and names, and waits until they are gone.</summary>
        static void WaitForOthers(Action askToQuit)
        {
            int me = Process.GetCurrentProcess().Id;
            askToQuit();
            for (int i = 0; i < 80; i++)
            {
                bool any = false;
                foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
                    using (p) if (p.Id != me) any = true;
                if (!any) return;
                Thread.Sleep(100);
            }
        }

        static void MakeShortcut()
        {
            // The Windows Script Host object is the shortest way to write a .lnk file.
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object link = null;
            try
            {
                link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcut });
                Set(link, "TargetPath", target);
                Set(link, "WorkingDirectory", folder);
                Set(link, "Description", "Liquid glass for the taskbar and desktop icons");
                link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                Marshal.ReleaseComObject(shell);
            }
        }

        static void Set(object o, string name, object value)
        {
            o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new[] { value });
        }

        static void Retry(Action act)
        {
            for (int i = 0; ; i++)
            {
                try { act(); return; }
                catch (IOException) { if (i == 20) throw; Thread.Sleep(150); }
            }
        }

        static void Quietly(Action act)
        {
            try { act(); } catch (Exception x) { Debug.WriteLine(x); }
        }
    }
}
