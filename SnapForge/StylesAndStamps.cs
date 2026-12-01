using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SnapForge
{
    // ===================================================================== Quick Styles
    /// <summary>A saved look for one tool: colours, thickness, size, opacity and shadow.</summary>
    public sealed class QuickStyle
    {
        public string Stroke { get; set; } = "#FFE53935";
        public string Fill { get; set; } = "#00FFFFFF";
        public double Thickness { get; set; } = 4;
        public double FontSize { get; set; } = 24;
        public double Opacity { get; set; } = 1;
        public bool Shadow { get; set; } = true;

        public static QuickStyle From(Annotation a) => new QuickStyle
        {
            Stroke = a.Stroke, Fill = a.Fill, Thickness = a.Thickness, FontSize = a.FontSize, Opacity = a.Opacity, Shadow = a.Shadow
        };

        public void ApplyTo(Annotation a)
        {
            if (a.UsesColor) a.Stroke = Stroke;
            if (a.UsesFill) a.Fill = Fill;
            if (a.UsesThickness) a.Thickness = Thickness;
            if (a.UsesFont) a.FontSize = FontSize;
            a.Opacity = Opacity;
            if (a.SupportsShadow) a.Shadow = Shadow;
        }

        public bool Matches(Annotation a) =>
            (!a.UsesColor || string.Equals(a.Stroke, Stroke, StringComparison.OrdinalIgnoreCase)) &&
            (!a.UsesFill || string.Equals(a.Fill, Fill, StringComparison.OrdinalIgnoreCase)) &&
            (!a.UsesThickness || Math.Abs(a.Thickness - Thickness) < 0.5) &&
            (!a.UsesFont || Math.Abs(a.FontSize - FontSize) < 0.5) &&
            Math.Abs(a.Opacity - Opacity) < 0.02 && (!a.SupportsShadow || a.Shadow == Shadow);
    }

    /// <summary>Per-tool Quick Style galleries, saved to %AppData%\SnapForge\quickstyles.json.</summary>
    public static class QuickStyles
    {
        static Dictionary<string, List<QuickStyle>> _styles;
        public static string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapForge", "quickstyles.json");

        static QuickStyle S(string stroke, double thick = 4, string fill = "#00FFFFFF", double font = 24, double opacity = 1, bool shadow = true) =>
            new QuickStyle { Stroke = stroke, Thickness = thick, Fill = fill, FontSize = font, Opacity = opacity, Shadow = shadow };

        public static List<QuickStyle> Defaults(Tool t) => t switch
        {
            Tool.Arrow => new List<QuickStyle> { S("#FFE53935", 6), S("#FFFDD835", 6), S("#FF1E88E5", 6), S("#FF43A047", 6), S("#FF000000", 4, shadow: false), S("#FFFFFFFF", 6), S("#FFE53935", 11), S("#FF8E24AA", 4) },
            Tool.Line => new List<QuickStyle> { S("#FFE53935", 4), S("#FF000000", 2, shadow: false), S("#FF1E88E5", 4), S("#FFFDD835", 6) },
            Tool.Rectangle or Tool.Ellipse => new List<QuickStyle>
            {
                S("#FFE53935", 4), S("#FFFDD835", 4), S("#FF1E88E5", 4), S("#FF000000", 2, shadow: false),
                S("#FFE53935", 3, "#40E53935"), S("#FFFB8C00", 3, "#40FDD835"), S("#FF000000", 2, "#FFFFFFFF")
            },
            Tool.Highlight => new List<QuickStyle> { S("#FFFFEB3B", shadow: false), S("#FF76FF03", shadow: false), S("#FFFF4081", shadow: false), S("#FF40C4FF", shadow: false) },
            Tool.Pen => new List<QuickStyle> { S("#FFE53935", 4, shadow: false), S("#FF1E88E5", 4, shadow: false), S("#FF000000", 2, shadow: false), S("#FFFDD835", 9, opacity: 0.6, shadow: false) },
            Tool.Text => new List<QuickStyle>
            {
                S("#FFE53935", font: 28, shadow: false), S("#FF000000", font: 24, shadow: false), S("#FFFFFFFF", font: 26, fill: "#D9000000", shadow: false),
                S("#FF000000", font: 26, fill: "#FFFDD835", shadow: true), S("#FF1E88E5", font: 28, shadow: false)
            },
            Tool.Callout => new List<QuickStyle>
            {
                S("#FFE53935", 3, "#FFFFFFFF", 20), S("#FF000000", 2, "#FFFDD835", 20), S("#FF1565C0", 0, "#FF1E88E5", 20), S("#FF000000", 0, "#FF263238", 20), S("#FF43A047", 3, "#FFE8F5E9", 20)
            },
            Tool.Step => new List<QuickStyle> { S("#FFE53935", font: 22), S("#FF1E88E5", font: 22), S("#FF43A047", font: 22), S("#FF000000", font: 22), S("#FFFB8C00", font: 22), S("#FFE53935", font: 32) },
            Tool.Blur => new List<QuickStyle> { S("#FF000000", 6, shadow: false), S("#FF000000", 12, shadow: false), S("#FF000000", 22, shadow: false) },
            Tool.Spotlight => new List<QuickStyle> { S("#FF000000", opacity: 0.4, shadow: false), S("#FF000000", opacity: 0.6, shadow: false), S("#FF000000", opacity: 0.8, shadow: false) },
            _ => new List<QuickStyle>()
        };

        static void EnsureLoaded()
        {
            if (_styles != null) return;
            try
            {
                if (File.Exists(FilePath))
                    _styles = JsonSerializer.Deserialize<Dictionary<string, List<QuickStyle>>>(File.ReadAllText(FilePath));
            }
            catch { }
            _styles ??= new Dictionary<string, List<QuickStyle>>();
        }

        public static List<QuickStyle> For(Tool t)
        {
            EnsureLoaded();
            if (!_styles.TryGetValue(t.ToString(), out var list)) { list = Defaults(t); _styles[t.ToString()] = list; }
            return list;
        }

        public static void Add(Tool t, QuickStyle s) { For(t).Add(s); Save(); }
        public static void Remove(Tool t, QuickStyle s) { For(t).Remove(s); Save(); }
        public static void Reset(Tool t) { EnsureLoaded(); _styles[t.ToString()] = Defaults(t); Save(); }
        internal static void ResetAllForTest() => _styles = null; // next access reloads from FilePath

        static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_styles, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        static readonly BitmapSource PreviewBackdrop = MakeBackdrop();

        static BitmapSource MakeBackdrop()
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 60, 42));
                var colors = new[] { Colors.SteelBlue, Colors.Orange, Colors.SeaGreen, Colors.MediumPurple };
                for (int i = 0; i < 4; i++)
                    dc.DrawRectangle(new SolidColorBrush(colors[i]), null, new Rect(14 + i * 8, 10, 8, 22));
                dc.DrawText(Annotation.MakeText("Abc", "Segoe UI", 9, true, Brushes.Black, 0, TextAlignment.Left), new Point(4, 2));
            }
            var rtb = new RenderTargetBitmap(60, 42, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>Small swatch showing what the style looks like on that tool.</summary>
        public static ImageSource Preview(Tool tool, QuickStyle style)
        {
            const int W = 60, H = 42;
            Annotation a = tool switch
            {
                Tool.Arrow => new ArrowAnnotation { X1 = 8, Y1 = 34, X2 = 50, Y2 = 9 },
                Tool.Line => new LineAnnotation { X1 = 8, Y1 = 32, X2 = 52, Y2 = 10 },
                Tool.Rectangle => new RectAnnotation { X1 = 9, Y1 = 8, X2 = 51, Y2 = 34 },
                Tool.Ellipse => new EllipseAnnotation { X1 = 7, Y1 = 7, X2 = 53, Y2 = 35 },
                Tool.Highlight => new HighlightAnnotation { X1 = 4, Y1 = 14, X2 = 56, Y2 = 28 },
                Tool.Pen => new PenAnnotation { Points = new List<double> { 6, 28, 16, 12, 26, 30, 36, 12, 46, 28, 54, 16 } },
                Tool.Text => new TextAnnotation { X1 = 2, Y1 = 4, X2 = 58, Y2 = 38, Text = "Text", Bold = true },
                Tool.Callout => new CalloutAnnotation { X1 = 5, Y1 = 4, X2 = 55, Y2 = 27, TX = 14, TY = 39, Text = "Hi" },
                Tool.Step => new StepAnnotation { CX = 30, CY = 21, Number = 1 },
                Tool.Blur => new BlurAnnotation { X1 = 0, Y1 = 0, X2 = W, Y2 = H },
                Tool.Spotlight => new SpotlightAnnotation { X1 = 18, Y1 = 10, X2 = 42, Y2 = 32 },
                _ => null
            };
            if (a == null) return null;
            style.ApplyTo(a);
            // Scale big values down so they fit a 60×42 tile.
            a.Thickness = a is BlurAnnotation ? Math.Max(2, style.Thickness / 2) : Math.Min(a.Thickness, 7);
            if (a is StepAnnotation) a.FontSize = Math.Min(14, style.FontSize * 0.55);
            else if (a is TextAnnotation) a.FontSize = Math.Min(17, style.FontSize * 0.6);
            else if (a is CalloutAnnotation) a.FontSize = Math.Min(12, style.FontSize * 0.55);

            var ctx = new RenderCtx { Image = PreviewBackdrop, Pixels = new PixelCache(PreviewBackdrop), Width = W, Height = H };
            var root = new ContainerVisual();
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
            {
                if (tool == Tool.Blur || tool == Tool.Spotlight || tool == Tool.Highlight) dc.DrawImage(PreviewBackdrop, new Rect(0, 0, W, H));
                else dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF4, 0xF5, 0xF7)), null, new Rect(0, 0, W, H));
            }
            root.Children.Add(bg);
            var fg = new DrawingVisual { Opacity = a.Opacity };
            using (var dc = fg.RenderOpen()) a.Render(dc, ctx);
            if (a.Shadow && a.SupportsShadow) fg.Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1.5, Opacity = 0.45 };
            root.Children.Add(fg);
            var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            rtb.Freeze();
            return rtb;
        }
    }

    // ===================================================================== Stamps
    public sealed class StampInfo
    {
        public string Id;
        public string Name;
        public bool Tinted;        // badge colour follows the annotation colour
        public string ImagePath;   // custom stamps only
    }

    /// <summary>Built-in vector stamps, text badges, and the user's own image stamps.</summary>
    public static class StampLibrary
    {
        public static string CustomFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapForge", "Stamps");

        static readonly string[] Badges = { "NEW", "TODO", "DONE", "BUG", "DRAFT", "APPROVED", "IMPORTANT", "CONFIDENTIAL" };

        public static readonly StampInfo[] BuiltIn = new[]
        {
            new StampInfo { Id = "check", Name = "Check" },
            new StampInfo { Id = "cross", Name = "Cross" },
            new StampInfo { Id = "warning", Name = "Warning" },
            new StampInfo { Id = "info", Name = "Info" },
            new StampInfo { Id = "question", Name = "Question" },
            new StampInfo { Id = "star", Name = "Star" },
            new StampInfo { Id = "heart", Name = "Heart" },
            new StampInfo { Id = "plus", Name = "Plus" },
            new StampInfo { Id = "minus", Name = "Minus" },
            new StampInfo { Id = "arrowright", Name = "Next" },
            new StampInfo { Id = "cursor", Name = "Mouse pointer" },
            new StampInfo { Id = "click", Name = "Click" },
        }.Concat(Badges.Select(b => new StampInfo { Id = "badge:" + b, Name = b, Tinted = true })).ToArray();

        public static List<StampInfo> All()
        {
            var list = BuiltIn.ToList();
            try
            {
                if (Directory.Exists(CustomFolder))
                    foreach (var f in Directory.GetFiles(CustomFolder).Where(f => new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp" }.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f))
                        list.Add(new StampInfo { Id = "img:" + Path.GetFileName(f), Name = Path.GetFileNameWithoutExtension(f), ImagePath = f });
            }
            catch { }
            return list;
        }

        public static string ImportCustom(string file)
        {
            Directory.CreateDirectory(CustomFolder);
            string name = Path.GetFileName(file), dst = Path.Combine(CustomFolder, name);
            for (int i = 2; File.Exists(dst); i++) dst = Path.Combine(CustomFolder, $"{Path.GetFileNameWithoutExtension(file)} ({i}){Path.GetExtension(file)}");
            File.Copy(file, dst);
            return dst;
        }

        public static bool IsTinted(string id) => id != null && id.StartsWith("badge:");

        /// <summary>Width ÷ height of a stamp.</summary>
        public static double Aspect(string id, string imageData)
        {
            if (IsTinted(id))
            {
                var ft = Annotation.MakeText(id.Substring(6), "Segoe UI", 50, true, Brushes.White, 0, TextAlignment.Left);
                return (ft.WidthIncludingTrailingWhitespace + 46) / 100.0; // text at half the badge height + padding
            }
            if (imageData != null && DecodeImage(imageData) is BitmapSource b && b.PixelHeight > 0) return (double)b.PixelWidth / b.PixelHeight;
            if (id == "cursor") return 0.68;
            return 1.0;
        }

        static readonly Dictionary<int, BitmapSource> _images = new Dictionary<int, BitmapSource>();

        public static BitmapSource DecodeImage(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            int key = base64.Length ^ base64.GetHashCode();
            if (_images.TryGetValue(key, out var hit)) return hit;
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
                bi.EndInit();
                bi.Freeze();
                _images[key] = bi;
                return bi;
            }
            catch { return null; }
        }

        public static string LoadImageData(string path)
        {
            // Normalise to PNG and cap the size so captures stay small.
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            BitmapSource src = bi;
            double s = Math.Min(1.0, 512.0 / Math.Max(bi.PixelWidth, bi.PixelHeight));
            if (s < 1) src = new TransformedBitmap(bi, new ScaleTransform(s, s));
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return Convert.ToBase64String(ms.ToArray());
        }

        static Brush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        static Pen P(Brush b, double t) { var p = new Pen(b, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }

        public static void Draw(DrawingContext dc, string id, Rect box, string tint, string imageData)
        {
            if (box.Width < 1 || box.Height < 1) return;
            if (imageData != null)
            {
                var img = DecodeImage(imageData);
                if (img != null) dc.DrawImage(img, box);
                return;
            }
            if (IsTinted(id))
            {
                string text = id.Substring(6);
                double r = box.Height * 0.22;
                dc.DrawRoundedRectangle(Annotation.BrushOf(tint), P(Brushes.White, Math.Max(1.5, box.Height * 0.06)), box, r, r);
                var ft = Annotation.MakeText(text, "Segoe UI", Math.Max(4, box.Height * 0.5), true, Annotation.Contrast(Annotation.ToColor(tint)), 0, TextAlignment.Left);
                double fit = Math.Min(1.0, (box.Width - box.Height * 0.4) / Math.Max(1, ft.WidthIncludingTrailingWhitespace));
                dc.PushTransform(new ScaleTransform(fit, 1, box.X + box.Width / 2, box.Y));
                dc.DrawText(ft, new Point(box.X + (box.Width - ft.WidthIncludingTrailingWhitespace) / 2, box.Y + (box.Height - ft.Height) / 2));
                dc.Pop();
                return;
            }

            // Vector icons are drawn in a 100×100 space scaled into the box.
            dc.PushTransform(new TranslateTransform(box.X, box.Y));
            dc.PushTransform(new ScaleTransform(box.Width / 100.0, box.Height / 100.0));
            var white = Brushes.White;
            void Circle(string hex) => dc.DrawEllipse(B(hex), P(white, 5), new Point(50, 50), 46, 46);
            Geometry G(string data) => Geometry.Parse(data);
            switch (id)
            {
                case "check": Circle("#FF2E7D32"); dc.DrawGeometry(null, P(white, 11), G("M27,52 L44,68 L74,34")); break;
                case "cross": Circle("#FFC62828"); dc.DrawGeometry(null, P(white, 11), G("M32,32 L68,68 M68,32 L32,68")); break;
                case "plus": Circle("#FF2E7D32"); dc.DrawGeometry(null, P(white, 11), G("M50,26 L50,74 M26,50 L74,50")); break;
                case "minus": Circle("#FFC62828"); dc.DrawGeometry(null, P(white, 11), G("M26,50 L74,50")); break;
                case "arrowright": Circle("#FF1565C0"); dc.DrawGeometry(null, P(white, 11), G("M28,50 L70,50 M52,31 L71,50 L52,69")); break;
                case "info":
                    Circle("#FF1565C0");
                    dc.DrawEllipse(white, null, new Point(50, 28), 7, 7);
                    dc.DrawGeometry(null, P(white, 12), G("M50,45 L50,74"));
                    break;
                case "question":
                    Circle("#FF6A1B9A");
                    dc.DrawGeometry(null, P(white, 10), G("M36,38 C36,22 64,20 64,37 C64,48 50,49 50,60"));
                    dc.DrawEllipse(white, null, new Point(50, 75), 6.5, 6.5);
                    break;
                case "warning":
                    dc.DrawGeometry(B("#FFF9A825"), P(white, 5), G("M50,6 L96,90 L4,90 Z"));
                    dc.DrawGeometry(null, P(B("#FF212121"), 11), G("M50,34 L50,60"));
                    dc.DrawEllipse(B("#FF212121"), null, new Point(50, 75), 6.5, 6.5);
                    break;
                case "star":
                    dc.DrawGeometry(B("#FFFBC02D"), P(B("#FFF57F17"), 4), G("M50,4 L62,37 L97,38 L69,60 L79,94 L50,74 L21,94 L31,60 L3,38 L38,37 Z"));
                    break;
                case "heart":
                    dc.DrawGeometry(B("#FFE53935"), P(white, 4), G("M50,90 C20,68 4,52 4,32 C4,16 16,6 30,6 C40,6 47,12 50,20 C53,12 60,6 70,6 C84,6 96,16 96,32 C96,52 80,68 50,90 Z"));
                    break;
                case "cursor":
                    // Classic pointer: white fill, black outline (aspect 0.68 → drawn in 0..100 x 0..100 stretched)
                    dc.DrawGeometry(white, P(Brushes.Black, 5), G("M8,4 L8,84 L27,66 L41,96 L56,89 L43,60 L70,60 Z"));
                    break;
                case "click":
                    dc.DrawEllipse(null, P(B("#FFE53935"), 5), new Point(50, 50), 44, 44);
                    dc.DrawEllipse(null, P(B("#FFE53935"), 5), new Point(50, 50), 28, 28);
                    dc.DrawEllipse(B("#FFE53935"), null, new Point(50, 50), 11, 11);
                    break;
                default:
                    Circle("#FF757575");
                    break;
            }
            dc.Pop();
            dc.Pop();
        }

        /// <summary>Gallery tile image for a stamp.</summary>
        public static ImageSource Preview(StampInfo s, string tint)
        {
            const int W = 44, H = 44;
            string data = null;
            if (s.ImagePath != null) { try { data = Convert.ToBase64String(File.ReadAllBytes(s.ImagePath)); } catch { } }
            double aspect = Aspect(s.Id, data);
            double w = aspect >= 1 ? W - 4 : (H - 4) * aspect, h = aspect >= 1 ? (W - 4) / aspect : H - 4;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                Draw(dc, s.Id, new Rect((W - w) / 2, (H - h) / 2, w, h), tint, data);
            var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }

    // ===================================================================== Stamp annotation
    public class StampAnnotation : BoxAnnotation
    {
        public string Stamp { get; set; } = "check";
        /// <summary>Base64 PNG for custom image stamps (kept inside the capture so it travels with it).</summary>
        public string ImageData { get; set; }

        public override Tool Kind => Tool.Stamp;
        public override string DisplayName => "Stamp";
        public override bool UsesColor => StampLibrary.IsTinted(Stamp);
        public override string ColorLabel => "Badge color";
        public override bool UsesThickness => false;

        double AspectRatio => StampLibrary.Aspect(Stamp, ImageData);

        public override void CreateDrag(Point s, Point c, bool shift)
        {
            double aspect = AspectRatio;
            double w = Math.Max(Math.Abs(c.X - s.X), Math.Abs(c.Y - s.Y) * aspect);
            double h = w / aspect;
            X1 = s.X; Y1 = s.Y;
            X2 = s.X + (c.X >= s.X ? w : -w);
            Y2 = s.Y + (c.Y >= s.Y ? h : -h);
        }

        public override bool FinishCreate()
        {
            Normalize();
            if (X2 - X1 < 12)
            {
                // A click: centre a default-sized stamp on the point.
                double aspect = AspectRatio;
                double h = StampLibrary.IsTinted(Stamp) ? 46 : 64, w = h * aspect;
                if (ImageData != null) { w = Math.Min(160, 96 * Math.Max(1, aspect)); h = w / aspect; }
                X1 -= w / 2; Y1 -= h / 2; X2 = X1 + w; Y2 = Y1 + h;
            }
            return true;
        }

        public override void Render(DrawingContext dc, RenderCtx ctx) => StampLibrary.Draw(dc, Stamp, Box, Stroke, ImageData);
    }
}
