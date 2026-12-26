using System;
using System.Threading;

namespace DripDisplay
{
    /// <summary>
    /// The glass itself: how light, blur and fill turn what is behind it into a pixel.
    /// Shared by the taskbar and the icon tiles, so both always look like the same material.
    ///
    /// Every control has to show on a plain black desktop too, where there is nothing to blur or
    /// bend. So blur also makes the glass milky, shine drives the highlights, and opacity fills it.
    /// </summary>
    struct Glass
    {
        /// <summary>0..1, straight from the sliders.</summary>
        public double Frost, Shine, Opacity;
        public bool Dark;

        static readonly sbyte[] grain = MakeGrain();

        public static Glass From(Settings s, bool dark)
        {
            return new Glass { Frost = s.Frost / 100.0, Shine = s.Shine / 100.0, Opacity = s.Opacity / 100.0, Dark = dark };
        }

        public int BlurRadius(double scale) { return (int)Math.Round(Frost * 11 * scale); }
        /// <summary>How far the edge bends the picture; 1 is the natural amount.</summary>
        public double Bend { get { return Shine * 1.5; } }

        /// <param name="v">Height inside the glass, 0 at the top and 1 at the bottom.</param>
        /// <param name="rim">Precomputed highlight at this spot.</param>
        public void Shade(ref double b, ref double g, ref double r, double v, double rim, int x, int y)
        {
            double l = 0.114 * b + 0.587 * g + 0.299 * r;
            b = l + (b - l) * 1.35; g = l + (g - l) * 1.35; r = l + (r - l) * 1.35;

            // White text needs something dark behind it, and black text something light, whatever the sliders say.
            double help = Dark ? Math.Pow(Math.Max(0, l - 50) / 205, 0.7) * 0.7 : Math.Max(0, 165 - l) / 165 * 0.6;
            Mix(ref b, ref g, ref r, Dark ? 18 : 246, help);
            Mix(ref b, ref g, ref r, Dark ? 62 : 240, Opacity * 0.96);

            double up = 1 - v, sheen = Math.Max(0, 1 - v * 2.1);
            double add = 0.012
                + Frost * (0.08 + 0.17 * up * Math.Sqrt(Math.Max(0, up)) + 0.05 * v * v * v * v)
                + Shine * (0.13 * sheen * sheen)
                + rim * Shine * 1.55;
            Mix(ref b, ref g, ref r, 255, add);

            double n = grain[(y & 63) * 64 + (x & 63)] * Frost * 0.035;
            b += n; g += n; r += n;
        }

        static void Mix(ref double b, ref double g, ref double r, double to, double amount)
        {
            if (amount <= 0) return;
            if (amount > 1) amount = 1;
            b += (to - b) * amount; g += (to - g) * amount; r += (to - r) * amount;
        }

        /// <summary>
        /// Brightness of the edge. <paramref name="depth"/> is the distance inwards from the rim and
        /// (nx, ny) points outwards. Light comes from the top left; a weaker part returns bottom right.
        /// </summary>
        public static double Rim(double depth, double nx, double ny, double scale)
        {
            double dot = -0.45 * nx - 0.893 * ny;
            double facing = dot > 0 ? dot * dot * 0.74 : dot * dot * 0.42;
            double line = Math.Max(0, 1 - Math.Abs(depth - 0.75 * scale) / (1.05 * scale));
            return line * (0.11 + facing) + Math.Exp(-Math.Max(0, depth) / (4.5 * scale)) * (0.05 + 0.13 * Math.Max(0, dot));
        }

        public static byte Byte(double v) { return (byte)(v <= 0 ? 0 : v >= 255 ? 255 : v + 0.5); }

        /// <summary>Blurs the first three bytes of each pixel, twice, which looks close to a real lens blur.</summary>
        public static void Blur(byte[] px, byte[] tmp, int w, int h, int radius)
        {
            if (radius <= 0) return;
            for (int pass = 0; pass < 2; pass++)
            {
                BoxBlur(px, tmp, w, h, 4, w * 4, radius);
                BoxBlur(tmp, px, h, w, w * 4, 4, radius);
            }
        }

        static unsafe void BoxBlur(byte[] src, byte[] dst, int n, int lines, int step, int stride, int rad)
        {
            int size = rad * 2 + 1;
            fixed (byte* s0 = src) fixed (byte* d0 = dst)
                for (int ln = 0; ln < lines; ln++)
                    for (int k = 0; k < 3; k++)
                    {
                        byte* s = s0 + ln * stride + k; byte* d = d0 + ln * stride + k;
                        int sum = 0;
                        for (int i = -rad; i <= rad; i++) sum += s[Math.Max(0, Math.Min(n - 1, i)) * step];
                        for (int i = 0; i < n; i++)
                        {
                            d[i * step] = (byte)(sum / size);
                            sum += s[Math.Min(n - 1, i + rad + 1) * step] - s[Math.Max(0, i - rad) * step];
                        }
                    }
        }

        static sbyte[] MakeGrain()
        {
            var rnd = new Random(7);
            var g = new sbyte[64 * 64];
            for (int i = 0; i < g.Length; i++) g[i] = (sbyte)rnd.Next(-100, 101);
            return g;
        }

        /// <summary>
        /// Waits for the screen to be ready for another frame. Follows the monitor's own rhythm, so
        /// motion is even, but never faster than about 120 frames a second.
        /// </summary>
        public static void WaitFrame(System.Diagnostics.Stopwatch clock, ref long lastFrame)
        {
            do
            {
                if (Native.DwmFlush() != 0) Thread.Sleep(8);
            } while (clock.ElapsedMilliseconds - lastFrame < 7);
            lastFrame = clock.ElapsedMilliseconds;
        }
    }
}
