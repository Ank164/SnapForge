using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace SnapForge
{
    public partial class EditorWindow : Window
    {
        sealed record ToolDef(Tool Tool, string Name, Key Key, string Geometry, bool Filled = false, string Glyph = null);

        static readonly ToolDef[] ToolDefs =
        {
            new(Tool.Select, "Select", Key.V, "M5,2 L5,17 L9,13 L12,19 L14,18 L11,12 L16,12 Z", true),
            new(Tool.Arrow, "Arrow", Key.A, "M3,17 L16,4 M9,4 L16,4 L16,11"),
            new(Tool.Line, "Line", Key.L, "M3,17 L17,3"),
            new(Tool.Rectangle, "Rectangle", Key.R, "M3,5 L17,5 L17,15 L3,15 Z"),
            new(Tool.Ellipse, "Ellipse", Key.E, "M2,10 A8,6 0 1 0 18,10 A8,6 0 1 0 2,10 Z"),
            new(Tool.Highlight, "Highlight", Key.H, "M3,7 L17,7 L17,13 L3,13 Z", true),
            new(Tool.Pen, "Pen", Key.P, "M2,14 C5,4 8,18 11,9 C13,4 15,6 18,5"),
            new(Tool.Text, "Text", Key.T, null, false, "T"),
            new(Tool.Callout, "Callout", Key.C, "M3,3 L17,3 L17,12 L9,12 L5,17 L6,12 L3,12 Z"),
            new(Tool.Step, "Step", Key.N, null, false, "1"),
            new(Tool.Blur, "Blur", Key.B, "M3,3 h4 v4 h-4 Z M11,3 h4 v4 h-4 Z M7,7 h4 v4 h-4 Z M15,7 h2 v4 h-2 Z M3,11 h4 v4 h-4 Z M11,11 h4 v4 h-4 Z", true),
            new(Tool.Spotlight, "Spotlight", Key.O, "M2,3 L18,3 L18,17 L2,17 Z M6,7 L14,7 L14,13 L6,13 Z"),
            new(Tool.Stamp, "Stamp", Key.K, "M10,1.5 L12.6,7.2 L18.6,7.7 L14,11.7 L15.4,17.7 L10,14.5 L4.6,17.7 L6,11.7 L1.4,7.7 L7.4,7.2 Z"),
            new(Tool.Crop, "Crop", Key.X, "M6,2 L6,14 L18,14 M2,6 L14,6 L14,18"),
        };

        static readonly string[] Palette =
        {
            "#FFE53935", "#FFFB8C00", "#FFFDD835", "#FF43A047", "#FF00ACC1",
            "#FF1E88E5", "#FF8E24AA", "#FFEC407A", "#FF000000", "#FF616161", "#FFFFFFFF"
        };

        readonly ObservableCollection<LibraryItem> _items = new ObservableCollection<LibraryItem>();
        readonly Dictionary<Tool, RadioButton> _toolButtons = new Dictionary<Tool, RadioButton>();
        readonly DispatcherTimer _saveTimer;
        string _path;
        bool _dirty, _suppressTray, _updatingProps, _ready;
        double _zoom = 1.0, _dpiScale = 1.0;
        string _lastColor = "#FFE53935";

        TextBox _editBox;
        Annotation _editing;

        public EditorWindow()
        {
            InitializeComponent();
            Icon = IconFactory.WindowIcon;
            TrayList.ItemsSource = _items;
            BuildToolRail();
            BuildSwatches();

            Board.SelectionChanged += (s, e) => { RefreshProps(); UpdateStatus(); };
            Board.DocumentChanged += OnDocumentChanged;
            Board.TextEditRequested += BeginTextEdit;

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _saveTimer.Tick += (s, e) =>
            {
                if (_editBox != null) return; // wait until text editing ends
                _saveTimer.Stop();
                SaveIfDirty();
            };

            Loaded += (s, e) =>
            {
                _dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                RefreshTray();
                ApplyZoom();
            };
            DpiChanged += (s, e) => { _dpiScale = e.NewDpi.DpiScaleX; ApplyZoom(); };
            PreviewKeyDown += OnPreviewKeyDown;
            Scroller.PreviewMouseWheel += OnWheel;
            Drop += OnDrop;
            Closing += (s, e) => { CommitTextEdit(); SaveIfDirty(); CloseVideo(); };
            Closed += (s, e) => App.Current?.ScheduleCleanup(); // the editor holds large images and undo history

            _ready = true;
            ApplyPreferences();
            SetTool(Tool.Arrow);
            UpdateEmptyState();
        }

        /// <summary>Applies Preferences > Editor (called at start-up and whenever Preferences are saved).</summary>
        public void ApplyPreferences()
        {
            var s = Settings.Current;
            TrayBar.Visibility = s.ShowTray ? Visibility.Visible : Visibility.Collapsed;
            if (Board.TemplateFor(Tool.Text) is TextAnnotation t) t.FontName = s.DefaultFont;
            if (Board.TemplateFor(Tool.Callout) is CalloutAnnotation c) c.FontName = s.DefaultFont;
        }

        // ================================================================== tool rail & swatches
        void BuildToolRail()
        {
            foreach (var t in ToolDefs)
            {
                var rb = new RadioButton
                {
                    Style = (Style)FindResource("ToolButton"),
                    GroupName = "tools",
                    ToolTip = $"{t.Name}  ({t.Key})",
                    Content = MakeIcon(t)
                };
                var tool = t.Tool;
                rb.Checked += (s, e) => { if (_ready) SetTool(tool); };
                ToolRail.Children.Add(rb);
                _toolButtons[t.Tool] = rb;
                if (t.Tool == Tool.Select || t.Tool == Tool.Stamp)
                    ToolRail.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new Thickness(6, 2, 6, 6) });
            }
        }

        UIElement MakeIcon(ToolDef t)
        {
            if (t.Tool == Tool.Step)
            {
                var g = new Grid { Width = 20, Height = 20 };
                var ell = new System.Windows.Shapes.Ellipse { StrokeThickness = 1.8 };
                ell.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg");
                g.Children.Add(ell);
                var num = new TextBlock { Text = "1", FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                g.Children.Add(num);
                return g;
            }
            if (t.Glyph != null)
                return new TextBlock { Text = t.Glyph, FontSize = 18, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Georgia") };

            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(t.Geometry),
                Width = 20, Height = 20,
                StrokeThickness = 1.8,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg");
            if (t.Filled) path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Fg");
            return path;
        }

        void BuildSwatches()
        {
            foreach (var hex in Palette) ColorSwatches.Children.Add(MakeSwatch(hex, false));
            ColorSwatches.Children.Add(MakeCustomSwatch(false));

            FillSwatches.Children.Add(MakeSwatch("#00FFFFFF", true));
            foreach (var hex in Palette) FillSwatches.Children.Add(MakeSwatch(hex, true));
            FillSwatches.Children.Add(MakeCustomSwatch(true));
        }

        Border MakeSwatch(string hex, bool fill)
        {
            var c = Annotation.ToColor(hex);
            var b = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(3),
                BorderThickness = new Thickness(2), Cursor = Cursors.Hand, Tag = hex,
                Background = new SolidColorBrush(c), ToolTip = c.A == 0 ? "No fill" : hex.Substring(3)
            };
            if (c.A == 0)
            {
                b.Background = Brushes.White;
                b.Child = new TextBlock { Text = "∅", Foreground = Brushes.Crimson, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) };
            }
            b.MouseLeftButtonUp += (s, e) => PickColor(hex, fill);
            return b;
        }

        Border MakeCustomSwatch(bool fill)
        {
            var b = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(3),
                BorderThickness = new Thickness(2), BorderBrush = (Brush)FindResource("Line"), Cursor = Cursors.Hand,
                Background = new LinearGradientBrush(Colors.Magenta, Colors.Cyan, 45), ToolTip = "Custom color…",
                Child = new TextBlock { Text = "+", Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) }
            };
            b.MouseLeftButtonUp += (s, e) =>
            {
                using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    PickColor(Annotation.ToHex(Color.FromArgb(255, dlg.Color.R, dlg.Color.G, dlg.Color.B)), fill);
            };
            return b;
        }

        void PickColor(string hex, bool fill)
        {
            if (fill) ApplyProp(a => a.Fill = hex);
            else { _lastColor = hex; ApplyProp(a => a.Stroke = hex); }
        }

        // ================================================================== properties
        Annotation CurrentTarget => Board.Selected ?? Board.TemplateFor(Board.Tool);

        void SetTool(Tool tool)
        {
            CommitTextEdit();
            if (Board.Tool != tool) Board.Tool = tool;
            if (_toolButtons.TryGetValue(tool, out var rb) && rb.IsChecked != true) rb.IsChecked = true;
            RefreshProps();
            UpdateStatus();
        }

        void RefreshProps()
        {
            if (!_ready) return;
            _updatingProps = true;
            try
            {
                var a = CurrentTarget;
                bool cropping = Board.Tool == Tool.Crop;
                CropSection.Visibility = cropping && Board.CropRect != null ? Visibility.Visible : Visibility.Collapsed;
                ArrangeSection.Visibility = Board.Selected != null ? Visibility.Visible : Visibility.Collapsed;

                if (a == null)
                {
                    PropsTitle.Text = cropping ? "Crop" : "Select";
                    foreach (var el in new UIElement[] { ColorSection, FillSection, ThicknessSection, FontSection, OpacitySection, ShadowCheck })
                        el.Visibility = Visibility.Collapsed;
                }
                else
                {
                    PropsTitle.Text = Board.Selected != null ? $"{a.DisplayName}  ·  selected" : $"{a.DisplayName} tool";
                    ColorSection.Visibility = Vis(a.UsesColor);
                    ColorLabel.Text = a.ColorLabel.ToUpperInvariant();
                    FillSection.Visibility = Vis(a.UsesFill);
                    ThicknessSection.Visibility = Vis(a.UsesThickness);
                    ThicknessLabel.Text = a.ThicknessLabel.ToUpperInvariant();
                    ThicknessSlider.Maximum = a is BlurAnnotation ? 60 : 40;
                    ThicknessSlider.Minimum = a is BlurAnnotation ? 3 : (a is CalloutAnnotation ? 0 : 1);
                    ThicknessSlider.Value = a.Thickness;
                    ThicknessValue.Text = $"{a.Thickness:0} px";
                    FontSection.Visibility = Vis(a.UsesFont);
                    FontSlider.Value = a.FontSize;
                    FontValue.Text = $"{a.FontSize:0}";
                    OpacitySection.Visibility = Visibility.Visible;
                    OpacityLabel.Text = a is SpotlightAnnotation ? "DARKNESS" : "OPACITY";
                    OpacitySlider.Value = Math.Round(a.Opacity * 100);
                    OpacityValue.Text = $"{Math.Round(a.Opacity * 100)}%";
                    ShadowCheck.Visibility = Vis(a.SupportsShadow);
                    ShadowCheck.IsChecked = a.Shadow;
                    MarkSwatches(a);
                }
                RefreshGalleries(a);
                ToolHint.Text = HintFor(Board.Tool, Board.Selected);
            }
            finally { _updatingProps = false; }
        }

        static Visibility Vis(bool b) => b ? Visibility.Visible : Visibility.Collapsed;

        void MarkSwatches(Annotation a)
        {
            var accent = (Brush)FindResource("Accent");
            var idle = new SolidColorBrush(ThemeManager.IsDark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(70, 0, 0, 0));
            foreach (var b in ColorSwatches.Children.OfType<Border>().Where(b => b.Tag is string))
                b.BorderBrush = string.Equals((string)b.Tag, a.Stroke, StringComparison.OrdinalIgnoreCase) ? accent : idle;
            foreach (var b in FillSwatches.Children.OfType<Border>().Where(b => b.Tag is string))
            {
                bool match = string.Equals((string)b.Tag, a.Fill, StringComparison.OrdinalIgnoreCase)
                             || (Annotation.ToColor((string)b.Tag).A == 0 && Annotation.ToColor(a.Fill).A == 0);
                b.BorderBrush = match ? accent : idle;
            }
        }

        static string HintFor(Tool t, Annotation sel)
        {
            if (sel != null && t == Tool.Select)
                return "Drag to move, drag the handles to reshape. Arrow keys nudge (Shift = 10 px). Delete removes it. Ctrl+D duplicates.";
            return t switch
            {
                Tool.Select => "Click an object to select it. Drag handles to resize. Press Delete to remove.",
                Tool.Arrow or Tool.Line => "Drag to draw. Hold Shift to snap to 45°. Drag an end handle to adjust.",
                Tool.Rectangle or Tool.Ellipse => "Drag to draw. Hold Shift for a perfect square / circle.",
                Tool.Highlight => "Drag over text or UI to highlight it.",
                Tool.Pen => "Drag to draw freehand.",
                Tool.Text => "Click or drag to add a text box, then type. Double-click text later to edit it.",
                Tool.Callout => "Drag to place a speech-bubble callout and type. Drag the gold handle to point the tail.",
                Tool.Step => "Click to drop numbered steps. Numbers count up automatically.",
                Tool.Blur => "Drag over sensitive info (emails, passwords, faces) to pixelate it.",
                Tool.Spotlight => "Drag around the area to keep bright — everything else is dimmed.",
                Tool.Stamp => "Pick a stamp below, then click to place it or drag to size it. Add your own images with +.",
                Tool.Crop => "Drag to choose the area to keep, then press Enter or double-click inside. Esc cancels.",
                _ => ""
            };
        }

        void ApplyProp(Action<Annotation> set)
        {
            if (_updatingProps || !_ready) return;
            var sel = Board.Selected;
            if (sel != null)
            {
                Board.ModifySelected(set);
                var tpl = Board.TemplateFor(sel.Kind);
                if (tpl != null) set(tpl);
            }
            else
            {
                var tpl = Board.TemplateFor(Board.Tool);
                if (tpl != null) set(tpl);
            }
            if (_editBox != null && _editing is ITextual t) StyleEditBox(_editBox, _editing, t);
            RefreshProps();
        }

        void Thickness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyProp(a => a.Thickness = e.NewValue);
        void Font_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyProp(a => a.FontSize = e.NewValue);
        void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyProp(a => a.Opacity = e.NewValue / 100.0);
        void Shadow_Changed(object sender, RoutedEventArgs e) => ApplyProp(a => a.Shadow = ShadowCheck.IsChecked == true);

        void Front_Click(object sender, RoutedEventArgs e) => Board.BringToFront();
        void Back_Click(object sender, RoutedEventArgs e) => Board.SendToBack();
        void Duplicate_Click(object sender, RoutedEventArgs e) => Board.DuplicateSelected();
        void Delete_Click(object sender, RoutedEventArgs e) => Board.DeleteSelected();
        void ApplyCrop_Click(object sender, RoutedEventArgs e) { Board.ApplyCrop(); RefreshProps(); }
        void CancelCrop_Click(object sender, RoutedEventArgs e) { Board.CancelCrop(); RefreshProps(); }

        // ================================================================== text editing
        void BeginTextEdit(Annotation a)
        {
            CommitTextEdit();
            if (a is not ITextual t) return;
            _editing = a;
            t.Editing = true;
            Board.Redraw();

            var box = new TextBox
            {
                Text = t.Text,
                AcceptsReturn = true,
                AcceptsTab = false,
                TextWrapping = TextWrapping.Wrap,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(170, 59, 130, 246)),
                Padding = new Thickness(0),
            };
            StyleEditBox(box, a, t);
            box.TextChanged += (s, e) =>
            {
                if (_editing is not ITextual et) return;
                et.Text = box.Text;
                et.FitHeight();
                Board.Redraw();
                PositionEditBox(box, et);
            };
            box.LostKeyboardFocus += (s, e) => { if (ReferenceEquals(_editBox, box)) CommitTextEdit(); };
            _editBox = box;
            TextLayer.Children.Add(box);
            box.Focus();
            box.CaretIndex = box.Text.Length;
        }

        void StyleEditBox(TextBox box, Annotation a, ITextual t)
        {
            box.FontSize = a.FontSize;
            box.FontFamily = new FontFamily(t.FontName);
            box.FontWeight = t.Bold ? FontWeights.Bold : FontWeights.Normal;
            box.Foreground = t.TextBrush;
            box.CaretBrush = t.TextBrush;
            box.TextAlignment = t.Align;
            t.FitHeight();
            PositionEditBox(box, t);
            Board.Redraw();
        }

        static void PositionEditBox(TextBox box, ITextual t)
        {
            var area = t.TextArea;
            Canvas.SetLeft(box, area.X - 3);
            Canvas.SetTop(box, area.Y - 1);
            box.Width = Math.Max(30, area.Width + 6);
            box.MinHeight = area.Height + 2;
        }

        void CommitTextEdit()
        {
            if (_editBox == null && _editing == null) { TextLayer.Children.Clear(); return; }
            var box = _editBox ?? TextLayer.Children.OfType<TextBox>().FirstOrDefault();
            var a = _editing;
            _editBox = null;
            _editing = null;
            TextLayer.Children.Clear();
            if (a is ITextual t)
            {
                t.Editing = false;
                if (box != null) t.Text = box.Text;
                if (string.IsNullOrWhiteSpace(t.Text)) Board.Remove(a);
                else t.FitHeight();
                Board.Redraw();
                Board.NotifyChanged();
            }
        }

        // ================================================================== documents
        public void OpenDocument(string path)
        {
            if (Library.IsVideo(path)) { OpenVideo(path); return; }
            CommitTextEdit();
            SaveIfDirty();
            CloseVideo();
            try
            {
                var (img, anns) = Library.Load(path);
                _path = path;
                Board.Load(img, anns);
                _dirty = false;
                Title = $"{IOPath.GetFileNameWithoutExtension(path)} — SnapForge Editor";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Couldn't open this capture:\n" + ex.Message, "SnapForge");
                return;
            }
            UpdateEmptyState();
            UpdateStatus();
            RefreshProps();
            Dispatcher.BeginInvoke(new Action(() => { if (Settings.Current.DefaultZoom == 1) SetZoom(1.0); else ZoomToFit(); }), DispatcherPriority.Loaded);

            var item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
            if (item == null) { RefreshTray(); item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)); }
            _suppressTray = true;
            TrayList.SelectedItem = item;
            if (item != null) TrayList.ScrollIntoView(item);
            _suppressTray = false;
        }

        void OnDocumentChanged(object sender, EventArgs e)
        {
            _dirty = true;
            _saveTimer.Stop();
            _saveTimer.Start();
            UpdateStatus();
            UndoButton.IsEnabled = true;
        }

        public void SaveIfDirty()
        {
            if (!_dirty || _path == null || Board.Image == null) return;
            try
            {
                var flat = Board.Flatten();
                Library.Save(_path, Board.Image, Board.Annotations, flat);
                _dirty = false;
                var item = _items.FirstOrDefault(i => string.Equals(i.Path, _path, StringComparison.OrdinalIgnoreCase));
                if (item != null) item.Thumb = Library.MakeThumbnail(flat, 66);
            }
            catch (Exception ex)
            {
                StatusLeft.Text = "Autosave failed: " + ex.Message;
            }
        }

        public void RefreshTray()
        {
            _suppressTray = true;
            try
            {
                _items.Clear();
                var all = Library.List().ToList();
                foreach (var p in all.Take(120))
                {
                    try { _items.Add(new LibraryItem(p, Library.LoadThumbnail(p, 66))); } catch { }
                }
                LibraryCount.Text = all.Count == 1 ? "1 item" : $"{all.Count} items";
                TrayList.SelectedItem = _items.FirstOrDefault(i => string.Equals(i.Path, _path, StringComparison.OrdinalIgnoreCase));
            }
            finally { _suppressTray = false; }
        }

        void Tray_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTray) return;
            if (TrayList.SelectedItem is LibraryItem item && !string.Equals(item.Path, _path, StringComparison.OrdinalIgnoreCase))
                OpenDocument(item.Path);
        }

        void TrayCopy_Click(object sender, RoutedEventArgs e)
        {
            if (TrayList.SelectedItem is not LibraryItem item) return;
            if (string.Equals(item.Path, _path, StringComparison.OrdinalIgnoreCase)) { CopyAll(); return; }
            if (item.IsVideo)
            {
                try { Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { item.Path }); } catch { }
                return;
            }
            try
            {
                ClipboardHelper.SetImage(Library.LoadThumbnail(item.Path, 0));
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "SnapForge"); }
        }

        void TrayShow_Click(object sender, RoutedEventArgs e)
        {
            if (TrayList.SelectedItem is LibraryItem item)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path}\"") { UseShellExecute = true });
        }

        void TrayDelete_Click(object sender, RoutedEventArgs e)
        {
            if (TrayList.SelectedItem is LibraryItem item) DeleteLibraryItem(item);
        }

        /// <summary>The ✕ on a thumbnail: deletes that item without opening it.</summary>
        void TrayItemDelete_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is LibraryItem item) DeleteLibraryItem(item);
        }

        /// <summary>Test hook: delete permanently instead of using the Recycle Bin.</summary>
        internal static bool PermanentDeleteForTests;

        /// <summary>Moves a library item to the Recycle Bin (asking first if that preference is on).</summary>
        internal void DeleteLibraryItem(LibraryItem item)
        {
            if (Settings.Current.ConfirmDelete &&
                MessageBox.Show(this, $"Move \"{item.Title}\" to the Recycle Bin?", "SnapForge", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            if (string.Equals(item.Path, _path, StringComparison.OrdinalIgnoreCase))
            {
                CloseVideo();
                CommitTextEdit();
                _dirty = false;
                _path = null;
                Board.Clear();
                Title = "SnapForge Editor";
                UpdateEmptyState();
                UpdateStatus();
            }
            try
            {
                if (PermanentDeleteForTests) System.IO.File.Delete(item.Path);
                else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(item.Path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                if (item.IsVideo) Library.DeleteVideoThumbnail(item.Path);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "SnapForge"); }
            RefreshTray();
        }

        void OpenFolder_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Library.Folder}\"") { UseShellExecute = true });

        void UpdateEmptyState()
        {
            EmptyHint.Visibility = Board.Image == null && !_isVideo ? Visibility.Visible : Visibility.Collapsed;
            EmptyHintText.Text = $"Click Capture, press {App.Current.HotkeyText}, or drop an image here.";
        }

        void UpdateStatus()
        {
            if (_isVideo) return;
            if (Board.Image == null) { StatusLeft.Text = "Ready"; StatusRight.Text = ""; return; }
            string sel = Board.Selected != null ? $"   •   {Board.Selected.DisplayName} selected" : "";
            StatusLeft.Text = $"{Board.Image.PixelWidth} × {Board.Image.PixelHeight} px   •   {Board.Annotations.Count} object(s){sel}";
            StatusRight.Text = _path != null ? (_dirty ? "Saving…" : "Saved to library") : "";
            UndoButton.IsEnabled = Board.CanUndo;
            RedoButton.IsEnabled = Board.CanRedo;
        }

        // ================================================================== toolbar
        async void Capture_Click(object sender, RoutedEventArgs e)
        {
            CommitTextEdit();
            await App.Current.CaptureFromSettings();
        }

        async void Record_Click(object sender, RoutedEventArgs e)
        {
            CommitTextEdit();
            if (_playing) TogglePlay();
            await App.Current.ToggleRecording();
        }

        void Open_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "Images, videos & SnapForge captures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.snapx;*.mp4|All files|*.*"
            };
            if (dlg.ShowDialog(this) == true) OpenAny(dlg.FileName);
        }

        void OpenAny(string file)
        {
            try
            {
                if (IOPath.GetExtension(file).Equals(".snapx", StringComparison.OrdinalIgnoreCase) || Library.IsVideo(file))
                {
                    OpenDocument(file);
                }
                else
                {
                    var img = Library.ImportImage(file);
                    var path = Library.CreateNew(img);
                    RefreshTray();
                    OpenDocument(path);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't open file:\n" + ex.Message, "SnapForge"); }
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) OpenAny(files[0]);
        }

        void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAs();

        /// <summary>Preferences > Editor > "Save As starts in".</summary>
        static string SaveAsFolder()
        {
            var s = Settings.Current;
            string dir = s.SaveFolderMode == 1 ? s.SaveFolder : s.LastSaveFolder;
            return !string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        }

        void SaveAs()
        {
            if (_isVideo) { _ = SaveVideoAs(false); return; }
            if (Board.Image == null) return;
            CommitTextEdit();
            var dlg = new SaveFileDialog
            {
                Filter = "PNG image|*.png|JPEG image|*.jpg|Bitmap|*.bmp|GIF image|*.gif|TIFF image|*.tif|SnapForge capture (editable)|*.snapx",
                FileName = _path != null ? IOPath.GetFileNameWithoutExtension(_path) : "Capture",
                InitialDirectory = SaveAsFolder(),
                FilterIndex = Settings.Current.DefaultSaveFormat switch { "jpg" => 2, "bmp" => 3, "gif" => 4, "tif" => 5, _ => 1 },
                DefaultExt = "." + Settings.Current.DefaultSaveFormat,
                AddExtension = true
            };
            if (dlg.ShowDialog(this) != true) return;
            Settings.Current.LastSaveFolder = IOPath.GetDirectoryName(dlg.FileName);
            Settings.Save();
            try
            {
                var flat = Board.Flatten();
                if (dlg.FileName.EndsWith(".snapx", StringComparison.OrdinalIgnoreCase))
                    Library.Save(dlg.FileName, Board.Image, Board.Annotations, flat);
                else
                    Library.Export(flat, dlg.FileName);
                StatusLeft.Text = "Saved " + dlg.FileName;
            }
            catch (Exception ex) { MessageBox.Show(this, "Save failed:\n" + ex.Message, "SnapForge"); }
        }

        void Copy_Click(object sender, RoutedEventArgs e) => CopyAll();

        void CopyAll()
        {
            if (_isVideo) { CopyVideoFile(); return; }
            if (Board.Image == null) return;
            CommitTextEdit();
            StatusLeft.Text = ClipboardHelper.SetImage(Board.Flatten()) ? "Copied image to clipboard" : "Clipboard is busy — try again";
        }

        void Drag_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            if (_isVideo)
            {
                var vd = new DataObject();
                vd.SetData(DataFormats.FileDrop, new[] { _path });
                DragDrop.DoDragDrop(DragHandle, vd, DragDropEffects.Copy);
                return;
            }
            if (Board.Image == null) return;
            CommitTextEdit();
            var flat = Board.Flatten();
            string dir = IOPath.Combine(IOPath.GetTempPath(), "SnapForge");
            System.IO.Directory.CreateDirectory(dir);
            string file = IOPath.Combine(dir, (_path != null ? IOPath.GetFileNameWithoutExtension(_path) : "Capture") + ".png");
            Library.Export(flat, file);
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, new[] { file });
            data.SetImage(flat);
            DragDrop.DoDragDrop(DragHandle, data, DragDropEffects.Copy);
        }

        async void GrabText_Click(object sender, RoutedEventArgs e)
        {
            if (_isVideo) { await VideoGrabText(); return; }
            if (Board.Image == null) return;
            CommitTextEdit();
            StatusLeft.Text = "Recognizing text…";
            try
            {
                string text = await OcrHelper.RecognizeAsync(Board.Image);
                UpdateStatus();
                if (string.IsNullOrWhiteSpace(text)) { MessageBox.Show(this, "No text was found in this capture.", "Grab Text"); return; }
                ClipboardHelper.SetText(text);
                ShowTextResult(text);
            }
            catch (Exception ex)
            {
                UpdateStatus();
                MessageBox.Show(this, "Text recognition failed:\n" + ex.Message, "Grab Text");
            }
        }

        void ShowTextResult(string text)
        {
            var tb = new TextBox
            {
                Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 14,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8)
            };
            var copy = new Button { Content = "Copy", Style = (Style)FindResource("FlatButton"), Background = (Brush)FindResource("Accent"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(18, 6, 18, 6) };
            copy.Click += (s, e) => ClipboardHelper.SetText(tb.Text);
            var dock = new DockPanel { Margin = new Thickness(14) };
            DockPanel.SetDock(copy, Dock.Bottom);
            var note = new TextBlock { Text = "Text copied to the clipboard. You can edit it here first.", Foreground = (Brush)FindResource("FgDim"), Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(note, Dock.Top);
            dock.Children.Add(note);
            dock.Children.Add(copy);
            dock.Children.Add(tb);
            new Window
            {
                Title = "Grab Text", Owner = this, Width = 560, Height = 420, Content = dock,
                Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Fg"),
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Icon = IconFactory.WindowIcon
            }.Show();
        }

        void Effects_Click(object sender, RoutedEventArgs e)
        {
            var cm = new ContextMenu { PlacementTarget = EffectsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            void Add(string header, Action act)
            {
                var mi = new MenuItem { Header = header, IsEnabled = Board.Image != null };
                mi.Click += (s, a) => { CommitTextEdit(); act(); RefreshProps(); };
                cm.Items.Add(mi);
            }
            Add("Border — thin (current color)", () => Board.AddBorder(Annotation.ToColor(_lastColor), 3));
            Add("Border — thick (current color)", () => Board.AddBorder(Annotation.ToColor(_lastColor), 10));
            Add("Border — light gray", () => Board.AddBorder(Color.FromRgb(0xDD, 0xDD, 0xDD), 2));
            Add("Drop shadow", () => Board.AddShadow());
            cm.Items.Add(new Separator());
            Add("Rotate right (flattens objects)", () => Board.Rotate(true));
            Add("Rotate left (flattens objects)", () => Board.Rotate(false));
            cm.IsOpen = true;
        }

        void Undo_Click(object sender, RoutedEventArgs e) { CommitTextEdit(); Board.Undo(); }
        void Redo_Click(object sender, RoutedEventArgs e) { CommitTextEdit(); Board.Redo(); }

        // ================================================================== zoom
        void ApplyZoom()
        {
            double s = _zoom / _dpiScale;
            Stage.LayoutTransform = new ScaleTransform(s, s);
            Board.ViewScale = s;
            ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
        }

        void SetZoom(double z) { _zoom = Math.Clamp(z, 0.05, 8); ApplyZoom(); }

        void ZoomToFit()
        {
            if (Board.Image == null) return;
            double vw = Math.Max(100, Scroller.ViewportWidth - 90);
            double vh = Math.Max(100, Scroller.ViewportHeight - 90);
            double fit = Math.Min(vw * _dpiScale / Board.Image.PixelWidth, vh * _dpiScale / Board.Image.PixelHeight);
            SetZoom(Math.Min(1.0, fit));
        }

        void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);
        void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);
        void ZoomFit_Click(object sender, RoutedEventArgs e) => ZoomToFit();
        void Zoom100_Click(object sender, RoutedEventArgs e) => SetZoom(1.0);

        void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            SetZoom(_zoom * (e.Delta > 0 ? 1.12 : 1 / 1.12));
            e.Handled = true;
        }

        // ================================================================== keyboard
        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_editBox != null && _editBox.IsKeyboardFocusWithin)
            {
                if (e.Key == Key.Escape || (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0))
                {
                    CommitTextEdit();
                    Board.Focus();
                    e.Handled = true;
                }
                return;
            }
            if (Keyboard.FocusedElement is TextBox) return;
            if (_isVideo)
            {
                if (HandleVideoKey(e)) e.Handled = true;
                return;
            }

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (ctrl)
            {
                switch (key)
                {
                    case Key.Z: if (shift) Board.Redo(); else Board.Undo(); break;
                    case Key.Y: Board.Redo(); break;
                    case Key.C: CopyAll(); break;
                    case Key.S: SaveAs(); break;
                    case Key.O: Open_Click(null, null); break;
                    case Key.D: Board.DuplicateSelected(); break;
                    case Key.OemPlus: case Key.Add: SetZoom(_zoom * 1.25); break;
                    case Key.OemMinus: case Key.Subtract: SetZoom(_zoom / 1.25); break;
                    case Key.D0: case Key.NumPad0: ZoomToFit(); break;
                    case Key.D1: case Key.NumPad1: SetZoom(1.0); break;
                    default: return;
                }
                e.Handled = true;
                return;
            }

            switch (key)
            {
                case Key.Delete:
                case Key.Back:
                    Board.DeleteSelected();
                    break;
                case Key.Escape:
                    if (Board.CropRect != null) Board.CancelCrop();
                    else Board.Select(null);
                    RefreshProps();
                    break;
                case Key.Enter:
                    if (Board.CropRect != null) { Board.ApplyCrop(); RefreshProps(); }
                    else if (Board.Selected is ITextual) BeginTextEdit(Board.Selected);
                    break;
                case Key.Left: Board.Nudge(new Vector(shift ? -10 : -1, 0)); break;
                case Key.Right: Board.Nudge(new Vector(shift ? 10 : 1, 0)); break;
                case Key.Up: Board.Nudge(new Vector(0, shift ? -10 : -1)); break;
                case Key.Down: Board.Nudge(new Vector(0, shift ? 10 : 1)); break;
                default:
                    var def = ToolDefs.FirstOrDefault(t => t.Key == key);
                    if (def == null || Keyboard.Modifiers != ModifierKeys.None) return;
                    SetTool(def.Tool);
                    break;
            }
            e.Handled = true;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
        }
    }
}
