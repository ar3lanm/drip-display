using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DripDisplay
{
    /// <summary>
    /// Draws one taskbar as liquid glass.
    ///
    /// Nothing is injected into Explorer. The real taskbar is made (almost) invisible with a
    /// window opacity of 1/255, so it still receives every click, and a window placed right
    /// below it shows: the desktop behind, bent and blurred by the glass, plus the taskbar's
    /// own live icons cut out of their flat background.
    /// </summary>
    sealed unsafe class GlassBar : IDisposable
    {
        sealed class Overlay : NativeWindow
        {
            public Overlay()
            {
                // WS_POPUP; layered | transparent | toolwindow | noactivate
                CreateHandle(new CreateParams { Caption = "Drip Display taskbar", Style = unchecked((int)0x80000000), ExStyle = 0x80000 | 0x20 | 0x80 | 0x08000000 });
            }
        }

        /// <summary>One capsule: where its ends are, how fast they move and where they want to be.</summary>
        sealed class Seg
        {
            public double L, R, SpeedL, SpeedR, ToL, ToR, LaterL, LaterR;
            public bool Dying;
            public long ShrinkAt;
        }

        public readonly IntPtr Taskbar;
        readonly Overlay overlay = new Overlay();
        readonly List<Seg> segs = new List<Seg>();

        RECT rect;
        double scale = 1;
        int W, H;
        Dib cap, prev, back, backPrev, output;

        // Per-pixel maps. Shape: follows the capsules. Glass: follows shape, backdrop and settings.
        float[] dist, rim;
        byte[] cover, shadow;
        int[] srcR, srcG, srcB;
        byte[] blurred, tmp;
        byte[] glass; // premultiplied BGRA
        byte[] icons; // premultiplied BGRA
        float[] flat;
        double[] sums;
        int[] columns, bins;

        bool darkTheme = true, recut = true, relayout, shown, usable, windowsBehind, covered;
        long lastTick, lastCapture, lastBackdrop, lastLook, activeUntil, badSince = -1, backdropWait;
        double glow, glowX, glowY;
        long shownAt, nextCheck;
        int mismatches;
        bool rejected; // until the switch is turned off and on again
        int stamp = -1, dirtyL, dirtyR; // columns whose shape has to be rebuilt

        const long Never = -100000;

        public GlassBar(IntPtr taskbar) { Taskbar = taskbar; lastCapture = lastBackdrop = lastLook = Never; }

        public bool Alive { get { return Native.IsWindow(Taskbar); } }

        /// <summary>Advances one frame. Returns true while something is moving.</summary>
        public bool Tick(long now, Settings s)
        {
            double dt = Math.Min(0.05, Math.Max(0.001, (now - lastTick) / 1000.0));
            lastTick = now;

            RECT r;
            if (!Native.GetWindowRect(Taskbar, out r) || r.W < 100 || r.H < 16 || r.W < r.H || !Native.IsWindowVisible(Taskbar)) { Release(); return false; }
            if (rejected || InTaskView(r)) { Release(); return false; }
            bool moved = r.L != rect.L || r.T != rect.T;
            if (r.W != W || r.H != H || cap == null) Resize(r.W, r.H);
            rect = r;

            bool hadWindows = windowsBehind;
            if (now - lastLook >= 100)
            {
                lastLook = now;
                covered = Covered(r);
                windowsBehind = shown && WindowsBehind(r);
            }
            // A game or video is in front: rest. The glass stays where it is, so if this guess is
            // ever wrong the taskbar is merely not updated instead of gone.
            if (covered && shown) { KeepInPlace(); return false; }

            double sc = Native.GetDpiForWindow(Taskbar) / 96.0;
            bool glassDirty = false, blurDirty = false, iconsDirty = false;
            if (sc > 0 && sc != scale) { scale = sc; TouchAll(); recut = true; }
            if (stamp != s.Stamp)
            {
                stamp = s.Stamp; activeUntil = now + 400;
                recut = relayout = blurDirty = true; lastCapture = Never; TouchAll();
            }

            PT c; Native.GetCursorPos(out c);
            bool hover = c.X >= r.L && c.X < r.R && c.Y >= r.T && c.Y < r.B;
            if (hover) activeUntil = now + 700;
            bool active = now < activeUntil;

            // 1. The live taskbar.
            if (now - lastCapture >= (active ? 15 : 180))
            {
                lastCapture = now;
                if (Native.PrintWindow(Taskbar, cap.Dc, 2) && (recut || Native.memcmp(cap.Bits, prev.Bits, cap.Bytes) != 0))
                {
                    Native.memcpy(prev.Bits, cap.Bits, cap.Bytes);
                    bool wasDark = darkTheme;
                    if (ExtractIcons(now, s))
                    {
                        badSince = -1; usable = iconsDirty = true; recut = false;
                        activeUntil = Math.Max(activeUntil, now + 250);
                        if (wasDark != darkTheme) glassDirty = true;
                    }
                    else if (badSince < 0) badSince = now;
                }
            }
            // A capture with nothing in it for a while: give the user the normal taskbar back.
            if (badSince >= 0 && now - badSince > 1500) { usable = false; recut = true; }
            if (!usable) { Release(); return false; }

            // 2. Capsules flow towards their targets.
            bool flowing = Flow(now, dt);

            // 3. What is behind the glass.
            if (moved || hadWindows != windowsBehind) { lastBackdrop = Never; backdropWait = 0; }
            if (now - lastBackdrop >= backdropWait)
            {
                lastBackdrop = now;
                bool changed = CaptureBackdrop(r, windowsBehind) && BackdropChanged();
                if (changed) { Native.memcpy(backPrev.Bits, back.Bits, back.Bytes); blurDirty = true; }
                // Look often only while something really moves. Copying windows leaves us out of
                // screenshots for an instant, and copying the wallpaper costs more.
                backdropWait = changed ? (windowsBehind ? 40 : 500) : Math.Min(windowsBehind ? 600 : 3000, Math.Max(40, backdropWait * 2));
            }

            // 4. The light that follows the cursor.
            double want = hover ? 1 : 0, before = glow;
            glow += (want - glow) * (1 - Math.Exp(-dt / 0.09));
            if (Math.Abs(want - glow) < 0.01) glow = want;
            bool light = glow != before;
            if (hover)
            {
                double follow = before < 0.02 ? 1 : 1 - Math.Exp(-dt / 0.045), dx = (c.X - r.L - glowX) * follow, dy = (c.Y - r.T - glowY) * follow;
                if (Math.Abs(dx) + Math.Abs(dy) > 0.05) { glowX += dx; glowY += dy; light = true; }
            }

            if (blurDirty)
            {
                Marshal.Copy(backPrev.Bits, blurred, 0, blurred.Length);
                Glass.Blur(blurred, tmp, W, H, Glass.From(s, darkTheme).BlurRadius(scale));
                glassDirty = true;
            }
            bool shapeDirty = dirtyR > dirtyL;
            if (shapeDirty) BuildShape(s, dirtyL, dirtyR);
            if (glassDirty) BuildGlass(s, 0, W); else if (shapeDirty) BuildGlass(s, dirtyL, dirtyR);
            dirtyL = W; dirtyR = 0;

            if (!shown) { shownAt = now; mismatches = 0; }
            if (shapeDirty || glassDirty || iconsDirty || light || moved || !shown) Present();
            KeepInPlace();
            if (Os.ClassicTaskbar && now - shownAt < 6000 && now >= nextCheck)
            {
                nextCheck = now + 300;
                mismatches = LooksRight() ? 0 : mismatches + 1;
                if (mismatches >= 5) { rejected = true; Log.Write(new InvalidOperationException("This Windows does not show the glass taskbar as expected; using the normal one.")); Release(); return false; }
            }
            return active || flowing || light || (windowsBehind && backdropWait < 100);
        }

        void Resize(int w, int h)
        {
            FreeBitmaps();
            W = w; H = h;
            cap = new Dib(w, h); prev = new Dib(w, h); back = new Dib(w, h); backPrev = new Dib(w, h); output = new Dib(w, h);
            int n = w * h;
            dist = new float[n]; rim = new float[n]; cover = new byte[n]; shadow = new byte[n];
            srcR = new int[n]; srcG = new int[n]; srcB = new int[n];
            blurred = new byte[n * 4]; tmp = new byte[n * 4]; glass = new byte[n * 4]; icons = new byte[n * 4];
            flat = new float[w * 3]; sums = new double[(w + 1) * 3]; columns = new int[w];
            segs.Clear(); recut = true; usable = false; stamp = -1; lastBackdrop = lastCapture = Never; backdropWait = 0;
            TouchAll();
        }

        void TouchAll() { dirtyL = 0; dirtyR = W; }
        void Touch(double from, double to)
        {
            double reach = 48 * scale;
            dirtyL = Math.Max(0, Math.Min(dirtyL, (int)(Math.Min(from, to) - reach)));
            dirtyR = Math.Min(W, Math.Max(dirtyR, (int)(Math.Max(from, to) + reach) + 1));
        }

        // ---------------------------------------------------------------- window handling

        /// <summary>
        /// Task View (Win+Tab) shows the real taskbar on its own and our glass only inside the little
        /// desktop pictures. Alt+Tab uses the same kind of window, but it ends above the taskbar.
        /// </summary>
        static bool InTaskView(RECT r)
        {
            IntPtr f = Native.GetForegroundWindow();
            RECT q;
            if (f == IntPtr.Zero || !Native.GetWindowRect(f, out q) || q.L >= r.R || q.R <= r.L || q.T >= r.B || q.B <= r.T) return false;
            string cls = Native.ClassOf(f);
            if (cls == "XamlExplorerHostIslandWindow" || cls == "MultitaskingViewFrame") return true;
            // Later versions of Windows 10 use a general window class, but the window belongs to Explorer itself.
            uint a, b;
            return Os.ClassicTaskbar && cls == "Windows.UI.Core.CoreWindow" && Native.GetWindowThreadProcessId(f, out a) != 0
                && Native.GetWindowThreadProcessId(Native.FindWindow("Shell_TrayWnd", null), out b) != 0 && a == b;
        }

        /// <summary>Is a full-screen program in front of the taskbar?</summary>
        bool Covered(RECT r)
        {
            int limit = 0;
            for (IntPtr h = Native.GetWindow(Taskbar, Native.GW_PREV); h != IntPtr.Zero && limit++ < 500; h = Native.GetWindow(h, Native.GW_PREV))
            {
                if (!Native.IsWindowVisible(h)) continue;
                RECT q; Native.GetWindowRect(h, out q);
                if (q.L > r.L || q.T > r.T || q.R < r.R || q.B < r.B) continue;
                long ex = (long)Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
                if ((ex & (Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | 0x200000)) != 0 || Native.IsCloaked(h)) continue;
                return true;
            }
            return false;
        }

        bool WindowsBehind(RECT r)
        {
            int limit = 0;
            for (IntPtr h = Native.GetWindow(overlay.Handle, Native.GW_NEXT); h != IntPtr.Zero && limit++ < 1000; h = Native.GetWindow(h, Native.GW_NEXT))
            {
                if (!Native.IsWindowVisible(h)) continue;
                RECT q = Native.FrameRect(h);
                if (q.R <= r.L + 2 || q.L >= r.R - 2 || q.B <= r.T + 2 || q.T >= r.B - 2) continue;
                if (Native.IsCloaked(h)) continue;
                string cls = Native.ClassOf(h);
                if (cls == "Progman" || cls == "WorkerW") return false;
                if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") continue;
                return true;
            }
            return false;
        }

        bool CaptureBackdrop(RECT r, bool windows)
        {
            if (windows && Os.HideFromCapture && Native.SetWindowDisplayAffinity(overlay.Handle, 0x11))
            {
                // Our window is left out of screen captures just for this copy.
                IntPtr dc = Native.GetDC(IntPtr.Zero);
                try { return Native.BitBlt(back.Dc, 0, 0, W, H, dc, r.L, r.T, 0x00CC0020); }
                finally { Native.ReleaseDC(IntPtr.Zero, dc); Native.SetWindowDisplayAffinity(overlay.Handle, 0); }
            }
            bool icons;
            return Wallpaper.Capture(back, r, IntPtr.Zero, out icons);
        }

        /// <summary>Ignores the invisible flicker of video wallpapers, which would rebuild the glass all day.</summary>
        bool BackdropChanged()
        {
            byte* a = (byte*)back.Bits; byte* b = (byte*)backPrev.Bits;
            for (int x0 = 0; x0 < W; x0 += 64)
            {
                int diff = 0, n = 0;
                for (int y = 1; y < H; y += 3)
                    for (int x = x0; x < Math.Min(W, x0 + 64); x += 4)
                    {
                        int i = (y * W + x) * 4;
                        diff += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]); n++;
                    }
                if (diff > n * 4) return true;
            }
            return false;
        }

        void KeepInPlace()
        {
            // SWP_NOSIZE | NOMOVE | NOACTIVATE | SHOWWINDOW | NOOWNERZORDER | NOSENDCHANGING
            if (!shown || Native.GetWindow(Taskbar, Native.GW_NEXT) != overlay.Handle)
                Native.SetWindowPos(overlay.Handle, Taskbar, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040 | 0x0200 | 0x0400);
            shown = true;
            SetTaskbarOpacity(Taskbar, 1);
        }

        /// <summary>Shows the normal Windows taskbar again.</summary>
        void Release()
        {
            Restore(Taskbar);
            if (!shown) return;
            Native.ShowWindow(overlay.Handle, 0);
            shown = false;
        }

        static void SetTaskbarOpacity(IntPtr h, byte a)
        {
            long ex = (long)Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
            uint k, f; byte cur;
            if ((ex & Native.WS_EX_LAYERED) != 0 && Native.GetLayeredWindowAttributes(h, out k, out cur, out f) && cur == a && f == 2) return;
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_LAYERED));
            Native.SetLayeredWindowAttributes(h, 0, a, 2);
        }

        public static void Restore(IntPtr h)
        {
            long ex = (long)Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
            if (ex == 0 || (ex & Native.WS_EX_LAYERED) == 0) return;
            Native.SetLayeredWindowAttributes(h, 0, 255, 2);
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)(ex & ~Native.WS_EX_LAYERED));
        }

        public static List<IntPtr> FindTaskbars()
        {
            var l = new List<IntPtr>();
            IntPtr h = Native.FindWindow("Shell_TrayWnd", null);
            if (h != IntPtr.Zero) l.Add(h);
            h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) l.Add(h);
            return l;
        }

        // ---------------------------------------------------------------- icons

        /// <summary>Windows 11: the strip above the buttons is always empty, so it gives the background colour per column.</summary>
        void FindBackground(byte* p, int from, int to)
        {
            for (int x = 0; x < W; x++)
                for (int k = 0; k < 3; k++)
                {
                    int sum = 0;
                    for (int y = from; y < to; y++) sum += p[(y * W + x) * 4 + k];
                    sums[(x + 1) * 3 + k] = sums[x * 3 + k] + sum / (double)(to - from);
                }
            int rad = (int)(12 * scale);
            for (int x = 0; x < W; x++)
            {
                int a = Math.Max(0, x - rad), b = Math.Min(W, x + rad + 1);
                for (int k = 0; k < 3; k++) flat[x * 3 + k] = (float)((sums[b * 3 + k] - sums[a * 3 + k]) / (b - a));
            }
        }

        /// <summary>
        /// Windows 10: highlighted buttons reach the top edge, so no strip is empty. But the background
        /// is one colour, and by far the most common one.
        /// </summary>
        void FindPlainBackground(byte* p)
        {
            if (bins == null) bins = new int[32768];
            Array.Clear(bins, 0, bins.Length);
            int n = W * H, best = 0;
            for (int i = 0; i < n; i += 3) bins[(p[i * 4] >> 3) << 10 | (p[i * 4 + 1] >> 3) << 5 | p[i * 4 + 2] >> 3]++;
            for (int i = 1; i < bins.Length; i++) if (bins[i] > bins[best]) best = i;
            long b = 0, g = 0, r = 0, count = 0;
            for (int i = 0; i < n; i += 3)
                if (((p[i * 4] >> 3) << 10 | (p[i * 4 + 1] >> 3) << 5 | p[i * 4 + 2] >> 3) == best) { b += p[i * 4]; g += p[i * 4 + 1]; r += p[i * 4 + 2]; count++; }
            for (int x = 0; x < W; x++) { flat[x * 3] = b / (float)count; flat[x * 3 + 1] = g / (float)count; flat[x * 3 + 2] = r / (float)count; }
        }

        /// <summary>Cuts icons and text out of the taskbar's flat background and finds the capsules they need.</summary>
        bool ExtractIcons(long now, Settings s)
        {
            byte* p = (byte*)prev.Bits;
            int skip = Os.ClassicTaskbar ? 0 : (int)Math.Ceiling(scale), refEnd = Math.Max(skip + 1, (int)(3.5 * scale));

            if (Os.ClassicTaskbar) FindPlainBackground(p); else FindBackground(p, skip, refEnd);
            double lum = 0;
            foreach (float v in flat) lum += v;
            darkTheme = lum / flat.Length < 128;

            Array.Clear(columns, 0, W);
            fixed (byte* o = icons) fixed (float* bgp = flat)
            {
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int i = (y * W + x) * 4;
                        *(int*)(o + i) = 0;
                        if (y < skip) continue;
                        float* b = bgp + x * 3;
                        float diff = 0, a = 0;
                        int hi = 0, lo = 255;
                        for (int k = 0; k < 3; k++)
                        {
                            int v = p[i + k]; float d = v - b[k], ad = d < 0 ? -d : d;
                            if (ad > diff) diff = ad;
                            // Least opacity that can explain this colour over that background.
                            float need = d > 0 ? d / Math.Max(1, 255 - b[k]) : -d / Math.Max(1, b[k]);
                            if (need > a) a = need;
                            if (v > hi) hi = v; if (v < lo) lo = v;
                        }
                        if (diff < 5) continue;
                        // Coloured pixels belong to icons: keep them solid instead of see-through.
                        a *= 1 + 3f * Math.Min(1f, Math.Max(0, hi - lo - 12) / 50f);
                        if (diff < 9) a *= (diff - 5) / 4f;
                        if (a > 1) a = 1;
                        for (int k = 0; k < 3; k++)
                        {
                            float v = p[i + k] - (1 - a) * b[k], max = a * 255;
                            o[i + k] = (byte)(v < 0 ? 0 : v > max ? max : v);
                        }
                        o[i + 3] = (byte)(a * 255);
                        if (a > 0.05f) columns[x]++;
                    }
            }

            // Group the used columns; a wide empty stretch starts a new capsule.
            int gap = (int)(48 * scale), pad = (int)(16 * scale), edge = (int)(4 * scale), last = W - (int)(13 * scale);
            var found = new List<double[]>();
            for (int x = 0; x < last; x++)
            {
                if (columns[x] < 2) continue;
                if (found.Count > 0 && x - found[found.Count - 1][1] <= gap) found[found.Count - 1][1] = x;
                else found.Add(new double[] { x, x });
            }
            found.RemoveAll(delegate(double[] f) { return f[1] - f[0] < 6 * scale; });
            if (found.Count == 0) return false;
            foreach (var f in found) { f[0] = Math.Max(edge, f[0] - pad); f[1] = Math.Min(W - edge, f[1] + pad); }
            if (!s.Split) { found.Clear(); found.Add(new double[] { edge, W - edge }); }
            Retarget(found, now);
            return true;
        }

        // ---------------------------------------------------------------- capsules

        void Retarget(List<double[]> found, long now)
        {
            bool initial = segs.Count == 0;
            var free = new List<Seg>(segs);
            foreach (var f in found)
            {
                Seg best = null; double bestOverlap = 0;
                foreach (var g in free)
                {
                    double o = Math.Min(g.ToR, f[1]) - Math.Max(g.ToL, f[0]);
                    if (o > bestOverlap) { bestOverlap = o; best = g; }
                }
                if (best == null)
                {
                    double mid = (f[0] + f[1]) / 2;
                    best = new Seg { L = initial ? f[0] : mid, R = initial ? f[1] : mid, ToL = f[0], ToR = f[1] };
                    segs.Add(best);
                }
                else free.Remove(best);
                best.Dying = false;
                // Grow at once, shrink only after a pause, so hovering does not make the edge twitch.
                best.ToL = Math.Min(best.ToL, f[0]); best.ToR = Math.Max(best.ToR, f[1]);
                bool shrinks = f[0] > best.ToL + 0.5 || f[1] < best.ToR - 0.5;
                best.LaterL = f[0]; best.LaterR = f[1];
                if (!shrinks) best.ShrinkAt = 0;
                else if (relayout) best.ShrinkAt = now;
                else if (best.ShrinkAt == 0) best.ShrinkAt = now + 900;
            }
            foreach (var g in free) { g.Dying = true; g.ShrinkAt = 0; g.ToL = g.ToR = (g.ToL + g.ToR) / 2; }
            relayout = false;
        }

        /// <summary>Moves the capsule ends like drops on a soft spring.</summary>
        bool Flow(long now, double dt)
        {
            bool moving = false;
            for (int i = segs.Count - 1; i >= 0; i--)
            {
                var g = segs[i];
                if (g.ShrinkAt != 0 && now >= g.ShrinkAt) { g.ShrinkAt = 0; g.ToL = g.LaterL; g.ToR = g.LaterR; }
                double l = g.L, r = g.R;
                bool a = Spring(ref g.L, ref g.SpeedL, g.ToL, dt), b = Spring(ref g.R, ref g.SpeedR, g.ToR, dt);
                if (g.L != l) Touch(l, g.L);
                if (g.R != r) Touch(r, g.R);
                if (g.R - g.L < 100 * scale && (a || b)) Touch(Math.Min(l, g.L), Math.Max(r, g.R));
                if (a || b) moving = true;
                else if (g.Dying) { Touch(g.L, g.R); segs.RemoveAt(i); moving = true; }
            }
            return moving;
        }

        static bool Spring(ref double x, ref double speed, double to, double dt)
        {
            if (Math.Abs(to - x) < 0.2 && Math.Abs(speed) < 6) { x = to; speed = 0; return false; }
            const double stiff = 17, damp = 0.82;
            for (int n = Math.Max(1, (int)Math.Ceiling(dt / 0.006)), k = 0; k < n; k++)
            {
                speed += (stiff * stiff * (to - x) - 2 * damp * stiff * speed) * dt / n;
                x += speed * dt / n;
            }
            return true;
        }

        /// <summary>Signed distance to the capsules, melted together where they come close, for some columns.</summary>
        void BuildShape(Settings s, int from, int to)
        {
            // The classic taskbar is lower and has its button markers on the very edge, so the glass uses all of it.
            double inset = (Os.ClassicTaskbar ? 0.5 : 2) * scale, top = inset, bottom = H - inset, cy = (top + bottom) / 2, hh = (bottom - top) / 2, melt = 16 * scale;
            fixed (float* d = dist)
            {
                for (int y = 0; y < H; y++) for (int x = from; x < to; x++) d[y * W + x] = 1000;
                foreach (var g in segs)
                {
                    double l = Math.Max(1, g.L), right = Math.Min(W - 1, g.R), hw = (right - l) / 2, cx = (l + right) / 2;
                    if (hw < 1) continue;
                    double rad = Math.Min(hh, hw);
                    int x0 = Math.Max(from, (int)(l - 40 * scale)), x1 = Math.Min(to, (int)(right + 40 * scale));
                    for (int y = 0; y < H; y++)
                    {
                        double qy = Math.Abs(y + 0.5 - cy) - (hh - rad);
                        for (int x = x0; x < x1; x++)
                        {
                            double qx = Math.Abs(x + 0.5 - cx) - (hw - rad);
                            double ox = qx > 0 ? qx : 0, oy = qy > 0 ? qy : 0;
                            double v = Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - rad;
                            double u = d[y * W + x], h = melt - Math.Abs(u - v);
                            v = Math.Min(u, v);
                            if (h > 0) v -= h * h / (4 * melt);
                            d[y * W + x] = (float)v;
                        }
                    }
                }

                double bezel = 15 * scale, bend = 24 * scale * Glass.From(s, darkTheme).Bend;
                for (int y = 0; y < H; y++)
                    for (int x = from; x < to; x++)
                    {
                        int i = y * W + x;
                        double v = d[i], c = 0.5 - v;
                        cover[i] = (byte)(c <= 0 ? 0 : c >= 1 ? 255 : c * 255);
                        double sh = v <= 0 ? 1 : Math.Exp(-v / (3.2 * scale));
                        shadow[i] = (byte)(sh < 0.02 ? 0 : sh * 95);
                        rim[i] = 0; srcR[i] = srcG[i] = srcB[i] = i;
                        if (c <= 0 || -v > bezel + 1) continue;

                        double gx = d[y * W + Math.Min(W - 1, x + 1)] - d[y * W + Math.Max(0, x - 1)];
                        double gy = d[Math.Min(H - 1, y + 1) * W + x] - d[Math.Max(0, y - 1) * W + x];
                        double len = Math.Sqrt(gx * gx + gy * gy);
                        if (len < 1e-4) continue;
                        gx /= len; gy /= len;

                        // Convex edge: the closer to the rim, the further inside the light comes from.
                        double t = Math.Min(1, Math.Max(0, -v / bezel)), m = (1 - t) * (1 - t) * bend;
                        srcR[i] = At(x - gx * m * 0.86, y - gy * m * 0.86);
                        srcG[i] = At(x - gx * m, y - gy * m);
                        srcB[i] = At(x - gx * m * 1.14, y - gy * m * 1.14);
                        rim[i] = (float)Glass.Rim(-v, gx, gy, scale);
                    }
            }
        }

        int At(double x, double y)
        {
            int xi = (int)(x + 0.5), yi = (int)(y + 0.5);
            return Math.Max(0, Math.Min(H - 1, yi)) * W + Math.Max(0, Math.Min(W - 1, xi));
        }

        // ---------------------------------------------------------------- output

        void BuildGlass(Settings s, int from, int to)
        {
            var look = Glass.From(s, darkTheme);
            for (int y = 0; y < H; y++)
            {
                double v = (y + 0.5) / H;
                for (int x = from; x < to; x++)
                {
                    int i = y * W + x, o = i * 4, cv = cover[i], sh = shadow[i];
                    if (cv == 0) { glass[o] = glass[o + 1] = glass[o + 2] = 0; glass[o + 3] = (byte)sh; continue; }
                    double b = blurred[srcB[i] * 4], g = blurred[srcG[i] * 4 + 1], r = blurred[srcR[i] * 4 + 2], a = cv / 255.0;
                    look.Shade(ref b, ref g, ref r, v, rim[i], x, y);
                    glass[o] = Glass.Byte(b * a); glass[o + 1] = Glass.Byte(g * a); glass[o + 2] = Glass.Byte(r * a);
                    glass[o + 3] = (byte)Math.Max(cv, sh);
                }
            }
        }

        void Present()
        {
            byte* o = (byte*)output.Bits;
            double reach = 95 * scale, inv = 1 / (reach * reach);
            bool lit = glow > 0.005, clip = Os.ClassicTaskbar; // square buttons must not stick out of the round ends
            int lx0 = (int)(glowX - reach * 1.6), lx1 = (int)(glowX + reach * 1.6);
            fixed (byte* gl = glass) fixed (byte* ic = icons)
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int p = y * W + x, i = p * 4;
                        int b = gl[i], g = gl[i + 1], r = gl[i + 2], a = gl[i + 3];
                        if (lit && x > lx0 && x < lx1 && cover[p] != 0)
                        {
                            double dx = x - glowX, dy = (y - glowY) * 1.5;
                            double li = glow * Math.Exp(-(dx * dx + dy * dy) * inv * 2) * (0.11 + rim[p] * 0.9) * cover[p] / 255.0;
                            b += (int)((a - b) * li); g += (int)((a - g) * li); r += (int)((a - r) * li);
                        }
                        int ia = ic[i + 3];
                        if (ia != 0)
                        {
                            int ib = ic[i], ig = ic[i + 1], ir = ic[i + 2];
                            if (clip && cover[p] != 255)
                            {
                                int cv = cover[p];
                                ia = ia * cv / 255; ib = ib * cv / 255; ig = ig * cv / 255; ir = ir * cv / 255;
                            }
                            int k = 255 - ia;
                            b = ib + (b * k + 127) / 255; g = ig + (g * k + 127) / 255;
                            r = ir + (r * k + 127) / 255; a = ia + (a * k + 127) / 255;
                            if (b > a) b = a; if (g > a) g = a; if (r > a) r = a;
                        }
                        o[i] = (byte)b; o[i + 1] = (byte)g; o[i + 2] = (byte)r; o[i + 3] = (byte)a;
                    }

            var pos = new PT(rect.L, rect.T); var size = new PT(W, H); var zero = new PT(0, 0);
            var bl = new BLEND { Alpha = 255, Format = 1 };
            Native.UpdateLayeredWindow(overlay.Handle, IntPtr.Zero, ref pos, ref size, output.Dc, ref zero, 0, ref bl, 2);
        }

        /// <summary>
        /// Compares the screen with what we drew. Windows 10 exists in many versions; if one of them
        /// shows something else, a normal taskbar is better than a broken one.
        /// </summary>
        bool LooksRight()
        {
            if (Native.GetForegroundWindow() == IntPtr.Zero) return true; // locked or switching users
            int seen = 0, wrong = 0;
            using (var d = new Dib(W, H))
            {
                IntPtr dc = Native.GetDC(IntPtr.Zero);
                bool ok = Native.BitBlt(d.Dc, 0, 0, W, H, dc, rect.L, rect.T, 0x00CC0020);
                Native.ReleaseDC(IntPtr.Zero, dc);
                if (!ok) return true;
                byte* a = (byte*)d.Bits; byte* b = (byte*)output.Bits;
                for (int i = 0; i < W * H; i += 7)
                {
                    if (b[i * 4 + 3] != 255) continue;
                    seen++;
                    if (Math.Abs(a[i * 4] - b[i * 4]) + Math.Abs(a[i * 4 + 1] - b[i * 4 + 1]) + Math.Abs(a[i * 4 + 2] - b[i * 4 + 2]) > 90) wrong++;
                }
            }
            return seen == 0 || wrong < seen / 2;
        }

        void FreeBitmaps()
        {
            foreach (var d in new[] { cap, prev, back, backPrev, output }) if (d != null) d.Dispose();
            cap = prev = back = backPrev = output = null;
        }

        public void Dispose()
        {
            if (Alive) Restore(Taskbar);
            overlay.DestroyHandle();
            FreeBitmaps();
        }
    }

    /// <summary>Runs the glass on its own thread and follows Explorer when it restarts.</summary>
    sealed class GlassEngine
    {
        readonly Settings settings;
        Thread thread;
        volatile bool stop;

        public GlassEngine(Settings s) { settings = s; }

        public void Start()
        {
            if (thread != null) return;
            stop = false;
            thread = new Thread(Run) { IsBackground = true, Name = "taskbar" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public void Stop()
        {
            if (thread == null) return;
            stop = true;
            thread.Join(3000);
            thread = null;
        }

        void Run()
        {
            var bars = new List<GlassBar>();
            var clock = Stopwatch.StartNew();
            long nextScan = 0, lastFrame = 0;
            try
            {
                while (!stop)
                {
                    long now = clock.ElapsedMilliseconds;
                    if (now >= nextScan)
                    {
                        nextScan = now + 1000;
                        foreach (IntPtr h in GlassBar.FindTaskbars())
                            if (!bars.Exists(delegate(GlassBar b) { return b.Taskbar == h; })) bars.Add(new GlassBar(h));
                    }
                    bool busy = false;
                    for (int i = bars.Count - 1; i >= 0; i--)
                    {
                        if (!bars[i].Alive) { bars[i].Dispose(); bars.RemoveAt(i); continue; }
                        try { busy |= bars[i].Tick(now, settings); }
                        catch (Exception x) { Log.Write(x); bars[i].Dispose(); bars.RemoveAt(i); nextScan = now + 5000; }
                    }
                    Application.DoEvents();
                    if (busy) Glass.WaitFrame(clock, ref lastFrame);
                    else Thread.Sleep(30);
                }
            }
            catch (Exception x) { Log.Write(x); }
            finally { foreach (var b in bars) b.Dispose(); }
        }
    }
}
