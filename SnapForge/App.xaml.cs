using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SnapForge
{
    public enum CaptureMode { AllInOne = 0, FullScreen = 1, Scrolling = 2, Region = 3 }

    public partial class App : Application
    {
        VideoRecorder _recorder;
        RecordingHud _hud;
        RegionFrame _frame;
        public bool IsRecording => _recorder != null;
        internal RecordingHud Hud => _hud;
        internal bool SuppressDialogs;
        internal string LastRecordingError;
        internal VideoRecorder Recorder => _recorder;
        internal LauncherWindow Launcher => _launcher;
        internal EditorWindow Editor => _editor;

        Mutex _mutex;
        System.Windows.Forms.NotifyIcon _tray;
        HwndSource _hotkeyWindow;
        LauncherWindow _launcher;
        EditorWindow _editor;
        bool _capturing;

        public static new App Current => (App)Application.Current;
        public bool IsExiting { get; private set; }
        public string HotkeyText { get; private set; } = "Print Screen";

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
            {
                Dispatcher.BeginInvoke(new Action(async () => Shutdown(await SelfTest.Run(e.Args[1], e.Args.Length > 2 ? e.Args[2] : null))));
                return;
            }
            _mutex = new Mutex(true, "SnapForge.SingleInstance.v1", out bool created);
            if (!created)
            {
                MessageBox.Show("SnapForge is already running. Look for its icon in the system tray.", "SnapForge");
                Shutdown();
                return;
            }

            DispatcherUnhandledException += (s, a) =>
            {
                MessageBox.Show(a.Exception.Message + "\n\n" + a.Exception.StackTrace, "SnapForge error", MessageBoxButton.OK, MessageBoxImage.Error);
                a.Handled = true;
            };

            Settings.Load();
            ThemeManager.Apply(Settings.Current.Theme);
            StartupManager.RefreshPathIfEnabled();
            SetupTray();
            RegisterHotkeys();
            if (HotkeyFailures.Count > 0)
                _tray.ShowBalloonTip(6000, "SnapForge hotkeys",
                    "Some hotkeys are used by another app: " + string.Join(", ", HotkeyFailures.Select(Hotkeys.Label)) +
                    ". Change them in Preferences > Hotkeys. (Print Screen is often taken by Windows' Snipping Tool: " +
                    "Settings > Accessibility > Keyboard.)", System.Windows.Forms.ToolTipIcon.Info);

            _launcher = new LauncherWindow();
            if (!(e.Args.Length > 0 && e.Args[0] == "--tray")) _launcher.Show();
        }

        void SetupTray()
        {
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = IconFactory.CreateTrayIcon(),
                Text = "SnapForge",
                Visible = true
            };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Capture region / window", null, (s, e) => QueueCapture(CaptureMode.AllInOne, false));
            menu.Items.Add("Capture full screen", null, (s, e) => QueueCapture(CaptureMode.FullScreen, false));
            menu.Items.Add("Scrolling capture", null, (s, e) => QueueCapture(CaptureMode.Scrolling, false));
            menu.Items.Add("Record video / stop recording", null, (s, e) => Dispatcher.BeginInvoke(new Action(async () => await ToggleRecording())));
            var repeat = new System.Windows.Forms.ToolStripMenuItem("Repeat last capture", null, (s, e) => Dispatcher.BeginInvoke(new Action(async () => await RepeatLastCapture())));
            menu.Items.Add(repeat);
            menu.Opening += (s, e) => repeat.Text = $"Repeat last capture ({LastCaptureDescription})";
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Open capture window", null, (s, e) => ShowLauncher());
            menu.Items.Add("Open editor", null, (s, e) => ShowEditor());
            menu.Items.Add("Preferences…", null, (s, e) => ShowPreferences());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Exit SnapForge", null, (s, e) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowLauncher(); };
        }

        /// <summary>Registers the user's hotkeys (from Preferences). Returns which actions failed (taken by another app).</summary>
        public Dictionary<string, bool> RegisterHotkeys()
        {
            if (_hotkeyWindow == null)
            {
                var p = new HwndSourceParameters("SnapForgeHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
                _hotkeyWindow = new HwndSource(p);
                _hotkeyWindow.AddHook(HotkeyHook);
            }
            var h = _hotkeyWindow.Handle;
            for (int i = 1; i <= Hotkeys.All.Length; i++) Native.UnregisterHotKey(h, i);

            var result = new Dictionary<string, bool>();
            for (int i = 0; i < Hotkeys.All.Length; i++)
            {
                var a = Hotkeys.All[i];
                var spec = Hotkeys.Get(a.Id);
                var key = Hotkeys.ParseKey(spec.Key);
                if (key == System.Windows.Input.Key.None) { result[a.Id] = true; continue; }
                uint vk = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
                result[a.Id] = Native.RegisterHotKey(h, i + 1, (uint)spec.Mods | Native.MOD_NOREPEAT, vk);
            }
            HotkeyText = Hotkeys.Label("capture");
            HotkeyFailures = result.Where(kv => !kv.Value).Select(kv => kv.Key).ToList();
            _launcher?.RefreshHotkeyLabels();
            return result;
        }

        public List<string> HotkeyFailures { get; private set; } = new List<string>();

        IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
            handled = true;
            int idx = wParam.ToInt32() - 1;
            if (idx < 0 || idx >= Hotkeys.All.Length) return IntPtr.Zero;
            switch (Hotkeys.All[idx].Id)
            {
                case "record":
                    Dispatcher.BeginInvoke(new Action(async () => await ToggleRecording()));
                    break;
                case "pause":
                    if (_recorder != null) { if (_recorder.IsPaused) _recorder.Resume(); else _recorder.Pause(); }
                    break;
                case "window":
                    if (_launcher.IsVisible && _launcher.WindowState != WindowState.Minimized) _launcher.Hide(); else ShowLauncher();
                    break;
                case "capture":
                    if (!IsRecording) Dispatcher.BeginInvoke(new Action(async () => await CaptureFromSettings()));
                    break;
                case "full":
                    if (!IsRecording) QueueCapture(CaptureMode.FullScreen, false);
                    break;
                case "scroll":
                    if (!IsRecording) QueueCapture(CaptureMode.Scrolling, false);
                    break;
                case "repeat":
                    if (!IsRecording) Dispatcher.BeginInvoke(new Action(async () => await RepeatLastCapture()));
                    break;
            }
            return IntPtr.Zero;
        }

        public void ShowPreferences(int tab = 0)
        {
            var existing = Windows.OfType<PreferencesWindow>().FirstOrDefault();
            if (existing != null) { existing.Activate(); return; }
            var w = new PreferencesWindow(tab);
            if (_launcher != null && _launcher.IsVisible) w.Owner = _launcher;
            w.Show();
            w.Activate();
        }

        void QueueCapture(CaptureMode mode, bool useDelay) =>
            Dispatcher.BeginInvoke(new Action(async () => await StartCapture(mode, useDelay)), DispatcherPriority.Normal);

        /// <summary>What the Capture button / Print Screen does: follows the capture window's selected tab.</summary>
        public Task CaptureFromSettings()
        {
            var s = Settings.Current;
            if (s.LauncherTab == 2) return ToggleRecording();
            if (s.LauncherTab == 1)
                return StartCapture(s.ImageSelection switch { 1 => CaptureMode.FullScreen, 2 => CaptureMode.Scrolling, _ => CaptureMode.Region }, true);
            return StartCapture(CaptureMode.AllInOne, true);
        }

        public async Task StartCapture(CaptureMode mode, bool useDelay)
        {
            if (_capturing) return;
            _capturing = true;
            bool launcherWasVisible = _launcher != null && _launcher.IsVisible;
            bool editorHidden = false;
            try
            {
                _launcher?.Hide();
                editorHidden = HideEditorForCapture();
                await Task.Delay(launcherWasVisible || editorHidden ? 250 : 60);

                int delay = useDelay && Settings.Current.DelayEnabled ? Settings.Current.DelaySeconds : 0;
                if (delay > 0) await Countdown.Run(delay);

                var shot = ScreenCapture.CaptureVirtualScreen(Settings.Current.IncludeCursor);
                BitmapSource result;
                if (mode == CaptureMode.FullScreen)
                {
                    result = shot;
                    RememberCapture(0, ScreenCapture.VirtualScreen);
                }
                else
                {
                    bool scrolling = mode == CaptureMode.Scrolling, allInOne = mode == CaptureMode.AllInOne;
                    var windows = ScreenCapture.EnumerateWindows();
                    string help = scrolling ? "SCROLLING CAPTURE  •  Click the window or drag over the area that scrolls  •  Esc = cancel"
                        : allInOne ? "Click a window or UI element (title bar = whole window, wheel = bigger/smaller) or drag a region  •  Enter = full screen  •  Esc = cancel"
                        : null;
                    var overlay = new CaptureOverlay(shot, windows, help, actionBar: allInOne);
                    overlay.ShowDialog();
                    if (overlay.Result is not Int32Rect r)
                    {
                        if (launcherWasVisible) _launcher.Show();
                        return;
                    }
                    var action = scrolling ? OverlayAction.Scrolling : overlay.Action;
                    var vsr = ScreenCapture.VirtualScreen;
                    var absArea = new Int32Rect(r.X + vsr.X, r.Y + vsr.Y, r.Width, r.Height);
                    RememberCapture(action == OverlayAction.Video ? 2 : action == OverlayAction.Scrolling ? 1 : 0, absArea);
                    if (action == OverlayAction.Video)
                    {
                        await StartRecording(absArea, Settings.Current.VideoCountdown);
                        return;
                    }
                    if (action == OverlayAction.Scrolling)
                    {
                        await Task.Delay(150); // let the overlay disappear
                        var sr = await ScrollingCapture.Run(r);
                        result = sr.Image;
                        _tray?.ShowBalloonTip(3000, "Scrolling capture",
                            $"{sr.EndReason}. {sr.Frames} frame(s), {result.PixelWidth} × {result.PixelHeight} px.",
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                    else
                    {
                        result = ScreenCapture.Crop(shot, r);
                    }
                }
                HandleCapture(result);
            }
            finally
            {
                _capturing = false;
                if (!IsRecording) RestoreEditor(editorHidden);
                else _editorHiddenForRecording = editorHidden;
            }
        }

        bool _editorHiddenForRecording;

        // ------------------------------------------------------------------ repeat last capture (#3)
        /// <summary>Remembers the area and kind (0 image, 1 scrolling, 2 video) for "Repeat last capture".</summary>
        static void RememberCapture(int kind, Int32Rect abs)
        {
            var s = Settings.Current;
            s.LastCaptureKind = kind;
            s.LastCaptureX = abs.X; s.LastCaptureY = abs.Y;
            s.LastCaptureWidth = abs.Width; s.LastCaptureHeight = abs.Height;
            Settings.Save();
        }

        public static Int32Rect LastCaptureArea =>
            new Int32Rect(Settings.Current.LastCaptureX, Settings.Current.LastCaptureY, Settings.Current.LastCaptureWidth, Settings.Current.LastCaptureHeight);

        /// <summary>True when the remembered area still lies entirely on the current screens.</summary>
        public static bool CanRepeat(Int32Rect abs)
        {
            if (Settings.Current.LastCaptureKind < 0 || abs.Width < 2 || abs.Height < 2) return false;
            var vs = ScreenCapture.VirtualScreen;
            if (abs.X < vs.X || abs.Y < vs.Y || abs.X + abs.Width > vs.X + vs.Width || abs.Y + abs.Height > vs.Y + vs.Height) return false;
            // Both corners must be on a real monitor (the virtual screen can have gaps between monitors).
            return System.Windows.Forms.Screen.AllScreens.Any(m => m.Bounds.Contains(abs.X, abs.Y)) &&
                   System.Windows.Forms.Screen.AllScreens.Any(m => m.Bounds.Contains(abs.X + abs.Width - 1, abs.Y + abs.Height - 1));
        }

        public static string LastCaptureDescription
        {
            get
            {
                var s = Settings.Current;
                if (s.LastCaptureKind < 0) return "nothing yet";
                string kind = s.LastCaptureKind switch { 1 => "Scrolling", 2 => "Video", _ => "Image" };
                return $"{kind} {s.LastCaptureWidth} × {s.LastCaptureHeight}";
            }
        }

        /// <summary>Captures the same area as last time without the selection overlay; falls back to a normal capture.</summary>
        public async Task RepeatLastCapture()
        {
            var s = Settings.Current;
            var abs = LastCaptureArea;
            if (!CanRepeat(abs))
            {
                _tray?.ShowBalloonTip(2500, "Repeat last capture",
                    s.LastCaptureKind < 0 ? "No previous capture yet, so choose an area." : "The last capture area is no longer on screen, so choose an area.",
                    System.Windows.Forms.ToolTipIcon.Info);
                await CaptureFromSettings();
                return;
            }
            if (s.LastCaptureKind == 2)
            {
                if (_recorder == null && !_capturing) await StartRecording(abs, s.VideoCountdown);
                return;
            }
            if (_capturing) return;
            _capturing = true;
            bool launcherWasVisible = _launcher != null && _launcher.IsVisible;
            bool editorHidden = false;
            try
            {
                _launcher?.Hide();
                editorHidden = HideEditorForCapture();
                await Task.Delay(launcherWasVisible || editorHidden ? 250 : 60);
                var vs = ScreenCapture.VirtualScreen;
                var rel = new Int32Rect(abs.X - vs.X, abs.Y - vs.Y, abs.Width, abs.Height);
                BitmapSource result;
                if (s.LastCaptureKind == 1)
                {
                    var sr = await ScrollingCapture.Run(rel);
                    result = sr.Image;
                }
                else
                {
                    result = ScreenCapture.Crop(ScreenCapture.CaptureVirtualScreen(s.IncludeCursor), rel);
                }
                HandleCapture(result);
            }
            finally
            {
                _capturing = false;
                if (!IsRecording) RestoreEditor(editorHidden);
            }
        }

        /// <summary>Preferences > Capture > "Hide SnapForge during capture".</summary>
        bool HideEditorForCapture()
        {
            if (!Settings.Current.HideDuringCapture || _editor == null || !_editor.IsVisible || _editor.WindowState == WindowState.Minimized) return false;
            _editor.Hide();
            return true;
        }

        void RestoreEditor(bool hidden)
        {
            if (hidden && _editor != null && !_editor.IsVisible) _editor.Show();
        }

        // ------------------------------------------------------------------ video recording
        public async Task ToggleRecording()
        {
            if (_recorder != null) { await StopRecording(false); return; }
            if (_capturing) return;
            _capturing = true;
            bool launcherWasVisible = _launcher != null && _launcher.IsVisible;
            bool editorHidden = false;
            try
            {
                _launcher?.Hide();
                editorHidden = HideEditorForCapture();
                await Task.Delay(launcherWasVisible || editorHidden ? 250 : 60);
                Int32Rect area;
                if (Settings.Current.VideoSelection == 1)
                {
                    var b = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds;
                    area = new Int32Rect(b.X, b.Y, b.Width, b.Height);
                }
                else
                {
                    var shot = ScreenCapture.CaptureVirtualScreen(false);
                    var overlay = new CaptureOverlay(shot, ScreenCapture.EnumerateWindows(),
                        "RECORD VIDEO  •  Click a window or drag a region  •  Enter = full screen  •  Esc = cancel");
                    overlay.ShowDialog();
                    if (overlay.Result is not Int32Rect r)
                    {
                        if (launcherWasVisible) _launcher.Show();
                        return;
                    }
                    var vs = ScreenCapture.VirtualScreen;
                    area = new Int32Rect(r.X + vs.X, r.Y + vs.Y, r.Width, r.Height);
                }
                RememberCapture(2, area);
                await StartRecording(area, Settings.Current.VideoCountdown);
            }
            finally
            {
                _capturing = false;
                if (!IsRecording) RestoreEditor(editorHidden);
                else _editorHiddenForRecording = editorHidden;
            }
        }

        /// <param name="area">Absolute physical screen rectangle.</param>
        public async Task StartRecording(Int32Rect area, bool countdown = true)
        {
            var s = Settings.Current;
            bool full = area.Width >= ScreenCapture.VirtualScreen.Width && area.Height >= ScreenCapture.VirtualScreen.Height;
            if (!full) { _frame = new RegionFrame(area); _frame.Show(); }
            if (countdown) await Countdown.Run(3);

            VideoRecorder.HardwareEncoding = s.HardwareEncoding;
            VideoRecorder.MaxOutputWidth = s.VideoScale1080 ? 1920 : 3840;
            VideoRecorder.MaxOutputHeight = s.VideoScale1080 ? 1080 : 2160;
            var rec = new VideoRecorder(area, Library.NewVideoPath(), s.VideoFps, s.RecordMic, s.RecordSystemAudio, s.VideoCursor);
            try
            {
                await rec.StartAsync();
            }
            catch (Exception ex)
            {
                _frame?.Close(); _frame = null;
                try { System.IO.File.Delete(rec.Path); } catch { }
                MessageBox.Show("Couldn't start recording:\n" + ex.Message, "SnapForge", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _recorder = rec;
            _hud = new RecordingHud(rec, area, Hotkeys.Label("record"));
            _hud.StopClicked += () => _ = StopRecording(false);
            _hud.DiscardClicked += () => _ = StopRecording(true);
            _hud.Show();
            if (rec.Warning != null)
                _tray?.ShowBalloonTip(4000, "Recording without some audio", rec.Warning, System.Windows.Forms.ToolTipIcon.Warning);
        }

        public async Task<string> StopRecording(bool discard, bool openEditor = true)
        {
            var rec = _recorder;
            if (rec == null) return null;
            ScheduleCleanup(8000); // recording buffers and encoder objects
            _recorder = null;
            _hud?.Close(); _hud = null;
            _frame?.Close(); _frame = null;
            try
            {
                await rec.StopAsync();
            }
            catch (Exception ex)
            {
                LastRecordingError = ex.ToString();
                if (!SuppressDialogs)
                    MessageBox.Show("The recording couldn't be finished:\n" + ex.Message, "SnapForge", MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
            bool hadHidden = _editorHiddenForRecording;
            _editorHiddenForRecording = false;
            if (discard)
            {
                try { System.IO.File.Delete(rec.Path); } catch { }
                RestoreEditor(hadHidden);
                return null;
            }
            var first = rec.FirstFrameImage();
            if (first != null) Library.SaveVideoThumbnail(rec.Path, first);
            if (openEditor && Settings.Current.OpenInEditor) ShowEditor(rec.Path);
            else
            {
                RestoreEditor(hadHidden);
                if (openEditor)
                {
                    _tray?.ShowBalloonTip(2500, "SnapForge", "Recording saved to your library.", System.Windows.Forms.ToolTipIcon.Info);
                    _editor?.RefreshTray();
                }
            }
            return rec.Path;
        }

        static BitmapSource ApplyEffect(BitmapSource img, int effect)
        {
            if (effect == 0) return img;
            var c = new AnnotationCanvas();
            c.Load(img, null);
            if (effect == 1 || effect == 3) c.AddBorder(System.Windows.Media.Color.FromRgb(0x33, 0x33, 0x33), 2);
            if (effect == 2 || effect == 3) c.AddShadow();
            return c.Image;
        }

        void ShareCapture(BitmapSource img, int share)
        {
            if (share == 0) return;
            try
            {
                var folder = Environment.GetFolderPath(share == 1 ? Environment.SpecialFolder.DesktopDirectory : Environment.SpecialFolder.MyPictures);
                var file = System.IO.Path.Combine(folder, $"Capture {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
                Library.Export(img, file);
            }
            catch (Exception ex)
            {
                _tray?.ShowBalloonTip(3000, "SnapForge", "Couldn't save the PNG: " + ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
            }
        }

        internal void HandleCaptureForTest(BitmapSource img) => HandleCapture(img);

        // ------------------------------------------------------------------ idle memory cleanup
        DispatcherTimer _cleanupTimer;
        public int CleanupCount { get; private set; }

        /// <summary>
        /// Runs a full memory cleanup a few seconds after activity ends (capture, recording, editor closed).
        /// When no SnapForge window is open it also returns unused memory to Windows.
        /// </summary>
        public void ScheduleCleanup(int delayMs = 6000)
        {
            if (_cleanupTimer == null)
            {
                _cleanupTimer = new DispatcherTimer(DispatcherPriority.Background);
                _cleanupTimer.Tick += (s, e) =>
                {
                    _cleanupTimer.Stop();
                    if (_capturing || _recorder != null) { ScheduleCleanup(); return; } // still busy: try again later
                    bool windowsOpen = Windows.OfType<Window>().Any(w => w.IsVisible);
                    MemoryCleanup.Collect(trimWorkingSet: !windowsOpen);
                    CleanupCount++;
                };
            }
            _cleanupTimer.Stop();
            _cleanupTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
            _cleanupTimer.Start();
        }

        void HandleCapture(BitmapSource img)
        {
            ScheduleCleanup();
            img = ApplyEffect(img, Settings.Current.Effect);
            ShareCapture(img, Settings.Current.Share);
            bool copied = Settings.Current.CopyToClipboard && ClipboardHelper.SetImage(img);
            string path = Library.CreateNew(img);
            if (Settings.Current.OpenInEditor)
            {
                ShowEditor(path);
            }
            else
            {
                _tray?.ShowBalloonTip(2500, "SnapForge",
                    copied ? "Capture copied to the clipboard and saved to your library." : "Capture saved to your library.",
                    System.Windows.Forms.ToolTipIcon.Info);
                _editor?.RefreshTray();
            }
        }

        public void ShowEditor(string path = null)
        {
            if (_editor == null)
            {
                _editor = new EditorWindow();
                _editor.Closed += (s, e) => _editor = null;
            }
            _editor.Show();
            if (_editor.WindowState == WindowState.Minimized) _editor.WindowState = WindowState.Normal;
            _editor.Activate();
            if (path != null) _editor.OpenDocument(path);
        }

        internal void MarkExiting() => IsExiting = true;

        public void ShowLauncher()
        {
            _launcher.Show();
            if (_launcher.WindowState == WindowState.Minimized) _launcher.WindowState = WindowState.Normal;
            _launcher.Activate();
        }

        public void ExitApp()
        {
            if (_recorder != null)
            {
                Dispatcher.BeginInvoke(new Action(async () => { await StopRecording(false, false); ExitApp(); }));
                return;
            }
            IsExiting = true;
            try { _editor?.SaveIfDirty(); } catch { }
            if (_hotkeyWindow != null)
            {
                for (int i = 1; i <= Hotkeys.All.Length; i++) Native.UnregisterHotKey(_hotkeyWindow.Handle, i);
                _hotkeyWindow.Dispose();
            }
            _tray.Visible = false;
            _tray.Dispose();
            Shutdown();
        }
    }
}
