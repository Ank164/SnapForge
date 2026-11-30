using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SnapForge
{
    static class CaptureExclusion
    {
        /// <summary>Never takes focus and never appears in screen captures/recordings.</summary>
        public static void Apply(Window w, bool clickThrough)
        {
            var h = new WindowInteropHelper(w).Handle;
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
            if (clickThrough) ex |= Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED;
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex);
            Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE);
        }
    }

    /// <summary>Dashed outline around the area being recorded (click-through, not recorded).</summary>
    public sealed class RegionFrame : Window
    {
        readonly Int32Rect _screen;

        public RegionFrame(Int32Rect screenRect)
        {
            _screen = screenRect;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            IsHitTestVisible = false;
            Left = -10000; Top = -10000; Width = 10; Height = 10;
            Content = new Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)),
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 4, 2 }
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            CaptureExclusion.Apply(this, true);
            if (PresentationSource.FromVisual(this) is HwndSource src)
                src.AddHook((IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == Native.WM_DPICHANGED) handled = true;
                    return IntPtr.Zero;
                });
            Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HWND_TOPMOST,
                _screen.X - 3, _screen.Y - 3, _screen.Width + 6, _screen.Height + 6, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
    }

    /// <summary>Floating recording controls: timer, pause/resume, stop, discard.</summary>
    public sealed class RecordingHud : Window
    {
        readonly VideoRecorder _rec;
        readonly Int32Rect _screen;
        readonly TextBlock _time = new TextBlock { Foreground = Brushes.White, FontSize = 16, FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 14, 0) };
        readonly Ellipse _dot = new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), VerticalAlignment = VerticalAlignment.Center };
        readonly Button _pause;
        readonly DispatcherTimer _timer;

        public event Action StopClicked;
        public event Action DiscardClicked;

        public RecordingHud(VideoRecorder rec, Int32Rect screenRect, string stopHotkey)
        {
            _rec = rec;
            _screen = screenRect;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = new SolidColorBrush(Color.FromRgb(0x27, 0x2B, 0x31));
            FontFamily = new FontFamily("Segoe UI");
            Left = -10000; Top = -10000;

            _pause = MakeButton("❚❚ Pause", Color.FromRgb(0x3A, 0x40, 0x48), "Pause / resume");
            _pause.Click += (s, e) =>
            {
                if (_rec.IsPaused) _rec.Resume(); else _rec.Pause();
                Refresh();
            };
            var stop = MakeButton("■ Stop", Color.FromRgb(0xE5, 0x48, 0x4D), $"Stop and open in the editor ({stopHotkey})");
            stop.Click += (s, e) => StopClicked?.Invoke();
            var discard = MakeButton("✕", Color.FromRgb(0x3A, 0x40, 0x48), "Discard this recording");
            discard.Click += (s, e) =>
            {
                if (MessageBox.Show("Discard this recording?", "SnapForge", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    DiscardClicked?.Invoke();
            };

            string audio = rec.HasMic && rec.HasSystemAudio ? "Mic + system audio"
                : rec.HasMic ? "Microphone" : rec.HasSystemAudio ? "System audio" : "No audio";
            var info = new TextBlock { Text = $"{rec.Width}×{rec.Height}  ·  {audio}", Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 8, 8) };
            row.Children.Add(_dot);
            row.Children.Add(_time);
            row.Children.Add(info);
            row.Children.Add(_pause);
            row.Children.Add(stop);
            row.Children.Add(discard);
            var border = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), BorderThickness = new Thickness(1), Child = row, Cursor = Cursors.SizeAll, ToolTip = "Drag to move" };
            border.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource is not Button) try { DragMove(); } catch { } };
            Content = border;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (s, e) => Refresh();
            _timer.Start();
            Refresh();
            Closed += (s, e) => _timer.Stop();
        }

        static Button MakeButton(string text, Color bg, string tip) => new Button
        {
            Content = text, ToolTip = tip, Foreground = Brushes.White, Background = new SolidColorBrush(bg),
            BorderThickness = new Thickness(0), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand, FontWeight = FontWeights.SemiBold
        };

        void Refresh()
        {
            var t = _rec.Elapsed;
            _time.Text = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
            bool paused = _rec.IsPaused;
            _pause.Content = paused ? "● Resume" : "❚❚ Pause";
            _dot.Fill = new SolidColorBrush(paused ? Color.FromRgb(0xF5, 0xB0, 0x20) : Color.FromRgb(0xE5, 0x48, 0x4D));
            _dot.Opacity = paused || DateTime.Now.Millisecond < 600 ? 1 : 0.35;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            CaptureExclusion.Apply(this, false);
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            var h = new WindowInteropHelper(this).Handle;
            Native.GetWindowRect(h, out var wr);
            int w = wr.Right - wr.Left, ht = wr.Bottom - wr.Top;
            var mon = System.Windows.Forms.Screen.FromRectangle(new System.Drawing.Rectangle(_screen.X, _screen.Y, _screen.Width, _screen.Height)).WorkingArea;
            int x = Math.Clamp(_screen.X + _screen.Width / 2 - w / 2, mon.Left, Math.Max(mon.Left, mon.Right - w));
            int y = _screen.Y + _screen.Height + 10;
            if (y + ht > mon.Bottom) y = _screen.Y - ht - 10;
            if (y < mon.Top) y = mon.Bottom - ht - 12; // full screen: sits inside, but it is excluded from the recording
            Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, w, ht, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
    }
}
