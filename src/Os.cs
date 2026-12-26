using System;

namespace DripDisplay
{
    /// <summary>What this version of Windows can do. Everything that differs between Windows 10 and 11 is decided here.</summary>
    static class Os
    {
        static readonly int build = Environment.OSVersion.Version.Build;

        /// <summary>
        /// The Windows 10 taskbar is a classic window: its buttons fill the whole height, and it has
        /// one plain background colour. In Windows 11 the buttons float and the background varies.
        /// </summary>
        public static bool ClassicTaskbar { get { return build < 22000; } }

        /// <summary>Windows blurs what is behind a window by itself (Windows 11 22H2 and later).</summary>
        public static bool WindowBlur { get { return build >= 22621; } }

        /// <summary>A window can be left out of screen copies (Windows 10 2004 and later). Before, it would turn black in them.</summary>
        public static bool HideFromCapture { get { return build >= 19041; } }
    }

    /// <summary>Finds the window that shows the wallpaper.</summary>
    static class Wallpaper
    {
        /// <param name="ignore">Our own window, if there is one inside the desktop.</param>
        /// <param name="withIcons">True if the picture will contain the desktop icons too.</param>
        public static IntPtr Find(IntPtr ignore, out bool withIcons)
        {
            withIcons = false;
            IntPtr list = DesktopLabels.FindList(), root = list == IntPtr.Zero ? Native.FindWindow("Progman", null) : Native.GetAncestor(list, 2);
            RECT area;
            if (root == IntPtr.Zero || !Native.GetWindowRect(root, out area)) return IntPtr.Zero;

            // Windows 10 with a live wallpaper: the icons move to a window of their own, and the wallpaper is in the next one.
            if (Native.ClassOf(root) == "WorkerW")
            {
                IntPtr behind = Native.FindWindowEx(IntPtr.Zero, root, "WorkerW", null);
                if (behind != IntPtr.Zero && Covers(behind, area)) return behind;
                behind = Native.FindWindow("Progman", null);
                if (behind != IntPtr.Zero && Covers(behind, area)) return behind;
            }

            // Windows 11 with a live wallpaper: it sits behind the icons in the same window.
            for (IntPtr h = Native.GetWindow(root, 5); h != IntPtr.Zero; h = Native.GetWindow(h, Native.GW_NEXT))
            {
                string cls = Native.ClassOf(h);
                if (h != ignore && cls != "SHELLDLL_DefView" && cls != "WorkerW" && Covers(h, area)) return h;
            }
            withIcons = true;
            return root;
        }

        static bool Covers(IntPtr h, RECT area)
        {
            RECT r;
            return Native.IsWindowVisible(h) && Native.GetWindowRect(h, out r) && r.L <= area.L && r.T <= area.T && r.R >= area.R && r.B >= area.B;
        }

        /// <summary>Copies one part of the screen's wallpaper.</summary>
        public static bool Capture(Dib to, RECT part, IntPtr ignore, out bool withIcons)
        {
            IntPtr h = Find(ignore, out withIcons);
            RECT p;
            if (h == IntPtr.Zero || !Native.GetWindowRect(h, out p) || p.W <= 0 || p.H <= 0) return false;
            if (p.W == to.W && p.H == to.H && p.L == part.L && p.T == part.T) return Native.PrintWindow(h, to.Dc, 2);
            using (var d = new Dib(p.W, p.H))
                return Native.PrintWindow(h, d.Dc, 2) && Native.BitBlt(to.Dc, 0, 0, to.W, to.H, d.Dc, part.L - p.L, part.T - p.T, 0x00CC0020);
        }
    }
}
