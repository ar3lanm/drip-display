using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DripDisplay
{
    /// <summary>
    /// While the names are hidden, shows every desktop icon larger, on an iPhone-like glass tile.
    ///
    /// The real icons are not resized or moved: resizing them in Windows changes the grid and can
    /// scramble the layout. The tiles are a click-through picture on top of them, inside the
    /// desktop window, so clicking, dragging and "show desktop" keep working.
    /// </summary>
    sealed unsafe class DesktopGlass
    {
        /// <summary>The picture's window. It lives on its own thread that never does any work, because Explorer waits for it.</summary>
        sealed class Overlay : NativeWindow
        {
            public Overlay(IntPtr parent)
            {
                // WS_CHILD | WS_CLIPSIBLINGS; layered | transparent | noactivate
                CreateHandle(new CreateParams { Caption = "Drip Display icons", Parent = parent, Style = 0x40000000 | 0x04000000, ExStyle = 0x80000 | 0x20 | 0x08000000 });
            }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == 0x82) Application.ExitThread(); // WM_NCDESTROY
            }
        }
        sealed class Icon
        {
            public string Key;
            public PT Pos;
            public Bitmap Image; // trimmed to what is visible
            public bool Fills;   // square artwork that becomes the whole tile, like an iPhone app
            public bool Bin;
            public byte[] Art;   // the picture as it sits in a tile, premultiplied
            public int ArtSize;
        }

        static readonly byte[] BinId = { 0x40, 0xF0, 0x5F, 0x64, 0x81, 0x50, 0x1B, 0x10, 0x9F, 0x08, 0x00, 0xAA, 0x00, 0x2F, 0x95, 0x4E };

        readonly Settings settings;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        Thread worker;
        volatile bool stop, wanted, greet = true;

        IFolderView2 view;
        IntPtr progman, list, window;
        List<Icon> icons = new List<Icon>();
        readonly Dictionary<string, Icon> cache = new Dictionary<string, Icon>();
        int iconSize = 48, listed = -1, tile, pad, cell;
        double scale = 1;
        Dib back, backOld, screen, atlas;
        RECT area;

        // One tile's glass, the same for all of them.
        float[] rim, bendX, bendY;
        byte[] cover, shadow;
        readonly List<RECT> drawn = new List<RECT>();

        public DesktopGlass(Settings s) { settings = s; }

        public void Start()
        {
            worker = new Thread(Run) { IsBackground = true, Name = "icons" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        /// <summary>Turns the tiles on or off, with the animation.</summary>
        public void Show(bool on) { greet = true; wanted = on; wake.Set(); }
        /// <summary>Redraws at once instead of at the next look, so the tiles keep up with a slider.</summary>
        public void LookChanged() { if (wanted) wake.Set(); }
        public void Stop()
        {
            if (worker == null) return;
            stop = true; wake.Set();
            worker.Join(3000);
            worker = null;
        }

        void Run()
        {
            var clock = Stopwatch.StartNew();
            bool on = false, buttonWasDown = false;
            long nextList = 0, nextBack = 0, nextBin = 0, nextNames = 0, backWait = 700;
            int stamp = -1;
            while (!stop)
            {
                try
                {
                    long now = clock.ElapsedMilliseconds;
                    if (!on)
                    {
                        if (view != null && !Native.IsWindow(list)) Reset(); // Explorer restarted while the tiles were off
                        // Loading the pictures takes a moment, so have them ready before the button is pressed.
                        if (wanted || icons.Count == 0) ReadIcons();
                        if (wanted && icons.Count > 0 && Native.IsWindowVisible(list) && Prepare())
                        {
                            stamp = settings.Stamp;
                            CaptureBackdrop();
                            Render();
                            // Animate only what the user asked for. Coming back after Explorer rebuilt its desktop must not show.
                            if (greet) Animate(true); else Compose();
                            greet = false;
                            on = true; now = clock.ElapsedMilliseconds; nextList = now + 500; nextBack = now + 1000; nextBin = now + 5000;
                        }
                        else wake.WaitOne(wanted ? 500 : icons.Count == 0 ? 3000 : -1);
                        continue;
                    }
                    if (!wanted) { Animate(false); CloseWindow(); on = false; continue; }
                    if (!Native.IsWindow(window) || !Native.IsWindow(list)) { Reset(); on = false; continue; } // Explorer restarted
                    if (!Native.IsWindowVisible(list)) { CloseWindow(); on = false; continue; }

                    // Right after a drag the icons may have moved.
                    bool down = (Native.GetAsyncKeyState(1) & 0x8000) != 0;
                    if (buttonWasDown && !down) nextList = now + 40;
                    buttonWasDown = down;

                    // Explorer forgets the hidden names now and then.
                    if (now >= nextNames) { nextNames = now + 250; DesktopLabels.Apply(true); }

                    bool dirty = false, busy = DesktopCovered();
                    if (stamp != settings.Stamp) { stamp = settings.Stamp; dirty = true; }
                    if (now >= nextList)
                    {
                        nextList = now + (busy ? 3000 : 700);
                        bool refreshBin = now >= nextBin;
                        if (refreshBin) nextBin = now + 5000;
                        if (ReadIcons(refreshBin)) { if (!Prepare()) { CloseWindow(); on = false; continue; } dirty = true; }
                    }
                    if (now >= nextBack)
                    {
                        // Moving wallpapers: follow them, but gently.
                        bool changed = CaptureBackdrop();
                        backWait = changed ? 700 : Math.Min(3000, backWait * 2);
                        nextBack = now + (busy ? 4000 : backWait);
                        dirty |= changed;
                    }
                    if (dirty) { Render(); Compose(); }
                    wake.WaitOne(60);
                }
                catch (Exception x)
                {
                    Log.Write(x);
                    Reset(); on = false;
                    wake.WaitOne(3000);
                }
            }
            CloseWindow();
            FreeBitmaps();
        }

        static bool DesktopCovered()
        {
            IntPtr f = Native.GetForegroundWindow();
            return f != IntPtr.Zero && Native.IsZoomed(f);
        }

        void Reset()
        {
            CloseWindow();
            if (view != null) { try { Marshal.ReleaseComObject(view); } catch { } view = null; }
            progman = list = IntPtr.Zero;
        }

        // ---------------------------------------------------------------- icons

        bool ReadIcons() { return ReadIcons(false); }

        /// <summary>Reads the desktop icons. Returns true if anything changed.</summary>
        bool ReadIcons(bool refreshBin)
        {
            if (view == null)
            {
                list = DesktopLabels.FindList();
                progman = list == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(list, 2);
                if (list == IntPtr.Zero || (view = DesktopView.Open()) == null) { icons = new List<Icon>(); return true; }
            }
            int mode, size, count;
            Check(view.GetViewModeAndIconSize(out mode, out size));
            Check(view.ItemCount(2, out count));
            bool changed = size != iconSize || count != listed;
            iconSize = size;

            var now = new List<Icon>(count);
            for (int i = 0; i < count; i++)
            {
                IntPtr pidl; PT p; string key;
                if (view.Item(i, out pidl) != 0) return true; // the list changed under us; the next pass gets it
                try
                {
                    if (view.GetItemPosition(pidl, out p) != 0) continue;
                    var id = new byte[Native.ILGetSize(pidl)];
                    Marshal.Copy(pidl, id, 0, id.Length);
                    key = Convert.ToBase64String(id);
                }
                finally { Marshal.FreeCoTaskMem(pidl); }

                Icon c;
                if (!cache.TryGetValue(key, out c)) { cache[key] = c = Load(i, key); changed = true; }
                else if (refreshBin && c.Bin)
                {
                    var fresh = Load(i, key); // full or empty
                    if (fresh.Image != null && !Same(fresh.Image, c.Image)) { fresh.Pos = c.Pos; cache[key] = c = fresh; changed = true; }
                    else if (fresh.Image != null) fresh.Image.Dispose();
                }
                if (c.Pos.X != p.X || c.Pos.Y != p.Y) { c.Pos = p; changed = true; }
                now.Add(c);
                if (stop) return false;
            }
            icons = now; listed = count;
            if (cache.Count > count + 40)
            {
                var used = new HashSet<string>();
                foreach (var c in now) used.Add(c.Key);
                foreach (string k in new List<string>(cache.Keys)) if (!used.Contains(k)) { if (cache[k].Image != null) cache[k].Image.Dispose(); cache.Remove(k); }
            }
            return changed;
        }

        static void Check(int hr) { if (hr != 0) Marshal.ThrowExceptionForHR(hr < 0 ? hr : unchecked((int)0x80004005)); }

        Icon Load(int index, string key)
        {
            var c = new Icon { Key = key, Pos = new PT(int.MinValue, 0), Bin = Contains(Convert.FromBase64String(key), BinId) };
            Guid iid = typeof(IShellItem).GUID; object item; IntPtr hb;
            if (view.GetItem(index, ref iid, out item) != 0) return c;
            try
            {
                var f = item as IShellItemImageFactory;
                if (f == null || f.GetImage(new PT(128, 128), 0, out hb) != 0) return c;
                try { using (var raw = Image.FromHbitmap(hb)) Trim(raw, c); }
                finally { Native.DeleteObject(hb); }
            }
            finally { Marshal.ReleaseComObject(item); }
            return c;
        }

        static bool Contains(byte[] a, byte[] part)
        {
            for (int i = 0; i + part.Length <= a.Length; i++)
            {
                int k = 0;
                while (k < part.Length && a[i + k] == part[k]) k++;
                if (k == part.Length) return true;
            }
            return false;
        }

        static bool Same(Bitmap a, Bitmap b)
        {
            if (b == null || a.Size != b.Size) return false;
            var r = new Rectangle(Point.Empty, a.Size);
            var x = a.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            var y = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            bool same = Native.memcmp(x.Scan0, y.Scan0, (UIntPtr)(uint)(x.Stride * r.Height)) == 0;
            a.UnlockBits(x); b.UnlockBits(y);
            return same;
        }

        /// <summary>Copies the visible part of the picture and decides whether it can be a whole tile.</summary>
        static void Trim(Bitmap raw, Icon c)
        {
            int w = raw.Width, h = raw.Height;
            var bd = raw.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                byte* p = (byte*)bd.Scan0; int st = bd.Stride;
                bool anyAlpha = false;
                for (int y = 0; y < h && !anyAlpha; y++) for (int x = 0; x < w; x++) if (p[y * st + x * 4 + 3] != 0) { anyAlpha = true; break; }

                // Windows puts a thin frame around old, small icons. Leave it out.
                int inset = 0, ring = Math.Max(4, w / 20);
                if (anyAlpha && w == h && w > 40)
                {
                    bool empty = true;
                    for (int i = ring; i < w - ring && empty; i++)
                        empty = p[ring * st + i * 4 + 3] < 8 && p[(h - 1 - ring) * st + i * 4 + 3] < 8 && p[i * st + ring * 4 + 3] < 8 && p[i * st + (w - 1 - ring) * 4 + 3] < 8;
                    if (empty) inset = ring;
                }
                int l = w, t = h, r = -1, b = -1;
                for (int y = inset; y < h - inset; y++)
                    for (int x = inset; x < w - inset; x++)
                        if (!anyAlpha || p[y * st + x * 4 + 3] > 24) { if (x < l) l = x; if (x > r) r = x; if (y < t) t = y; if (y > b) b = y; }
                if (r < l || b < t) return;
                int tw = r - l + 1, th = b - t + 1;

                var img = new Bitmap(tw, th, PixelFormat.Format32bppPArgb);
                var o = img.LockBits(new Rectangle(0, 0, tw, th), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                int solid = 0, inside = 0;
                for (int y = 0; y < th; y++)
                    for (int x = 0; x < tw; x++)
                    {
                        byte* s = p + (y + t) * st + (x + l) * 4; byte* d = (byte*)o.Scan0 + y * o.Stride + x * 4;
                        int a = anyAlpha ? s[3] : 255;
                        for (int k = 0; k < 3; k++) d[k] = Math.Min(s[k], (byte)a);
                        d[3] = (byte)a;
                        if (Corner(Math.Abs((x + 0.5) / tw * 2 - 1), Math.Abs((y + 0.5) / th * 2 - 1), 1, 0.56) < -0.02) { inside++; if (a > 200) solid++; }
                    }
                img.UnlockBits(o);
                c.Image = img;
                double aspect = tw / (double)th;
                c.Fills = tw >= 60 && aspect > 0.92 && aspect < 1.09 && solid > inside * 0.985;
            }
            finally { raw.UnlockBits(bd); }
        }

        // ---------------------------------------------------------------- geometry

        /// <summary>Signed distance to a square with soft, continuous corners.</summary>
        static double Corner(double x, double y, double half, double r)
        {
            double qx = x - (half - r), qy = y - (half - r), ox = Math.Max(0, qx), oy = Math.Max(0, qy);
            const double n = 2.5;
            double len = ox == 0 ? oy : oy == 0 ? ox : Math.Pow(Math.Pow(ox, n) + Math.Pow(oy, n), 1 / n);
            return len + Math.Min(0, Math.Max(qx, qy)) - r;
        }

        /// <summary>Sizes everything for the current desktop. False if there is nothing to draw on.</summary>
        bool Prepare()
        {
            RECT r;
            if (!Native.GetWindowRect(progman, out r) || r.W < 100 || r.H < 100) return false;
            scale = Math.Max(1, Native.GetDpiForWindow(list) / 96.0);
            IntPtr sp = Native.SendMessage(list, 0x1033, IntPtr.Zero, IntPtr.Zero); // LVM_GETITEMSPACING
            int grid = Math.Min((int)((long)sp & 0xFFFF), (int)(((long)sp >> 16) & 0xFFFF));
            int size = (int)Math.Round(Math.Min(iconSize * 1.42, grid > 0 ? grid * 0.88 : 1000));
            size = Math.Max(size, iconSize + 4) & ~1;

            if (screen == null || r.W != area.W || r.H != area.H)
            {
                FreeBitmaps();
                back = new Dib(r.W, r.H); backOld = new Dib(r.W, r.H); screen = new Dib(r.W, r.H); drawn.Clear();
                tile = 0;
            }
            area = r;
            if (size != tile) { tile = size; pad = (int)Math.Round(7 * scale); cell = tile + 2 * pad; BuildTile(); if (atlas != null) atlas.Dispose(); atlas = null; }
            if (atlas == null || atlas.H < cell * icons.Count) { if (atlas != null) atlas.Dispose(); atlas = new Dib(cell, cell * Math.Max(1, icons.Count)); }
            return EnsureWindow();
        }

        bool EnsureWindow()
        {
            if (!Native.IsWindow(window))
            {
                IntPtr made = IntPtr.Zero;
                using (var ready = new ManualResetEvent(false))
                {
                    var t = new Thread(delegate()
                    {
                        // Must be next to the icon list: directly under Progman, Windows 11 does not draw it.
                        Overlay o = null;
                        try { o = new Overlay(Native.GetAncestor(list, 1)); made = o.Handle; }
                        catch (Exception x) { Log.Write(x); }
                        ready.Set();
                        if (made != IntPtr.Zero) Application.Run();
                        // Without this the garbage collector closes the window after a few minutes.
                        GC.KeepAlive(o);
                    }) { IsBackground = true, Name = "icons window" };
                    t.SetApartmentState(ApartmentState.STA);
                    t.Start();
                    ready.WaitOne();
                }
                window = made; drawn.Clear();
                if (made == IntPtr.Zero) return false;
            }
            Native.SetWindowPos(window, IntPtr.Zero, 0, 0, area.W, area.H, 0x0010 | 0x4000); // top of the desktop's children
            return true;
        }

        void CloseWindow()
        {
            if (Native.IsWindow(window)) Native.PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
            window = IntPtr.Zero;
        }

        /// <summary>Top left corner of an icon's tile (without shadow), inside the desktop window.</summary>
        PT TileAt(Icon c)
        {
            RECT l; Native.GetWindowRect(list, out l);
            int off = (tile - iconSize) / 2;
            return new PT(c.Pos.X + l.L - area.L - off, c.Pos.Y + l.T - area.T + (int)Math.Round(5 * scale) - off);
        }

        void BuildTile()
        {
            int n = cell * cell;
            rim = new float[n]; bendX = new float[n]; bendY = new float[n]; cover = new byte[n]; shadow = new byte[n];
            double half = tile / 2.0, mid = cell / 2.0, r = tile * 0.30, bezel = tile * 0.2;
            Func<double, double, double> dist = delegate(double x, double y) { return Corner(Math.Abs(x - mid), Math.Abs(y - mid), half, r); };
            for (int y = 0; y < cell; y++)
                for (int x = 0; x < cell; x++)
                {
                    int i = y * cell + x;
                    double px = x + 0.5, py = y + 0.5, v = dist(px, py), c = 0.5 - v;
                    cover[i] = (byte)(c <= 0 ? 0 : c >= 1 ? 255 : c * 255);
                    double sv = Math.Max(0, dist(px, py - 1.5 * scale)), fade = Math.Min(1, Math.Min(Math.Min(x, cell - 1 - x), Math.Min(y, cell - 1 - y)) / (3 * scale));
                    shadow[i] = (byte)(Math.Exp(-sv / (2.6 * scale)) * 80 * fade);
                    if (c <= 0) continue;
                    double gx = dist(px + 1, py) - dist(px - 1, py), gy = dist(px, py + 1) - dist(px, py - 1), len = Math.Sqrt(gx * gx + gy * gy);
                    if (len < 1e-4) continue;
                    gx /= len; gy /= len;
                    double t = Math.Min(1, Math.Max(0, -v / bezel)), m = (1 - t) * (1 - t) * tile * 0.36;
                    bendX[i] = (float)(-gx * m); bendY[i] = (float)(-gy * m);
                    rim[i] = (float)Glass.Rim(-v, gx, gy, scale);
                }
        }

        // ---------------------------------------------------------------- drawing

        /// <summary>Takes the wallpaper without icons. Returns true if it changed where tiles are.</summary>
        bool CaptureBackdrop()
        {
            // Live wallpaper programs put their own window behind the icons; that one is icon-free.
            IntPtr live = IntPtr.Zero;
            for (IntPtr h = Native.GetWindow(progman, 5); h != IntPtr.Zero && live == IntPtr.Zero; h = Native.GetWindow(h, Native.GW_NEXT))
            {
                string cls = Native.ClassOf(h);
                if (h == window || cls == "SHELLDLL_DefView" || !Native.IsWindowVisible(h)) continue;
                RECT r; Native.GetWindowRect(h, out r);
                if (r.L > area.L || r.T > area.T || r.R < area.R || r.B < area.B) continue;
                if (cls != "WorkerW") live = h;
            }
            if (live == IntPtr.Zero || !Native.PrintWindow(live, back.Dc, 2))
            {
                if (!Native.PrintWindow(progman, back.Dc, 2)) return false;
                foreach (var c in icons) PaintOut(TileAt(c));
            }

            long diff = 0, n = 0;
            byte* a = (byte*)back.Bits; byte* b = (byte*)backOld.Bits;
            foreach (var c in icons)
            {
                PT p = TileAt(c);
                for (int y = Math.Max(0, p.Y); y < Math.Min(back.H, p.Y + tile); y += 4)
                    for (int x = Math.Max(0, p.X); x < Math.Min(back.W, p.X + tile); x += 4)
                    {
                        int i = (y * back.W + x) * 4;
                        diff += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]); n++;
                    }
            }
            if (n == 0 || diff < n * 3) return false;
            Native.memcpy(backOld.Bits, back.Bits, back.Bytes);
            return true;
        }

        /// <summary>Fills an icon's place from the wallpaper on both sides of it.</summary>
        void PaintOut(PT p)
        {
            int x0 = p.X - 5, x1 = p.X + tile + 5, w = back.W;
            int left = Math.Max(0, Math.Min(w - 1, x0)), right = Math.Max(0, Math.Min(w - 1, x1));
            byte* b = (byte*)back.Bits;
            for (int y = Math.Max(0, p.Y - 5); y < Math.Min(back.H, p.Y + tile + 7); y++)
            {
                byte* l = b + (y * w + left) * 4; byte* r = b + (y * w + right) * 4;
                for (int x = left + 1; x < right; x++)
                    for (int k = 0; k < 3; k++) b[(y * w + x) * 4 + k] = (byte)(l[k] + (r[k] - l[k]) * (x - left) / (right - left));
            }
        }

        /// <summary>Draws all tiles, full size, one below the other in the atlas.</summary>
        void Render()
        {
            foreach (var c in icons) if (c.Art == null || c.ArtSize != cell) MakeArt(c);
            var look = Glass.From(settings, true); // names and tiles are white on any wallpaper
            var list = icons; // for the worker threads
            var at = new PT[list.Count];
            for (int n = 0; n < at.Length; n++) at[n] = TileAt(list[n]);
            Parallel.For(0, list.Count, delegate(int n) { RenderTile(list[n], n, at[n], look); });
        }

        /// <summary>Scales an icon's picture to its place in a tile. Kept, so moving a slider only redraws glass.</summary>
        void MakeArt(Icon c)
        {
            int m = cell;
            c.Art = new byte[m * m * 4]; c.ArtSize = m;
            if (c.Image == null) return;
            using (var art = new Bitmap(m, m, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(art))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    double box = c.Fills ? tile + 1 : tile * 0.78;
                    double k = Math.Min(box / c.Image.Width, box / c.Image.Height);
                    if (!c.Fills && c.Image.Width < 60 && c.Image.Height < 60) k = Math.Min(k, 1.35 * scale); // tiny old icons get blurry
                    float w = (float)(c.Image.Width * k), h = (float)(c.Image.Height * k);
                    if (c.Fills) w = h = (float)box;
                    g.DrawImage(c.Image, new RectangleF((m - w) / 2f, (m - h) / 2f, w, h));
                }
                var bd = art.LockBits(new Rectangle(0, 0, m, m), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                for (int y = 0; y < m; y++) Marshal.Copy((IntPtr)((byte*)bd.Scan0 + y * bd.Stride), c.Art, y * m * 4, m * 4);
                art.UnlockBits(bd);
            }
        }

        void RenderTile(Icon c, int n, PT p, Glass look)
        {
            int m = cell;
            var px = new byte[m * m * 4];
            byte* src = (byte*)backOld.Bits; byte* o = (byte*)atlas.Bits + n * m * m * 4;
            for (int y = 0; y < m; y++)
            {
                int sy = Math.Max(0, Math.Min(back.H - 1, p.Y - pad + y));
                for (int x = 0; x < m; x++)
                {
                    int sx = Math.Max(0, Math.Min(back.W - 1, p.X - pad + x)), i = (y * m + x) * 4, s = (sy * back.W + sx) * 4;
                    px[i] = src[s]; px[i + 1] = src[s + 1]; px[i + 2] = src[s + 2];
                }
            }
            Glass.Blur(px, new byte[px.Length], m, m, look.BlurRadius(scale));

            double bend = look.Bend;
            byte[] ic = c.Art;
            for (int y = 0; y < m; y++)
                for (int x = 0; x < m; x++)
                {
                    int i = y * m + x, q = i * 4, cv = cover[i], sh = shadow[i];
                    if (cv == 0) { o[q] = o[q + 1] = o[q + 2] = 0; o[q + 3] = (byte)sh; continue; }
                    double v = Math.Max(0, Math.Min(1, (y - pad + 0.5) / tile)), bx = bendX[i] * bend, by = bendY[i] * bend;
                    double b = px[At(x + bx * 1.14, y + by * 1.14, m) * 4];
                    double g = px[At(x + bx, y + by, m) * 4 + 1];
                    double r = px[At(x + bx * 0.86, y + by * 0.86, m) * 4 + 2];
                    look.Shade(ref b, ref g, ref r, v, rim[i], x, y);

                    double ia = ic[q + 3] / 255.0;
                    if (ia > 0)
                    {
                        // Artwork that fills the tile is under the surface: it lets a little glass through and shines like it.
                        double keep = c.Fills ? 1 - 0.05 * look.Shine - 0.07 * look.Frost : 1;
                        b = ic[q] * keep + b * (1 - ia * keep); g = ic[q + 1] * keep + g * (1 - ia * keep); r = ic[q + 2] * keep + r * (1 - ia * keep);
                        if (c.Fills)
                        {
                            double sheen = Math.Max(0, 1 - v * 2.1), light = Math.Min(1, look.Shine * (rim[i] * 1.55 + 0.17 * sheen * sheen));
                            b += (255 - b) * light; g += (255 - g) * light; r += (255 - r) * light;
                        }
                    }
                    double a = cv / 255.0;
                    o[q] = Glass.Byte(b * a); o[q + 1] = Glass.Byte(g * a); o[q + 2] = Glass.Byte(r * a); o[q + 3] = (byte)Math.Max(cv, sh);
                }
        }

        static int At(double x, double y, int m)
        {
            return Math.Max(0, Math.Min(m - 1, (int)(y + 0.5))) * m + Math.Max(0, Math.Min(m - 1, (int)(x + 0.5)));
        }

        // ---------------------------------------------------------------- output

        /// <summary>
        /// Icons swell from their normal size into the tiles, in a wave from the middle of the
        /// screen outwards, or shrink back.
        /// </summary>
        void Animate(bool opening)
        {
            if (!Native.IsWindow(window)) return;
            double from = iconSize / (double)tile, each = opening ? 480 : 210, spread = opening ? 170 : 60, far = 1;
            var delay = new double[icons.Count]; var size = new double[icons.Count]; var alpha = new double[icons.Count];
            for (int n = 0; n < delay.Length; n++)
            {
                PT p = TileAt(icons[n]);
                double dx = p.X + tile / 2.0 - area.W / 2.0, dy = p.Y + tile / 2.0 - area.H / 2.0;
                delay[n] = Math.Sqrt(dx * dx + dy * dy); far = Math.Max(far, delay[n]);
            }
            var clock = Stopwatch.StartNew(); long frame = -100;
            while (!stop && clock.ElapsedMilliseconds < each + spread)
            {
                double ms = clock.Elapsed.TotalMilliseconds;
                for (int n = 0; n < delay.Length; n++)
                {
                    double t = Math.Max(0, Math.Min(1, (ms - delay[n] / far * spread) / each)), u = t - 1;
                    double e = opening ? 1 + 2.5 * u * u * u + 1.5 * u * u : 1 - t * t * (3 - 2 * t); // springs a little past its size
                    size[n] = from + (1 - from) * e;
                    alpha[n] = opening ? Math.Min(1, t * 3.5) : Math.Min(1, (1 - t) * 1.6);
                }
                Compose(size, alpha);
                Glass.WaitFrame(clock, ref frame);
            }
            if (opening) Compose(); else Native.ShowWindow(window, 0);
        }

        void Compose() { Compose(null, null); }

        /// <summary>Puts the tiles in their places on the screen-sized picture. Null means full size, fully visible.</summary>
        void Compose(double[] size, double[] alpha)
        {
            int count = icons.Count, w = screen.W, h = screen.H;
            foreach (var r in drawn)
                for (int y = r.T; y < r.B; y++) Native.memset((IntPtr)((byte*)screen.Bits + (y * w + r.L) * 4), 0, (UIntPtr)(uint)(r.W * 4));
            drawn.Clear();

            var at = new PT[count];
            for (int n = 0; n < count; n++)
            {
                at[n] = TileAt(icons[n]);
                double s = cell * (size == null ? 1 : size[n]), cx = at[n].X + tile / 2.0, cy = at[n].Y + tile / 2.0;
                var r = new RECT { L = (int)Math.Floor(cx - s / 2), T = (int)Math.Floor(cy - s / 2), R = (int)Math.Ceiling(cx + s / 2), B = (int)Math.Ceiling(cy + s / 2) };
                r.L = Math.Max(0, Math.Min(w, r.L)); r.R = Math.Max(r.L, Math.Min(w, r.R)); r.T = Math.Max(0, Math.Min(h, r.T)); r.B = Math.Max(r.T, Math.Min(h, r.B));
                drawn.Add(r);
            }
            // In horizontal bands, so no two threads touch the same pixel where shadows overlap.
            int bands = Math.Max(1, Math.Min(8, Environment.ProcessorCount));
            Parallel.For(0, bands, delegate(int k)
            {
                for (int n = 0; n < count; n++)
                    Blit(n, at[n], drawn[n], size == null ? 1 : size[n], alpha == null ? 1 : alpha[n], h * k / bands, h * (k + 1) / bands);
            });

            var full = new PT(w, h); var zero = new PT(0, 0);
            var bl = new BLEND { Alpha = 255, Format = 1 };
            Native.UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref full, screen.Dc, ref zero, 0, ref bl, 2);
            if (!Native.IsWindowVisible(window)) Native.ShowWindow(window, 8); // SW_SHOWNA
        }

        /// <summary>Draws tile n, scaled around its centre, over what is there; only rows from..to.</summary>
        void Blit(int n, PT p, RECT r, double size, double alpha, int from, int to)
        {
            int m = cell, fade = (int)(alpha * 256);
            if (fade <= 0 || size <= 0) return;
            byte* src = (byte*)atlas.Bits + n * m * m * 4; byte* dst = (byte*)screen.Bits;
            double inv = 1 / size, left = p.X + tile / 2.0 - m * size / 2, top = p.Y + tile / 2.0 - m * size / 2;
            for (int y = Math.Max(from, r.T); y < Math.Min(to, r.B); y++)
            {
                int v = (int)(((y + 0.5 - top) * inv - 0.5) * 256), v0 = v >> 8, fy = v & 255;
                for (int x = r.L; x < r.R; x++)
                {
                    int u = (int)(((x + 0.5 - left) * inv - 0.5) * 256), u0 = u >> 8, fx = u & 255;
                    byte* d = dst + (y * screen.W + x) * 4;
                    int a = Sample(src, u0, v0, fx, fy, 3, m) * fade >> 8;
                    if (a == 0) continue;
                    int keep = 255 - a;
                    d[0] = (byte)Math.Min(255, (Sample(src, u0, v0, fx, fy, 0, m) * fade >> 8) + (d[0] * keep + 127) / 255);
                    d[1] = (byte)Math.Min(255, (Sample(src, u0, v0, fx, fy, 1, m) * fade >> 8) + (d[1] * keep + 127) / 255);
                    d[2] = (byte)Math.Min(255, (Sample(src, u0, v0, fx, fy, 2, m) * fade >> 8) + (d[2] * keep + 127) / 255);
                    d[3] = (byte)Math.Min(255, a + (d[3] * keep + 127) / 255);
                }
            }
        }

        static int Sample(byte* s, int x, int y, int fx, int fy, int k, int m)
        {
            int a = x >= 0 && y >= 0 && x < m && y < m ? s[(y * m + x) * 4 + k] : 0;
            if ((fx | fy) == 0) return a;
            int b = x >= -1 && y >= 0 && x < m - 1 && y < m ? s[(y * m + x + 1) * 4 + k] : 0;
            int c = x >= 0 && y >= -1 && x < m && y < m - 1 ? s[((y + 1) * m + x) * 4 + k] : 0;
            int d = x >= -1 && y >= -1 && x < m - 1 && y < m - 1 ? s[((y + 1) * m + x + 1) * 4 + k] : 0;
            return ((a * (256 - fx) + b * fx) * (256 - fy) + (c * (256 - fx) + d * fx) * fy + 32768) >> 16;
        }
        void FreeBitmaps()
        {
            foreach (var d in new[] { back, backOld, screen, atlas }) if (d != null) d.Dispose();
            back = backOld = screen = atlas = null;
        }
    }
}
