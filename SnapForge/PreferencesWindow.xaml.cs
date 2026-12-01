using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SnapForge
{
    public partial class PreferencesWindow : Window
    {
        sealed class HotkeyRow
        {
            public Hotkeys.HotkeyAction Action;
            public CheckBox Ctrl, Shift, Alt, Win;
            public ComboBox Key;
            public TextBlock Status;

            public HotkeySpec Spec => new HotkeySpec
            {
                Mods = (Ctrl.IsChecked == true ? Hotkeys.Ctrl : 0) | (Shift.IsChecked == true ? Hotkeys.Shift : 0) |
                       (Alt.IsChecked == true ? Hotkeys.Alt : 0) | (Win.IsChecked == true ? Hotkeys.Win : 0),
                Key = (Key.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "None"
            };

            public void Load(HotkeySpec s)
            {
                Ctrl.IsChecked = (s.Mods & Hotkeys.Ctrl) != 0;
                Shift.IsChecked = (s.Mods & Hotkeys.Shift) != 0;
                Alt.IsChecked = (s.Mods & Hotkeys.Alt) != 0;
                Win.IsChecked = (s.Mods & Hotkeys.Win) != 0;
                var k = Hotkeys.ParseKey(s.Key);
                Key.SelectedItem = Key.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (Key)i.Tag == k) ?? Key.Items[0];
            }
        }

        readonly List<HotkeyRow> _rows = new List<HotkeyRow>();

        public PreferencesWindow(int tab = 0)
        {
            InitializeComponent();
            Icon = IconFactory.WindowIcon;
            BuildHotkeyRows();
            LoadFromSettings();
            (tab == 1 ? TabCapture : tab == 2 ? TabEditor : tab == 3 ? TabHotkeys : TabGeneral).IsChecked = true;
        }

        void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (GeneralPage == null) return;
            GeneralPage.Visibility = TabGeneral.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            CapturePage.Visibility = TabCapture.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            HotkeysPage.Visibility = TabHotkeys.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            EditorPage.Visibility = TabEditor.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        void LoadFromSettings()
        {
            var s = Settings.Current;
            try { StartupCheck.IsChecked = StartupManager.IsEnabled; } catch { StartupCheck.IsChecked = false; }
            ThemeBox.SelectedIndex = Math.Clamp(s.Theme, 0, 2);
            LibraryBox.Text = s.LibraryFolder;
            HideCheck.IsChecked = s.HideDuringCapture;
            SmartCheck.IsChecked = s.SmartSelect;
            MagnifierCheck.IsChecked = s.ShowMagnifier;
            CrosshairCheck.IsChecked = s.ShowCrosshair;
            CountdownCheck.IsChecked = s.VideoCountdown;
            ScaleCheck.IsChecked = s.VideoScale1080;
            HardwareCheck.IsChecked = s.HardwareEncoding;
            QualityBox.SelectedIndex = s.VideoFps <= 15 ? 0 : s.VideoFps >= 60 ? 2 : 1;
            foreach (var r in _rows) r.Load(Hotkeys.Get(r.Action.Id));

            // Editor
            FormatBox.SelectedItem = FormatBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.DefaultSaveFormat) ?? FormatBox.Items[0];
            JpegSlider.Value = Math.Clamp(s.JpegQuality, 40, 100);
            JpegValue.Text = $"{JpegSlider.Value:0}";
            (s.SaveFolderMode == 1 ? FixedFolderRadio : RememberFolderRadio).IsChecked = true;
            SaveFolderBox.Text = string.IsNullOrEmpty(s.SaveFolder) ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) : s.SaveFolder;
            ZoomBox.SelectedIndex = s.DefaultZoom == 1 ? 1 : 0;
            FontBox.Items.Clear();
            foreach (var f in new[] { "Segoe UI", "Arial", "Calibri", "Verdana", "Tahoma", "Georgia", "Times New Roman", "Consolas", "Comic Sans MS", "Impact" })
                FontBox.Items.Add(new ComboBoxItem { Content = f, Tag = f, FontFamily = new FontFamily(f) });
            FontBox.SelectedItem = FontBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.DefaultFont) ?? FontBox.Items[0];
            TrayCheck.IsChecked = s.ShowTray;
            ConfirmDeleteCheck.IsChecked = s.ConfirmDelete;
            ShowHotkeyStatus(App.Current.HotkeyFailures);
        }

        void BuildHotkeyRows()
        {
            foreach (var a in Hotkeys.All)
            {
                var group = new Border
                {
                    Background = (Brush)FindResource("Panel"), BorderBrush = (Brush)FindResource("Line"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 8, 14, 10), Margin = new Thickness(0, 0, 0, 10)
                };
                group.SetResourceReference(Border.BackgroundProperty, "Panel");
                group.SetResourceReference(Border.BorderBrushProperty, "Line");
                var stack = new StackPanel();
                var title = new DockPanel();
                var status = new TextBlock { Foreground = Brushes.IndianRed, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(status, Dock.Right);
                title.Children.Add(status);
                title.Children.Add(new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold });
                stack.Children.Add(title);

                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                CheckBox Mod(string label)
                {
                    var c = new CheckBox { Content = label, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
                    line.Children.Add(c);
                    return c;
                }
                var row = new HotkeyRow { Action = a, Status = status };
                row.Ctrl = Mod("Ctrl");
                row.Shift = Mod("Shift");
                row.Alt = Mod("Alt");
                row.Win = Mod("Win");
                line.Children.Add(new TextBlock { Text = "+", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("FgDim") });
                row.Key = new ComboBox { Width = 150, Style = (Style)FindResource("DarkCombo") };
                foreach (var k in Hotkeys.Choices) row.Key.Items.Add(new ComboBoxItem { Content = Hotkeys.KeyName(k), Tag = k });
                line.Children.Add(row.Key);
                stack.Children.Add(line);
                group.Child = stack;
                HotkeyRows.Children.Add(group);
                _rows.Add(row);
            }
        }

        void ShowHotkeyStatus(IEnumerable<string> failed)
        {
            var set = new HashSet<string>(failed ?? Enumerable.Empty<string>());
            foreach (var r in _rows) r.Status.Text = set.Contains(r.Action.Id) ? "In use by another app — pick another" : "";
        }

        /// <summary>Saves everything. Returns false if some hotkeys could not be registered.</summary>
        bool Apply()
        {
            var s = Settings.Current;

            // Hotkeys: refuse duplicates before touching the registrations.
            var specs = _rows.ToDictionary(r => r.Action.Id, r => r.Spec);
            var dupes = specs.Where(kv => Hotkeys.ParseKey(kv.Value.Key) != Key.None)
                             .GroupBy(kv => Hotkeys.Label(kv.Value)).Where(g => g.Count() > 1).ToList();
            if (dupes.Count > 0)
            {
                TabHotkeys.IsChecked = true;
                foreach (var r in _rows) r.Status.Text = dupes.Any(g => g.Any(kv => kv.Key == r.Action.Id)) ? "Same keys as another action" : "";
                StatusText.Text = "Two actions use the same hotkey.";
                return false;
            }

            try { StartupManager.Set(StartupCheck.IsChecked == true); }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't change the startup setting:\n" + ex.Message, "SnapForge"); }

            if (ThemeBox.SelectedIndex != s.Theme || ThemeBox.SelectedIndex == ThemeManager.System)
            {
                s.Theme = Math.Max(0, ThemeBox.SelectedIndex);
                ThemeManager.Apply(s.Theme);
            }

            bool folderChanged = !string.Equals(s.LibraryFolder, LibraryBox.Text.Trim(), StringComparison.OrdinalIgnoreCase);
            if (folderChanged)
            {
                try { System.IO.Directory.CreateDirectory(LibraryBox.Text.Trim()); s.LibraryFolder = LibraryBox.Text.Trim(); }
                catch (Exception ex) { MessageBox.Show(this, "That library folder can't be used:\n" + ex.Message, "SnapForge"); folderChanged = false; }
            }

            s.HideDuringCapture = HideCheck.IsChecked == true;
            s.SmartSelect = SmartCheck.IsChecked == true;
            s.ShowMagnifier = MagnifierCheck.IsChecked == true;
            s.ShowCrosshair = CrosshairCheck.IsChecked == true;
            s.VideoCountdown = CountdownCheck.IsChecked == true;
            s.VideoScale1080 = ScaleCheck.IsChecked == true;
            s.HardwareEncoding = HardwareCheck.IsChecked == true;
            s.VideoFps = QualityBox.SelectedIndex switch { 0 => 15, 2 => 60, _ => 30 };
            s.Hotkeys = specs;
            s.DefaultSaveFormat = (FormatBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "png";
            s.JpegQuality = (int)JpegSlider.Value;
            s.SaveFolderMode = FixedFolderRadio.IsChecked == true ? 1 : 0;
            s.SaveFolder = SaveFolderBox.Text.Trim();
            s.DefaultZoom = ZoomBox.SelectedIndex == 1 ? 1 : 0;
            s.DefaultFont = (FontBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Segoe UI";
            s.ShowTray = TrayCheck.IsChecked == true;
            s.ConfirmDelete = ConfirmDeleteCheck.IsChecked == true;
            Settings.Save();

            var result = App.Current.RegisterHotkeys();
            var failed = result.Where(kv => !kv.Value).Select(kv => kv.Key).ToList();
            ShowHotkeyStatus(failed);
            App.Current.Launcher?.LoadFromSettings();
            if (folderChanged) App.Current.Editor?.RefreshTray();
            App.Current.Editor?.ApplyPreferences();

            if (failed.Count > 0)
            {
                TabHotkeys.IsChecked = true;
                StatusText.Text = "Some hotkeys are taken by another app.";
                return false;
            }
            StatusText.Text = "Saved.";
            return true;
        }

        void Ok_Click(object sender, RoutedEventArgs e) { if (Apply()) Close(); }
        void Apply_Click(object sender, RoutedEventArgs e) => Apply();
        void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        void RestoreDefaults_Click(object sender, RoutedEventArgs e)
        {
            foreach (var r in _rows) r.Load(Hotkeys.Default(r.Action.Id));
            ShowHotkeyStatus(null);
        }

        void BrowseLibrary_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the SnapForge library folder", InitialDirectory = LibraryBox.Text };
            if (dlg.ShowDialog(this) == true) LibraryBox.Text = dlg.FolderName;
        }

        void JpegSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (JpegValue != null) JpegValue.Text = $"{e.NewValue:0}";
        }

        void BrowseSaveFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where Save As starts", InitialDirectory = SaveFolderBox.Text };
            if (dlg.ShowDialog(this) == true) { SaveFolderBox.Text = dlg.FolderName; FixedFolderRadio.IsChecked = true; }
        }

        void OpenLibrary_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{LibraryBox.Text}\"") { UseShellExecute = true }); } catch { }
        }
    }
}
