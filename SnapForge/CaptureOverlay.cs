using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace SnapForge
{
    public enum OverlayAction { Image, Video, Scrolling }

    /// <summary>
    /// Full-virtual-screen "frozen" overlay. Hover highlights windows (click to take one),
    /// drag selects a region. A magnifier shows pixel-precise position and colour.
    /// </summary>
    public sealed class CaptureOverlay : Window
    {
        readonly BitmapSource _shot;
        readonly byte[] _px;
        readonly int _w, _h;
        readonly List<WindowInfo> _windows;
        readonly Grid _root = new Grid();
        readonly Canvas _layer = new Canvas { IsHitTestVisible = false };
        readonly Path _dim = new Path { Fill = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)) };
        readonly Rectangle _sel = new Rectangle { Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20)), StrokeThickness = 2 };
        readonly Line _hLine = new Line(), _vLine = new Line();
        readonly Border _magBox;
        readonly ImageBrush _magBrush;
        readonly Rectangle _magCell;
        readonly TextBlock _magText = new TextBlock { Foreground = Brushes.White, FontFamily = new FontFamily("Consolas"), FontSize = 11, Margin = new Thickness(2, 4, 2, 1) };
        readonly Border _sizeTag;
        readonly TextBlock _sizeText = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold };
        readonly TextBlock _help;

        const int MagSize = 128, MagPixels = 17;
        Point? _downPx;
        bool _dragging;
        Int32Rect? _current;

        public Int32Rect? Result { get; private set; }
        public OverlayAction Action { get; private set; } = OverlayAction.Image;

        readonly bool _actionBar;
        readonly UiElementCache _elements = new UiElementCache();
        Int32Rect? _smallest;
        int _level, _levels;
        Point _lastDip;
        readonly Canvas _ui = new Canvas();
        Border _bar;
        Int32Rect? _pending;

        public CaptureOverlay(BitmapSource shot, List<WindowInfo> windows, string help = null, bool actionBar = false)
        {
            _actionBar = actionBar;
            _elements.Ready += h => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_pending == null && _downPx == null && IsVisible) UpdateAt(_lastDip);
            }));
            Closed += (s, e) =>
            {
                _elements.Close();
                App.Current?.ScheduleCleanup();
            };
            _shot = shot;
            _windows = windows;
            _w = shot.PixelWidth;
            _h = shot.PixelHeight;
            _px = new byte[_w * _h * 4];
            shot.CopyPixels(_px, _w * 4, 0);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = Brushes.Black;
            Cursor = Cursors.Cross;
            Left = 0; Top = 0; Width = 200; Height = 200;

            var img = new Image { Source = shot, Stretch = Stretch.Fill, SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            _root.Children.Add(img);
            _root.Children.Add(_layer);
            _root.Children.Add(_ui);
            Content = _root;
            if (actionBar) BuildActionBar();

            foreach (var l in new[] { _hLine, _vLine })
            {
                l.Stroke = new SolidColorBrush(Color.FromArgb(200, 0xFF, 0xB0, 0x20));
                l.StrokeThickness = 1;
                l.StrokeDashArray = new DoubleCollection { 4, 3 };
            }

            _magBrush = new ImageBrush(shot) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(_magBrush, BitmapScalingMode.NearestNeighbor);
            var mag = new Rectangle { Width = MagSize, Height = MagSize, Fill = _magBrush };
            RenderOptions.SetBitmapScalingMode(mag, BitmapScalingMode.NearestNeighbor);
            double cell = (double)MagSize / MagPixels;
            _magCell = new Rectangle { Width = cell + 2, Height = cell + 2, Stroke = Brushes.White, StrokeThickness = 1 };
            var magCanvas = new Canvas { Width = MagSize, Height = MagSize, ClipToBounds = true };
            magCanvas.Children.Add(mag);
            magCanvas.Children.Add(new Line { X1 = MagSize / 2.0, X2 = MagSize / 2.0, Y1 = 0, Y2 = MagSize, Stroke = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)) });
            magCanvas.Children.Add(new Line { Y1 = MagSize / 2.0, Y2 = MagSize / 2.0, X1 = 0, X2 = MagSize, Stroke = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)) });
            Canvas.SetLeft(_magCell, MagPixels / 2 * cell - 1);
            Canvas.SetTop(_magCell, MagPixels / 2 * cell - 1);
            magCanvas.Children.Add(_magCell);
            var magStack = new StackPanel();
            magStack.Children.Add(magCanvas);
            magStack.Children.Add(_magText);
            _magBox = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(235, 28, 30, 34)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(3),
                Child = magStack
            };

            _sizeTag = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(235, 28, 30, 34)),
                CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 3, 7, 3), Child = _sizeText
            };

            _help = new TextBlock
            {
                Text = help ?? "Click a window or UI element  •  Title bar = whole window  •  Wheel = bigger/smaller  •  Drag for a region  •  Esc = cancel",
                Foreground = Brushes.White, FontSize = 13, Padding = new Thickness(14, 7, 14, 7),
                Background = new SolidColorBrush(Color.FromArgb(220, 28, 30, 34))
            };

            _layer.Children.Add(_dim);
            _layer.Children.Add(_sel);
            _layer.Children.Add(_hLine);
            _layer.Children.Add(_vLine);
            _layer.Children.Add(_sizeTag);
            _layer.Children.Add(_help);
            _layer.Children.Add(_magBox);

            Loaded += (s, e) =>
            {
                ApplyGuidePrefs();
                Position();
                Activate();
                Focus();
                Keyboard.Focus(this);
                Dispatcher.BeginInvoke(new Action(() => UpdateAt(Mouse.GetPosition(_root))), System.Windows.Threading.DispatcherPriority.Loaded);
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if (PresentationSource.FromVisual(this) is HwndSource src) src.AddHook(Hook);
            Position();
        }

        // We map coordinates by ratio, so ignore per-monitor DPI change resizes.
        IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_DPICHANGED) handled = true;
            return IntPtr.Zero;
        }

        void Position()
        {
            var vs = ScreenCapture.VirtualScreen;
            Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HWND_TOPMOST, vs.X, vs.Y, vs.Width, vs.Height, Native.SWP_SHOWWINDOW);
        }

        double Kx => _root.ActualWidth / _w;
        double Ky => _root.ActualHeight / _h;
        Point ToPx(Point dip) => new Point(dip.X / Kx, dip.Y / Ky);
        Rect ToDip(Int32Rect r) => new Rect(r.X * Kx, r.Y * Ky, r.Width * Kx, r.Height * Ky);

        Int32Rect FromPoints(Point a, Point b)
        {
            int x1 = (int)Math.Floor(Math.Clamp(Math.Min(a.X, b.X), 0, _w));
            int y1 = (int)Math.Floor(Math.Clamp(Math.Min(a.Y, b.Y), 0, _h));
            int x2 = (int)Math.Ceiling(Math.Clamp(Math.Max(a.X, b.X), 0, _w));
            int y2 = (int)Math.Ceiling(Math.Clamp(Math.Max(a.Y, b.Y), 0, _h));
            return new Int32Rect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
        }

        static bool Inside(Int32Rect b, int x, int y) => x >= b.X && y >= b.Y && x < b.X + b.Width && y < b.Y + b.Height;

        Int32Rect? ClipToScreen(Int32Rect b)
        {
            int x1 = Math.Max(0, b.X), y1 = Math.Max(0, b.Y);
            int x2 = Math.Min(_w, b.X + b.Width), y2 = Math.Min(_h, b.Y + b.Height);
            return x2 - x1 > 0 && y2 - y1 > 0 ? new Int32Rect(x1, y1, x2 - x1, y2 - y1) : null;
        }

        /// <summary>
        /// Smart selection: the smallest UI element under the pointer (panel, toolbar, list…),
        /// the whole window over its title bar, and the mouse wheel steps to larger / smaller elements.
        /// </summary>
        Int32Rect? SmartAt(int x, int y)
        {
            var w = HitWindow(x, y);
            if (w == null) return null;
            var win = ClipToScreen(w.Bounds);
            if (win == null || !Settings.Current.SmartSelect) { _smallest = null; return win; }

            uint dpi = Native.GetDpiForWindow(w.Handle);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            if (y - w.Bounds.Y < 34 * scale) { _smallest = null; _level = 0; return win; } // title bar → whole window

            var vs = ScreenCapture.VirtualScreen;
            var rects = _elements.Get(w.Handle, new Int32Rect(w.Bounds.X + vs.X, w.Bounds.Y + vs.Y, w.Bounds.Width, w.Bounds.Height));
            if (rects == null) return win; // still scanning; Ready refreshes the highlight

            var cands = new List<Int32Rect>();
            foreach (var r in rects)
            {
                var rel = new Int32Rect(r.X - vs.X, r.Y - vs.Y, r.Width, r.Height);
                if (Inside(rel, x, y) && ClipToScreen(rel) is Int32Rect c) cands.Add(c);
            }
            cands.Sort((a, b) => ((long)a.Width * a.Height).CompareTo((long)b.Width * b.Height));
            cands.Add(win.Value);
            if (_smallest == null || !_smallest.Value.Equals(cands[0])) { _smallest = cands[0]; _level = 0; }
            _level = Math.Clamp(_level, 0, cands.Count - 1);
            _levels = cands.Count;
            return cands[_level];
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_pending != null || _downPx != null) return;
            _level = Math.Clamp(_level + (e.Delta > 0 ? 1 : -1), 0, Math.Max(0, _levels - 1)); // wheel up = bigger
            UpdateAt(_lastDip);
        }

        WindowInfo HitWindow(int x, int y)
        {
            foreach (var w in _windows)
            {
                if (!Inside(w.Bounds, x, y)) continue;
                if (w.CustomFrame && !w.Trimmed)
                {
                    // Custom-drawn window: drop the transparent shadow margin around it.
                    w.Trimmed = true;
                    if (ScreenCapture.OpaqueBounds(w.Handle, _px, _w, _h) is Int32Rect o)
                    {
                        var vs = ScreenCapture.VirtualScreen;
                        w.Bounds = new Int32Rect(o.X - vs.X, o.Y - vs.Y, o.Width, o.Height);
                        if (!Inside(w.Bounds, x, y)) continue; // pointer is over the transparent margin
                    }
                }
                if (ClipToScreen(w.Bounds) != null) return w;
            }
            return null;
        }

        void UpdateAt(Point dip)
        {
            _lastDip = dip;
            if (_root.ActualWidth <= 0) return;
            double W = _root.ActualWidth, H = _root.ActualHeight;
            var px = ToPx(dip);
            int ix = Math.Clamp((int)Math.Floor(px.X), 0, _w - 1);
            int iy = Math.Clamp((int)Math.Floor(px.Y), 0, _h - 1);

            if (_downPx is Point d)
            {
                if (!_dragging && (Math.Abs(px.X - d.X) > 4 || Math.Abs(px.Y - d.Y) > 4)) _dragging = true;
                if (_dragging) _current = FromPoints(d, px);
            }
            else
            {
                _current = SmartAt(ix, iy);
            }

            _hLine.X1 = 0; _hLine.X2 = W; _hLine.Y1 = _hLine.Y2 = Math.Round(dip.Y) + 0.5;
            _vLine.Y1 = 0; _vLine.Y2 = H; _vLine.X1 = _vLine.X2 = Math.Round(dip.X) + 0.5;

            DrawSelection(_current);

            // Help banner: top-centre of the monitor-ish area, hidden once dragging
            _help.Visibility = _dragging ? Visibility.Collapsed : Visibility.Visible;
            _help.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_help, Math.Clamp(dip.X - _help.DesiredSize.Width / 2, 0, Math.Max(0, W - _help.DesiredSize.Width)));
            Canvas.SetTop(_help, dip.Y < 120 ? H - _help.DesiredSize.Height - 40 : 24);

            // Magnifier
            _magBrush.Viewbox = new Rect(ix - MagPixels / 2, iy - MagPixels / 2, MagPixels, MagPixels);
            int i = (iy * _w + ix) * 4;
            var vs = ScreenCapture.VirtualScreen;
            _magText.Text = $"X {ix + vs.X}  Y {iy + vs.Y}\n#{_px[i + 2]:X2}{_px[i + 1]:X2}{_px[i]:X2}";
            _magBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var ms = _magBox.DesiredSize;
            double mx = dip.X + 24, my = dip.Y + 24;
            if (mx + ms.Width > W) mx = dip.X - 24 - ms.Width;
            if (my + ms.Height > H) my = dip.Y - 24 - ms.Height;
            Canvas.SetLeft(_magBox, mx);
            Canvas.SetTop(_magBox, my);
        }

        void DrawSelection(Int32Rect? sel)
        {
            double W = _root.ActualWidth, H = _root.ActualHeight;
            var full = new RectangleGeometry(new Rect(0, 0, W, H));
            if (sel is Int32Rect r && r.Width > 0 && r.Height > 0)
            {
                var rd = ToDip(r);
                _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(rd));
                _sel.Visibility = Visibility.Visible;
                Canvas.SetLeft(_sel, rd.X); Canvas.SetTop(_sel, rd.Y);
                _sel.Width = rd.Width; _sel.Height = rd.Height;
                _sizeText.Text = $"{r.Width} × {r.Height}";
                _sizeTag.Visibility = Visibility.Visible;
                _sizeTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double ty = rd.Y - _sizeTag.DesiredSize.Height - 4;
                if (ty < 0) ty = rd.Y + 4;
                Canvas.SetLeft(_sizeTag, Math.Clamp(rd.X, 0, Math.Max(0, W - _sizeTag.DesiredSize.Width)));
                Canvas.SetTop(_sizeTag, ty);
            }
            else
            {
                _dim.Data = full;
                _sel.Visibility = Visibility.Collapsed;
                _sizeTag.Visibility = Visibility.Collapsed;
            }
        }

        // ------------------------------------------------------------------ All-in-One action bar
        void BuildActionBar()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4) };
            row.Children.Add(BarButton("📷", "Image", "Capture an image (Enter / I)", () => Choose(OverlayAction.Image)));
            row.Children.Add(BarButton("⏺", "Video", "Record a video of this area (V)", () => Choose(OverlayAction.Video)));
            row.Children.Add(BarButton("⇕", "Scrolling", "Scroll and stitch this area (S)", () => Choose(OverlayAction.Scrolling)));
            row.Children.Add(BarButton("✕", null, "Cancel (Esc)", () => { Result = null; Close(); }));
            _bar = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(245, 38, 40, 44)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x4E, 0x55)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Child = row, Visibility = Visibility.Collapsed, Cursor = Cursors.Arrow
            };
            _ui.Children.Add(_bar);
        }

        static Button BarButton(string glyph, string label, string tip, Action click)
        {
            var sp = new StackPanel { Orientation = Orientation.Vertical, MinWidth = label == null ? 30 : 58 };
            sp.Children.Add(new TextBlock { Text = glyph, FontSize = 18, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Segoe UI Symbol") });
            if (label != null) sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0xD0, 0xD3, 0xD8)), HorizontalAlignment = HorizontalAlignment.Center });
            var b = new Button
            {
                Content = sp, ToolTip = tip, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Focusable = false
            };
            b.Click += (s, e) => click();
            return b;
        }

        void ShowActionBar(Int32Rect r)
        {
            _pending = r;
            _current = r;
            DrawSelection(r);
            _help.Visibility = Visibility.Collapsed;
            _magBox.Visibility = Visibility.Collapsed;
            _hLine.Visibility = _vLine.Visibility = Visibility.Collapsed;
            _bar.Visibility = Visibility.Visible;
            _bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var bs = _bar.DesiredSize;
            var rd = ToDip(r);
            double W = _root.ActualWidth, H = _root.ActualHeight;
            double x = Math.Clamp(rd.Right - bs.Width, 4, Math.Max(4, W - bs.Width - 4));
            double y = rd.Bottom + 8;
            if (y + bs.Height > H - 4) y = rd.Y - bs.Height - 8;           // above
            if (y < 4) y = rd.Bottom - bs.Height - 12;                      // inside, bottom-right
            Canvas.SetLeft(_bar, x);
            Canvas.SetTop(_bar, y);
        }

        /// <summary>Preferences > Capture: magnifier and crosshair lines.</summary>
        void ApplyGuidePrefs()
        {
            _magBox.Visibility = Settings.Current.ShowMagnifier ? Visibility.Visible : Visibility.Collapsed;
            _hLine.Visibility = _vLine.Visibility = Settings.Current.ShowCrosshair ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Test hook: smart selection at an absolute screen point, after stepping the wheel <paramref name="wheelUp"/> times.</summary>
        internal async System.Threading.Tasks.Task<Int32Rect?> SmartAtForTest(int absX, int absY, int wheelUp)
        {
            var vs = ScreenCapture.VirtualScreen;
            int x = absX - vs.X, y = absY - vs.Y;
            for (int i = 0; i < 100; i++)
            {
                var w = HitWindow(x, y);
                if (w == null || _elements.Get(w.Handle, new Int32Rect(w.Bounds.X + vs.X, w.Bounds.Y + vs.Y, w.Bounds.Width, w.Bounds.Height)) != null) break;
                await System.Threading.Tasks.Task.Delay(50);
            }
            _smallest = null;
            SmartAt(x, y);
            _level = Math.Max(0, wheelUp);
            var r = SmartAt(x, y);
            _current = r;
            DrawSelection(r);
            return r is Int32Rect rr ? new Int32Rect(rr.X + vs.X, rr.Y + vs.Y, rr.Width, rr.Height) : null;
        }

        internal void ShowActionBarForTest(Int32Rect r) => ShowActionBar(r);

        void HideActionBar()
        {
            _pending = null;
            _bar.Visibility = Visibility.Collapsed;
            ApplyGuidePrefs();
        }

        void Choose(OverlayAction a)
        {
            if (_pending is not Int32Rect r) return;
            Action = a;
            Result = r;
            Close();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_pending != null) return;
            UpdateAt(e.GetPosition(_root));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (_pending != null) HideActionBar(); // start a new selection
            _downPx = ToPx(e.GetPosition(_root));
            _dragging = false;
            CaptureMouse();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            ReleaseMouseCapture();
            if (_downPx == null) return;
            if (_dragging)
            {
                if (_current is Int32Rect r && r.Width >= 3 && r.Height >= 3) { Finish(r); return; }
                _downPx = null; _dragging = false;
                UpdateAt(e.GetPosition(_root));
                return;
            }
            Finish(_current ?? new Int32Rect(0, 0, _w, _h));
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            Result = null;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape) { Result = null; Close(); return; }
            if (_pending != null)
            {
                if (e.Key == Key.Enter || e.Key == Key.I) Choose(OverlayAction.Image);
                else if (e.Key == Key.V) Choose(OverlayAction.Video);
                else if (e.Key == Key.S) Choose(OverlayAction.Scrolling);
                return;
            }
            if (e.Key == Key.Enter) Finish(new Int32Rect(0, 0, _w, _h));
        }

        void Finish(Int32Rect r)
        {
            if (_actionBar)
            {
                _downPx = null;
                _dragging = false;
                ShowActionBar(r);
                return;
            }
            Result = r;
            Close();
        }
    }
}
