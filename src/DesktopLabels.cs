using System;

namespace DripDisplay
{
    /// <summary>
    /// Shows or hides the names under the desktop icons, using the desktop list's own
    /// "hide labels" style. No file or shortcut is renamed.
    /// </summary>
    static class DesktopLabels
    {
        const int LVM_SETEXTENDEDLISTVIEWSTYLE = 0x1036, LVM_GETEXTENDEDLISTVIEWSTYLE = 0x1037;
        const int LVS_EX_HIDELABELS = 0x20000;

        public static IntPtr FindList()
        {
            IntPtr view = Native.FindWindowEx(Native.FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero)
                Native.EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    view = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    return view == IntPtr.Zero;
                }, IntPtr.Zero);
            return view == IntPtr.Zero ? IntPtr.Zero : Native.FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
        }

        static bool Send(IntPtr h, int msg, int w, int l, out IntPtr res)
        {
            return Native.SendMessageTimeout(h, msg, (IntPtr)w, (IntPtr)l, 2, 500, out res) != IntPtr.Zero;
        }

        /// <summary>Puts the names in the wanted state if they are not already. Returns false if that failed.</summary>
        public static bool Apply(bool hidden)
        {
            IntPtr list = FindList(), res;
            if (list == IntPtr.Zero || !Send(list, LVM_GETEXTENDEDLISTVIEWSTYLE, 0, 0, out res)) return false;
            if ((((long)res & LVS_EX_HIDELABELS) != 0) == hidden) return true;
            return Send(list, LVM_SETEXTENDEDLISTVIEWSTYLE, LVS_EX_HIDELABELS, hidden ? LVS_EX_HIDELABELS : 0, out res);
        }
    }
}
