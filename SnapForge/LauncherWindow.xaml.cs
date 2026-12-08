using System.ComponentModel;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace SnapForge
{
    public partial class LauncherWindow : Window
    {
        bool _loading = true;

        public LauncherWindow()
        {
            InitializeComponent();
            Icon = IconFactory.WindowIcon;
            TitleIcon.Source = IconFactory.WindowIcon;

            LoadFromSettings();
            _loading = false;

            var st = Settings.Current;
            if (st.LauncherWidth >= MinWidth && st.LauncherHeight >= MinHeight) { Width = st.LauncherWidth; Height = st.LauncherHeight; }
            SizeChanged += (o, e) =>
            {
                if (!IsLoaded) return;
                Settings.Current.LauncherWidth = ActualWidth;
                Settings.Current.LauncherHeight = ActualHeight;
            };
            IsVisibleChanged += (o, e) =>
            {
                if (IsVisible) return;
                Settings.Save();
                App.Current?.ScheduleCleanup(); // back to the tray: give memory back once things settle
            };

            Loaded += (o, e) =>
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - ActualWidth - 24;
                Top = wa.Bottom - ActualHeight - 24;
            };
        }

        /// <summary>Pushes current settings into the controls (also after Preferences changes them).</summary>
        public void LoadFromSettings()
        {
            bool was = _loading;
            _loading = true;
            var s = Settings.Current;
            EffectBox.SelectedIndex = s.Effect;
            ShareBox.SelectedIndex = s.Share;
            EditorCheck.IsChecked = VideoEditorCheck.IsChecked = s.OpenInEditor;
            CopyCheck.IsChecked = s.CopyToClipboard;
            CursorCheck.IsChecked = s.IncludeCursor;
            DelayCheck.IsChecked = s.DelayEnabled;
            DelayBox.SelectedIndex = s.DelaySeconds switch { 5 => 1, 10 => 2, _ => 0 };
            VideoSelectionBox.SelectedIndex = s.VideoSelection;
            MicCheck.IsChecked = s.RecordMic;
            SysAudioCheck.IsChecked = s.RecordSystemAudio;
            VideoCursorCheck.IsChecked = s.VideoCursor;
            CountdownCheck.IsChecked = s.VideoCountdown;
            (s.LauncherTab switch { 1 => TabImage, 2 => TabVideo, _ => TabAll }).IsChecked = true;
            ApplyTab(s.LauncherTab);
            RefreshHotkeyLabels();
            _loading = was;
        }

        public void RefreshHotkeyLabels()
        {
            MenuAllItem.InputGestureText = Hotkeys.Label("capture");
            MenuFullItem.InputGestureText = Hotkeys.Label("full");
            MenuScrollItem.InputGestureText = Hotkeys.Label("scroll");
            MenuRecordItem.InputGestureText = Hotkeys.Label("record");
            MenuRepeatItem.InputGestureText = Hotkeys.Label("repeat");
            HotkeyText.Text = CurrentTab == 2 ? Hotkeys.Label("record") : Hotkeys.Label("capture");
            VideoHint.Text = $"Press {Hotkeys.Label("record")} again (or Stop) to finish. Recordings open in the editor for trimming and GIF export.";
        }

        int CurrentTab => TabVideo.IsChecked == true ? 2 : TabImage.IsChecked == true ? 1 : 0;

        void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            Settings.Current.LauncherTab = CurrentTab;
            Settings.Save();
            ApplyTab(CurrentTab);
        }

        void ApplyTab(int tab)
        {
            bool wasLoading = _loading;
            _loading = true;
            ImageOptions.Visibility = tab == 2 ? Visibility.Collapsed : Visibility.Visible;
            VideoOptions.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;

            SelectionBox.Items.Clear();
            if (tab == 0)
            {
                SelectionBox.Items.Add(new ComboBoxItem { Content = "Region, window or scrolling" });
                SelectionBox.SelectedIndex = 0;
                SelectionBox.IsEnabled = false;
                SelectionBox.ToolTip = "Select an area, then choose Image, Video or Scrolling from the toolbar";
            }
            else
            {
                SelectionBox.Items.Add(new ComboBoxItem { Content = "Region or window" });
                SelectionBox.Items.Add(new ComboBoxItem { Content = "Full screen" });
                SelectionBox.Items.Add(new ComboBoxItem { Content = "Scrolling window" });
                SelectionBox.SelectedIndex = Settings.Current.ImageSelection;
                SelectionBox.IsEnabled = true;
                SelectionBox.ToolTip = null;
            }

            CaptureText.Text = tab == 2 ? "Record" : "Capture";
            HotkeyText.Text = tab == 2 ? Hotkeys.Label("record") : Hotkeys.Label("capture");
            _loading = wasLoading;
        }

        void Option_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var s = Settings.Current;
            if (CurrentTab == 1 && SelectionBox.SelectedIndex >= 0) s.ImageSelection = SelectionBox.SelectedIndex;
            s.Effect = System.Math.Max(0, EffectBox.SelectedIndex);
            s.Share = System.Math.Max(0, ShareBox.SelectedIndex);
            // The two "Preview in Editor" switches mirror one setting.
            if (ReferenceEquals(sender, VideoEditorCheck)) EditorCheck.IsChecked = VideoEditorCheck.IsChecked;
            else if (ReferenceEquals(sender, EditorCheck)) VideoEditorCheck.IsChecked = EditorCheck.IsChecked;
            s.OpenInEditor = EditorCheck.IsChecked == true;
            s.CopyToClipboard = CopyCheck.IsChecked == true;
            s.IncludeCursor = CursorCheck.IsChecked == true;
            s.DelayEnabled = DelayCheck.IsChecked == true;
            s.DelaySeconds = DelayBox.SelectedIndex switch { 1 => 5, 2 => 10, _ => 3 };
            s.VideoSelection = System.Math.Max(0, VideoSelectionBox.SelectedIndex);
            s.RecordMic = MicCheck.IsChecked == true;
            s.RecordSystemAudio = SysAudioCheck.IsChecked == true;
            s.VideoCursor = VideoCursorCheck.IsChecked == true;
            s.VideoCountdown = CountdownCheck.IsChecked == true;
            Settings.Save();
        }

        async void Capture_Click(object sender, RoutedEventArgs e) => await App.Current.CaptureFromSettings();
        async void Record_Click(object sender, RoutedEventArgs e) => await App.Current.ToggleRecording();
        async void MenuAll_Click(object sender, RoutedEventArgs e) => await App.Current.StartCapture(CaptureMode.AllInOne, true);
        async void MenuFull_Click(object sender, RoutedEventArgs e) => await App.Current.StartCapture(CaptureMode.FullScreen, true);
        async void MenuScroll_Click(object sender, RoutedEventArgs e) => await App.Current.StartCapture(CaptureMode.Scrolling, true);
        async void MenuRepeat_Click(object sender, RoutedEventArgs e) => await App.Current.RepeatLastCapture();

        void Editor_Click(object sender, RoutedEventArgs e) => App.Current.ShowEditor();
        void Preferences_Click(object sender, RoutedEventArgs e) => App.Current.ShowPreferences();

        void Folder_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Library.Folder}\"") { UseShellExecute = true });

        void Close_Click(object sender, RoutedEventArgs e) => Hide();
        void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Exit_Click(object sender, RoutedEventArgs e) => App.Current.ExitApp();
        void Topmost_Click(object sender, RoutedEventArgs e) => Topmost = TopmostItem.IsChecked;

        void Shortcuts_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
            string.Join("\n", Hotkeys.All.Select(a => $"{Hotkeys.Label(a.Id)}\t{a.Name}")) + "\n(Change these in File > Preferences > Hotkeys)\n\n" +
            "In the selection overlay:\n" +
            "Enter\tFull screen (or Image after selecting)\n" +
            "I / V / S\tImage / Video / Scrolling (All-in-One)\n" +
            "Esc\tCancel",
            "Keyboard shortcuts");

        void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
            $"SnapForge {typeof(App).Assembly.GetName().Version?.ToString(3)}\nScreen capture, annotation and recording for Windows.", "About SnapForge");

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!App.Current.IsExiting)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnClosing(e);
        }
    }
}
