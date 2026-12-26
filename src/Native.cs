using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DripDisplay
{
    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int L, T, R, B;
        public int W { get { return R - L; } }
        public int H { get { return B - T; } }
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PT { public int X, Y; public PT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BLEND { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)]
    struct BMI
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant;
        public int Colors;
    }

    static class Native
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc e, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint c);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out PT p);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint k, byte a, uint f);
        [DllImport("user32.dll")] public static extern bool GetLayeredWindowAttributes(IntPtr h, out uint k, out byte a, out uint f);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
        [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref PT pos, ref PT size, IntPtr src, ref PT srcPos, int key, ref BLEND b, int flags);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pos, ref PT size, IntPtr src, ref PT srcPos, int key, ref BLEND b, int flags);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref COMPOSITION c);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int k);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("shell32.dll")] public static extern int ILGetSize(IntPtr pidl);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool DeleteFile(string path);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DefWindowProcW")] public static extern IntPtr DefWindowProc(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, IntPtr l, uint f, uint ms, out IntPtr res);

        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BMI b, uint usage, out IntPtr bits, IntPtr sec, uint off);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint op);

        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] public static extern int DwmGetWindowRect(IntPtr h, int a, out RECT v, int s);
        [DllImport("dwmapi.dll")] public static extern int DwmFlush();
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int memcmp(IntPtr a, IntPtr b, UIntPtr n);
        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr memcpy(IntPtr a, IntPtr b, UIntPtr n);

        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr memset(IntPtr a, int v, UIntPtr n);

        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
        public const uint GW_NEXT = 2, GW_PREV = 3;

        [StructLayout(LayoutKind.Sequential)] struct ACCENT { public int State, Flags; public uint Color; public int Animation; }
        [StructLayout(LayoutKind.Sequential)] struct COMPOSITION { public int Attribute; public IntPtr Data; public int Size; }

        /// <summary>Blurs what is behind one of our own windows, the way Windows 10 does it for its menus.</summary>
        public static void BlurBehind(IntPtr h)
        {
            var a = new ACCENT { State = 3 }; // ACCENT_ENABLE_BLURBEHIND
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(a));
            try
            {
                Marshal.StructureToPtr(a, p, false);
                var c = new COMPOSITION { Attribute = 19, Data = p, Size = Marshal.SizeOf(a) };
                SetWindowCompositionAttribute(h, ref c);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public static string ClassOf(IntPtr h)
        {
            var s = new StringBuilder(128);
            GetClassName(h, s, 128);
            return s.ToString();
        }
        public static bool IsCloaked(IntPtr h)
        {
            int c;
            return DwmGetWindowAttribute(h, 14, out c, 4) == 0 && c != 0;
        }
        /// <summary>The rectangle the user actually sees (no invisible resize borders).</summary>
        public static RECT FrameRect(IntPtr h)
        {
            RECT r;
            if (DwmGetWindowRect(h, 9, out r, 16) != 0) GetWindowRect(h, out r);
            return r;
        }
    }

    /// <summary>32-bit top-down bitmap with direct pixel access.</summary>
    sealed class Dib : IDisposable
    {
        public readonly int W, H;
        public readonly IntPtr Dc, Bits;
        readonly IntPtr bmp, old;

        public Dib(int w, int h)
        {
            W = w; H = h;
            var b = new BMI { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
            Dc = Native.CreateCompatibleDC(IntPtr.Zero);
            bmp = Native.CreateDIBSection(Dc, ref b, 0, out Bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero) { Native.DeleteDC(Dc); throw new OutOfMemoryException("CreateDIBSection"); }
            old = Native.SelectObject(Dc, bmp);
        }
        public UIntPtr Bytes { get { return (UIntPtr)(uint)(W * H * 4); } }
        public void Dispose()
        {
            Native.SelectObject(Dc, old);
            Native.DeleteObject(bmp);
            Native.DeleteDC(Dc);
        }
    }
}
