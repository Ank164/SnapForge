using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapForge
{
    public sealed class ScrollResult
    {
        public BitmapSource Image;
        public int Frames;
        public string EndReason;
    }

    /// <summary>
    /// Scrolls the content under a screen rectangle with synthetic mouse-wheel input, grabs a frame
    /// after each step and stitches the frames by detecting the vertical overlap between them.
    /// Fixed headers/footers (title bars, sticky toolbars) and the moving scrollbar are handled.
    /// </summary>
    public static class ScrollingCapture
    {
        public const int MaxHeight = 20000;
        public static Action<string> Debug;
        const int MaxFrames = 300;

        /// <param name="rect">Area to capture, relative to the virtual-screen origin (as returned by the overlay).</param>
        public static async Task<ScrollResult> Run(Int32Rect rect)
        {
            var vs = ScreenCapture.VirtualScreen;
            var screen = new Int32Rect(rect.X + vs.X, rect.Y + vs.Y, rect.Width, rect.Height);
            int cx = screen.X + screen.Width / 2, cy = screen.Y + screen.Height / 2;

            // Don't let a still-held hotkey modifier turn our wheel events into Ctrl+wheel zoom.
            for (int i = 0; i < 40 && (Native.KeyDown(0x11) || Native.KeyDown(0x10) || Native.KeyDown(0x12)); i++)
                await Task.Delay(50);

            Native.GetCursorPos(out var oldCursor);
            var target = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = cx, Y = cy }), Native.GA_ROOT);
            if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
            Native.SetCursorPos(cx, cy);

            var hud = new ScrollHud(screen);
            hud.Show();
            try
            {
                await Task.Delay(250);
                var first = await GrabStable(screen);
                var stitch = new Stitcher(first, screen.Width, screen.Height);
                int notches = 1;
                bool calibrated = false;
                string reason = "Reached the end";

                while (true)
                {
                    if (hud.StopRequested || Native.KeyDown(0x1B)) { reason = "Stopped"; break; }
                    if (stitch.Height >= MaxHeight) { reason = $"Reached the {MaxHeight:N0} px limit"; break; }
                    if (stitch.FrameCount >= MaxFrames) { reason = "Reached the frame limit"; break; }

                    Native.SetCursorPos(cx, cy);
                    // One event per notch, spaced out — batched events get coalesced by some apps.
                    for (int n = 0; n < notches; n++)
                    {
                        if (Native.WheelDown(1) == 0) Debug?.Invoke($"SendInput failed, err={Marshal.GetLastWin32Error()}");
                        await Task.Delay(25);
                    }
                    await Task.Delay(120);
                    var frame = await GrabStable(screen);
                    var r = stitch.Add(frame);
                    if (r == Stitcher.Status.NoChange)
                    {
                        if (stitch.FrameCount == 1) reason = "Nothing scrolled — is the content scrollable, or already at the bottom?";
                        break;
                    }
                    if (r == Stitcher.Status.NoMatch) { reason = "Stopped: the content changed too much between frames"; break; }

                    if (!calibrated)
                    {
                        calibrated = true;
                        double perNotch = Math.Max(1, stitch.LastDy / (double)notches);
                        notches = Math.Clamp((int)(0.55 * stitch.ScrollAreaHeight / perNotch), 1, 15);
                    }
                    Debug?.Invoke($"frame {stitch.FrameCount}: dy={stitch.LastDy} notches={notches} scrollArea={stitch.ScrollAreaHeight}");
                    hud.Update(stitch.FrameCount, stitch.Height);
                }

                return new ScrollResult { Image = stitch.Compose(), Frames = stitch.FrameCount, EndReason = reason };
            }
            finally
            {
                hud.Close();
                Native.SetCursorPos(oldCursor.X, oldCursor.Y);
            }
        }

        /// <summary>Waits for smooth-scroll animations to settle: returns once two grabs in a row are identical.</summary>
        static async Task<byte[]> GrabStable(Int32Rect r)
        {
            var last = ScreenCapture.CaptureRectPixels(r);
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(90);
                var cur = ScreenCapture.CaptureRectPixels(r);
                if (cur.AsSpan().SequenceEqual(last)) return cur;
                last = cur;
            }
            return last;
        }
    }

    /// <summary>Overlap detection and stitching for vertically scrolled frames of identical size.</summary>
    public sealed class Stitcher
    {
        public enum Status { Added, NoChange, NoMatch }

        readonly int _w, _h, _matchW;
        readonly byte[] _first;
        byte[] _prev;
        ulong[] _prevHash;
        bool[] _prevDistinct;
        readonly List<(byte[] px, int y0, int y1)> _strips = new List<(byte[], int, int)>();
        int _fixedTop = -1, _fixedBottom = -1, _margin;
        readonly bool[] _colMismatch;

        public int FrameCount { get; private set; } = 1;
        public int Height { get; private set; }
        public int LastDy { get; private set; }
        public int ScrollAreaHeight => _h - Math.Max(0, _fixedTop) - Math.Max(0, _fixedBottom);

        public Stitcher(byte[] first, int width, int height)
        {
            _w = width; _h = height;
            _matchW = Math.Max(1, width - Math.Min(width / 5, 40)); // ignore the scrollbar column when matching
            _first = _prev = first;
            _colMismatch = new bool[width];
            (_prevHash, _prevDistinct) = HashRows(first);
            Height = height;
        }

        (ulong[], bool[]) HashRows(byte[] px)
        {
            var pix = MemoryMarshal.Cast<byte, uint>(px.AsSpan());
            var hash = new ulong[_h];
            var distinct = new bool[_h];
            for (int y = 0; y < _h; y++)
            {
                var row = pix.Slice(y * _w, _matchW);
                ulong h = 14695981039346656037UL;
                uint firstPx = row[0];
                bool uniform = true;
                foreach (uint v in row)
                {
                    if (v != firstPx) uniform = false;
                    h = (h ^ v) * 1099511628211UL;
                }
                hash[y] = h;
                distinct[y] = !uniform;
            }
            return (hash, distinct);
        }

        public Status Add(byte[] frame)
        {
            var (hash, distinct) = HashRows(frame);

            int top = 0;
            while (top < _h && hash[top] == _prevHash[top]) top++;
            if (top >= _h) return Status.NoChange;
            int bottom = 0;
            while (bottom < _h - top && hash[_h - 1 - bottom] == _prevHash[_h - 1 - bottom]) bottom++;
            if (top + bottom > _h - 12) return Status.NoChange; // only a sliver changed (caret, hover)

            // Vote for the shift d where new row i shows what old row i+d showed.
            var index = new Dictionary<ulong, List<int>>();
            for (int j = top; j < _h - bottom; j++)
            {
                if (!_prevDistinct[j]) continue;
                if (!index.TryGetValue(_prevHash[j], out var list)) index[_prevHash[j]] = list = new List<int>();
                list.Add(j);
            }
            var votes = new Dictionary<int, int>();
            for (int i = top; i < _h - bottom; i++)
            {
                if (!distinct[i] || !index.TryGetValue(hash[i], out var list)) continue;
                foreach (int j in list)
                {
                    int d = j - i;
                    if (d > 0) votes[d] = votes.GetValueOrDefault(d) + 1;
                }
            }
            if (votes.Count == 0) return Status.NoMatch;
            int best = votes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;

            // Verify the overlap really lines up.
            int considered = 0, matched = 0;
            for (int i = top; i < _h - bottom - best; i++)
            {
                if (!distinct[i] && !_prevDistinct[i + best]) continue;
                considered++;
                if (hash[i] == _prevHash[i + best]) matched++;
            }
            if (matched < 3 || matched < considered * 0.6) return Status.NoMatch;

            if (_fixedTop < 0)
            {
                _fixedTop = top;
                _fixedBottom = bottom;
                // Cut strips a little above the frame's bottom edge, where scroll arrows / borders live.
                _margin = Math.Min(16, Math.Max(0, (_h - bottom - top) / 4));
                _strips.Add((_first, 0, _h - _fixedBottom - _margin));
            }
            int y1 = _h - _fixedBottom - _margin;
            int y0 = Math.Max(top, y1 - best);
            if (y1 > y0) _strips.Add((frame, y0, y1));

            // Right-hand columns that don't move with the content (scrollbar) get cropped at the end.
            var pa = MemoryMarshal.Cast<byte, uint>(_prev.AsSpan());
            var pb = MemoryMarshal.Cast<byte, uint>(frame.AsSpan());
            for (int i = top; i < _h - bottom - best; i++)
            {
                if (hash[i] != _prevHash[i + best]) continue;
                int rb = i * _w, ra = (i + best) * _w;
                for (int x = _matchW; x < _w; x++)
                    if (pb[rb + x] != pa[ra + x]) _colMismatch[x] = true;
            }

            LastDy = best;
            Height += y1 - y0;
            FrameCount++;
            _prev = frame;
            _prevHash = hash;
            _prevDistinct = distinct;
            return Status.Added;
        }

        public BitmapSource Compose()
        {
            int stride = _w * 4;
            if (_strips.Count == 0)
            {
                var single = BitmapSource.Create(_w, _h, 96, 96, PixelFormats.Bgra32, null, _first, stride);
                single.Freeze();
                return single;
            }
            // Crop the scrollbar: leftmost non-scrolling column in the right band, if that band is mostly non-scrolling.
            int outW = _w;
            for (int x = _matchW; x < _w; x++)
            {
                if (!_colMismatch[x]) continue;
                int bad = 0;
                for (int k = x; k < _w; k++) if (_colMismatch[k]) bad++;
                if (bad >= 0.6 * (_w - x)) { outW = x; break; }
            }

            int footer = Math.Max(0, _fixedBottom) + _margin;
            int total = _strips.Sum(s => s.y1 - s.y0) + footer;
            int outStride = outW * 4;
            var outPx = new byte[outStride * total];
            int dstRow = 0;
            void CopyRows(byte[] px, int y0, int y1)
            {
                for (int y = y0; y < y1; y++, dstRow++)
                    Buffer.BlockCopy(px, y * stride, outPx, dstRow * outStride, outStride);
            }
            foreach (var (px, y0, y1) in _strips) CopyRows(px, y0, y1);
            if (footer > 0) CopyRows(_prev, _h - footer, _h);
            var bmp = BitmapSource.Create(outW, total, 96, 96, PixelFormats.Bgra32, null, outPx, outStride);
            bmp.Freeze();
            return bmp;
        }
    }

    /// <summary>Small floating status panel. It never takes focus and is excluded from screen capture.</summary>
    public sealed class ScrollHud : Window
    {
        readonly TextBlock _status = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        readonly Int32Rect _screen;
        public bool StopRequested { get; private set; }

        public ScrollHud(Int32Rect screenRect)
        {
            _screen = screenRect;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = new SolidColorBrush(Color.FromRgb(0x27, 0x2B, 0x31));
            FontFamily = new FontFamily("Segoe UI");

            var stop = new Button
            {
                Content = "Stop", Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(16, 0, 0, 0),
                Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)),
                BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand
            };
            stop.Click += (s, e) => StopRequested = true;
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = "Scrolling capture…", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 14 });
            text.Children.Add(_status);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 10, 14, 10) };
            row.Children.Add(text);
            row.Children.Add(stop);
            Content = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), BorderThickness = new Thickness(1), Child = row };
            _status.Text = "Starting — press Esc to stop";
        }

        public void Update(int frames, int height) => _status.Text = $"{frames} frames · {height:N0} px  —  Esc to stop";

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE);
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            // Below the capture area if it fits on that monitor, otherwise just inside its bottom edge.
            var h = new WindowInteropHelper(this).Handle;
            Native.GetWindowRect(h, out var wr);
            int w = wr.Right - wr.Left, ht = wr.Bottom - wr.Top;
            var mon = System.Windows.Forms.Screen.FromRectangle(new System.Drawing.Rectangle(_screen.X, _screen.Y, _screen.Width, _screen.Height)).WorkingArea;
            int x = Math.Clamp(_screen.X + _screen.Width / 2 - w / 2, mon.Left, Math.Max(mon.Left, mon.Right - w));
            int y = _screen.Y + _screen.Height + 10;
            if (y + ht > mon.Bottom) y = Math.Max(mon.Top, _screen.Y + _screen.Height - ht - 16);
            Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, w, ht, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
    }
}
