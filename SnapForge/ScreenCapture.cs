using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapForge
{
    public sealed class WindowInfo
    {
        public IntPtr Handle;
        public Int32Rect Bounds; // relative to virtual-screen origin, physical pixels
        public string Title;
        /// <summary>No standard DWM frame: the window may draw its own shadow in a transparent margin.</summary>
        public bool CustomFrame;
        public bool Trimmed;
    }

    public static class ScreenCapture
    {
        public static Int32Rect VirtualScreen => new Int32Rect(
            Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));

        /// <summary>Grabs every monitor as one Bgra32 bitmap (physical pixels, 96 dpi).</summary>
        public static BitmapSource CaptureVirtualScreen(bool includeCursor)
        {
            var vs = VirtualScreen;
            using var bmp = new System.Drawing.Bitmap(vs.Width, vs.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(vs.X, vs.Y, 0, 0, new System.Drawing.Size(vs.Width, vs.Height), System.Drawing.CopyPixelOperation.SourceCopy);
                if (includeCursor) DrawCursor(g, vs);
            }

            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, vs.Width, vs.Height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                int stride = vs.Width * 4;
                var px = new byte[stride * vs.Height];
                for (int y = 0; y < vs.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, px, y * stride, stride);
                for (int i = 3; i < px.Length; i += 4) px[i] = 255; // force opaque alpha
                var src = BitmapSource.Create(vs.Width, vs.Height, 96, 96, PixelFormats.Bgra32, null, px, stride);
                src.Freeze();
                return src;
            }
            finally { bmp.UnlockBits(data); }
        }

        /// <summary>Grabs one screen rectangle (absolute physical coords) as Bgra32 bytes.</summary>
        public static byte[] CaptureRectPixels(Int32Rect r)
        {
            using var bmp = new System.Drawing.Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
                g.CopyFromScreen(r.X, r.Y, 0, 0, new System.Drawing.Size(r.Width, r.Height), System.Drawing.CopyPixelOperation.SourceCopy);
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, r.Width, r.Height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                int stride = r.Width * 4;
                var px = new byte[stride * r.Height];
                for (int y = 0; y < r.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, px, y * stride, stride);
                for (int i = 3; i < px.Length; i += 4) px[i] = 255;
                return px;
            }
            finally { bmp.UnlockBits(data); }
        }

        internal static void DrawCursor(System.Drawing.Graphics g, Int32Rect vs)
        {
            var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
            if (!Native.GetCursorInfo(ref ci) || ci.flags != Native.CURSOR_SHOWING) return;
            if (!Native.GetIconInfo(ci.hCursor, out var ii)) return;
            try
            {
                int x = ci.ptScreenPos.X - ii.xHotspot - vs.X;
                int y = ci.ptScreenPos.Y - ii.yHotspot - vs.Y;
                var hdc = g.GetHdc();
                try { Native.DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, Native.DI_NORMAL); }
                finally { g.ReleaseHdc(hdc); }
            }
            finally
            {
                if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
            }
        }

        /// <summary>Visible top-level windows, top of z-order first.</summary>
        public static List<WindowInfo> EnumerateWindows()
        {
            var vs = VirtualScreen;
            var list = new List<WindowInfo>();
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
                if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                if ((ex & Native.WS_EX_TRANSPARENT) != 0 && (ex & Native.WS_EX_LAYERED) != 0) return true;
                Native.GetWindowRect(h, out var wr);
                if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, Marshal.SizeOf<Native.RECT>()) != 0)
                    r = wr;
                int w = r.Right - r.Left, ht = r.Bottom - r.Top;
                if (w < 8 || ht < 8) return true;
                var sb = new StringBuilder(256);
                Native.GetWindowText(h, sb, sb.Capacity);
                bool custom = r.Left == wr.Left && r.Top == wr.Top && r.Right == wr.Right && r.Bottom == wr.Bottom && !Native.IsZoomed(h);
                list.Add(new WindowInfo { Handle = h, Bounds = new Int32Rect(r.Left - vs.X, r.Top - vs.Y, w, ht), Title = sb.ToString(), CustomFrame = custom });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>
        /// For windows that draw their own shadow inside a transparent margin: renders the window alone with
        /// PrintWindow (transparent areas come out black) and compares it with the real screenshot. Opaque window
        /// pixels match; the margin shows the desktop on screen but not in the rendering. Returns the bounds of the
        /// matching area (absolute screen coords), or null when there is nothing to trim.
        /// </summary>
        /// <param name="screenPx">Bgra32 pixels of the virtual-screen screenshot.</param>
        public static string LastTrimInfo;

        public static Int32Rect? OpaqueBounds(IntPtr hwnd, byte[] screenPx, int screenW, int screenH)
        {
            if (!Native.GetWindowRect(hwnd, out var wr)) return null;
            int w = wr.Right - wr.Left, h = wr.Bottom - wr.Top;
            if (w < 16 || h < 16 || (long)w * h > 40_000_000) return null;

            IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen), dib = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                var bmi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                dib = Native.CreateDIBSection(mem, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero) return null;
                old = Native.SelectObject(mem, dib);
                if (!Native.PrintWindow(hwnd, mem, Native.PW_RENDERFULLCONTENT)) { LastTrimInfo = "PrintWindow failed"; return null; }
                var px = new byte[w * h * 4];
                Marshal.Copy(bits, px, 0, px.Length);

                var vs = VirtualScreen;
                int ox = wr.Left - vs.X, oy = wr.Top - vs.Y;
                bool Match(int x, int y)
                {
                    int sx = ox + x, sy = oy + y;
                    if (sx < 0 || sy < 0 || sx >= screenW || sy >= screenH) return false;
                    int i = (y * w + x) * 4, j = (sy * screenW + sx) * 4;
                    return Math.Abs(px[i] - screenPx[j]) <= 10 && Math.Abs(px[i + 1] - screenPx[j + 1]) <= 10 && Math.Abs(px[i + 2] - screenPx[j + 2]) <= 10;
                }
                // A row/column belongs to the window when most of its pixels match the screen.
                bool RowIn(int y, int x0, int x1) { int m = 0, n = 0; for (int x = x0; x <= x1; x += 2, n++) if (Match(x, y)) m++; return m > n * 0.5; }
                bool ColIn(int x, int y0, int y1) { int m = 0, n = 0; for (int y = y0; y <= y1; y += 2, n++) if (Match(x, y)) m++; return m > n * 0.5; }

                int top = 0, bottom = h - 1, left = 0, right = w - 1;
                // Two passes: rows are judged over the current column span and vice versa.
                for (int pass = 0; pass < 2; pass++)
                {
                    while (top < bottom && !RowIn(top, left, right)) top++;
                    while (bottom > top && !RowIn(bottom, left, right)) bottom--;
                    while (left < right && !ColIn(left, top, bottom)) left++;
                    while (right > left && !ColIn(right, top, bottom)) right--;
                }
                LastTrimInfo = $"trim l{left} t{top} r{w - 1 - right} b{h - 1 - bottom} of {w}x{h}";

                int nw = right - left + 1, nh = bottom - top + 1;
                if (nw == w && nh == h) return null;              // nothing to trim
                if (nw < w * 0.6 || nh < h * 0.6) return null;    // implausible (e.g. window covered): leave it alone
                if (left > 64 || top > 64 || w - 1 - right > 64 || h - 1 - bottom > 64) return null; // shadows are thin
                return new Int32Rect(wr.Left + left, wr.Top + top, nw, nh);
            }
            finally
            {
                if (old != IntPtr.Zero) Native.SelectObject(mem, old);
                if (dib != IntPtr.Zero) Native.DeleteObject(dib);
                Native.DeleteDC(mem);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        public static BitmapSource Crop(BitmapSource src, Int32Rect r)
        {
            int x = Math.Clamp(r.X, 0, src.PixelWidth - 1), y = Math.Clamp(r.Y, 0, src.PixelHeight - 1);
            int w = Math.Clamp(r.Width, 1, src.PixelWidth - x), h = Math.Clamp(r.Height, 1, src.PixelHeight - y);
            var conv = src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            var px = new byte[w * h * 4];
            conv.CopyPixels(new Int32Rect(x, y, w, h), px, w * 4, 0);
            var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            result.Freeze();
            return result;
        }
    }
}
