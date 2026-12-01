using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace SnapForge
{
    /// <summary>Quick Styles gallery and Stamp gallery in the editor's properties panel.</summary>
    public partial class EditorWindow
    {
        Tool? _qsTool;
        bool _qsDirty;
        string _stampTint;
        bool _stampsDirty = true;

        internal void RefreshForTest() => SetTool(Board.Tool);

        void RefreshGalleries(Annotation a)
        {
            if (a == null)
            {
                QuickStyleSection.Visibility = Visibility.Collapsed;
                StampSection.Visibility = Visibility.Collapsed;
                return;
            }
            bool stamp = a.Kind == Tool.Stamp;
            StampSection.Visibility = stamp ? Visibility.Visible : Visibility.Collapsed;
            QuickStyleSection.Visibility = stamp ? Visibility.Collapsed : Visibility.Visible;
            if (stamp) RefreshStamps((StampAnnotation)a);
            else RefreshQuickStyles(a);
        }

        // ------------------------------------------------------------------ Quick Styles
        void RefreshQuickStyles(Annotation a)
        {
            var tool = a.Kind;
            if (_qsTool != tool || _qsDirty)
            {
                _qsTool = tool;
                _qsDirty = false;
                QuickStylePanel.Children.Clear();
                foreach (var s in QuickStyles.For(tool))
                {
                    var tile = Tile(QuickStyles.Preview(tool, s), 64, 46, DescribeStyle(a, s));
                    tile.Tag = s;
                    var style = s;
                    tile.MouseLeftButtonUp += (o, e) => ApplyProp(x => style.ApplyTo(x));
                    var cm = new ContextMenu();
                    var del = new MenuItem { Header = "Delete this Quick Style" };
                    del.Click += (o, e) => { QuickStyles.Remove(tool, style); _qsDirty = true; RefreshProps(); };
                    cm.Items.Add(del);
                    tile.ContextMenu = cm;
                    QuickStylePanel.Children.Add(tile);
                }
                var add = Tile(null, 64, 46, "Save the current look as a Quick Style");
                add.Child = new TextBlock { Text = "+", FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("FgDim") };
                add.MouseLeftButtonUp += (o, e) => SaveCurrentQuickStyle();
                QuickStylePanel.Children.Add(add);
            }
            var accent = (Brush)FindResource("Accent");
            var idle = (Brush)FindResource("Line");
            foreach (var t in QuickStylePanel.Children.OfType<Border>())
                t.BorderBrush = t.Tag is QuickStyle qs && qs.Matches(a) ? accent : idle;
        }

        static string DescribeStyle(Annotation a, QuickStyle s)
        {
            var parts = new List<string>();
            if (a.UsesColor) parts.Add(s.Stroke.Length == 9 ? "#" + s.Stroke.Substring(3) : s.Stroke);
            if (a.UsesThickness) parts.Add($"{s.Thickness:0} px");
            if (a.UsesFont) parts.Add($"size {s.FontSize:0}");
            if (a.UsesFill && Annotation.ToColor(s.Fill).A > 0) parts.Add("filled");
            if (s.Opacity < 0.99) parts.Add($"{s.Opacity:P0}");
            if (a.SupportsShadow && s.Shadow) parts.Add("shadow");
            return string.Join(" · ", parts) + "\nClick to apply · right-click to delete";
        }

        Border Tile(ImageSource img, double w, double h, string tip)
        {
            var b = new Border
            {
                Width = w, Height = h, Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(2), Cursor = Cursors.Hand, ToolTip = tip, ClipToBounds = true
            };
            b.SetResourceReference(Border.BorderBrushProperty, "Line");
            b.SetResourceReference(Border.BackgroundProperty, "Panel2");
            if (img != null) b.Child = new Image { Source = img, Stretch = Stretch.Uniform, Margin = new Thickness(1) };
            return b;
        }

        void SaveCurrentQuickStyle()
        {
            var a = CurrentTarget;
            if (a == null || a.Kind == Tool.Stamp) return;
            var s = QuickStyle.From(a);
            if (QuickStyles.For(a.Kind).Any(x => x.Matches(a))) { StatusLeft.Text = "That style is already in Quick Styles."; return; }
            QuickStyles.Add(a.Kind, s);
            _qsDirty = true;
            RefreshProps();
            StatusLeft.Text = "Saved to Quick Styles.";
        }

        void QuickStyleMenu_Click(object sender, RoutedEventArgs e)
        {
            var a = CurrentTarget;
            if (a == null) return;
            var tool = a.Kind;
            var cm = new ContextMenu { PlacementTarget = (UIElement)sender };
            var save = new MenuItem { Header = "Save current style" };
            save.Click += (o, x) => SaveCurrentQuickStyle();
            var reset = new MenuItem { Header = $"Restore default {a.DisplayName} styles" };
            reset.Click += (o, x) => { QuickStyles.Reset(tool); _qsDirty = true; RefreshProps(); };
            cm.Items.Add(save);
            cm.Items.Add(reset);
            cm.IsOpen = true;
        }

        // ------------------------------------------------------------------ Stamps
        void RefreshStamps(StampAnnotation a)
        {
            if (_stampsDirty || _stampTint != a.Stroke)
            {
                _stampsDirty = false;
                _stampTint = a.Stroke;
                StampPanel.Children.Clear();
                foreach (var s in StampLibrary.All())
                {
                    var tile = Tile(StampLibrary.Preview(s, a.Stroke), 48, 48, s.ImagePath != null ? s.Name + "\nRight-click to remove" : s.Name);
                    tile.Tag = s;
                    var info = s;
                    tile.MouseLeftButtonUp += (o, e) => ChooseStamp(info);
                    if (s.ImagePath != null)
                    {
                        var cm = new ContextMenu();
                        var rm = new MenuItem { Header = "Remove from gallery" };
                        rm.Click += (o, e) =>
                        {
                            try { System.IO.File.Delete(info.ImagePath); } catch { }
                            _stampsDirty = true;
                            RefreshProps();
                        };
                        cm.Items.Add(rm);
                        tile.ContextMenu = cm;
                    }
                    StampPanel.Children.Add(tile);
                }
                var add = Tile(null, 48, 48, "Add your own image as a stamp (PNG, JPG…)");
                add.Child = new TextBlock { Text = "+", FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("FgDim") };
                add.MouseLeftButtonUp += (o, e) => AddCustomStamp();
                StampPanel.Children.Add(add);
            }
            var accent = (Brush)FindResource("Accent");
            var idle = (Brush)FindResource("Line");
            foreach (var t in StampPanel.Children.OfType<Border>())
                t.BorderBrush = t.Tag is StampInfo si && si.Id == a.Stamp ? accent : idle;
        }

        void ChooseStamp(StampInfo s)
        {
            string data = null;
            if (s.ImagePath != null)
            {
                try { data = StampLibrary.LoadImageData(s.ImagePath); }
                catch (Exception ex) { MessageBox.Show(this, "Couldn't load that image:\n" + ex.Message, "SnapForge"); return; }
            }
            ApplyProp(x =>
            {
                if (x is not StampAnnotation st) return;
                st.Stamp = s.Id;
                st.ImageData = data;
                // Keep the height, adjust the width to the new stamp's shape.
                if (Math.Abs(st.X2 - st.X1) > 1)
                {
                    st.Normalize();
                    st.X2 = st.X1 + (st.Y2 - st.Y1) * StampLibrary.Aspect(st.Stamp, st.ImageData);
                }
            });
        }

        void AddCustomStamp()
        {
            var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.bmp", Multiselect = true, Title = "Add stamp images" };
            if (dlg.ShowDialog(this) != true) return;
            string last = null;
            foreach (var f in dlg.FileNames)
            {
                try { last = StampLibrary.ImportCustom(f); }
                catch (Exception ex) { MessageBox.Show(this, $"Couldn't add {System.IO.Path.GetFileName(f)}:\n{ex.Message}", "SnapForge"); }
            }
            _stampsDirty = true;
            if (last != null) ChooseStamp(StampLibrary.All().First(s => s.ImagePath == last));
            RefreshProps();
        }
    }
}
