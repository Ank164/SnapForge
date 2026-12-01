using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapForge
{
    public enum Tool { Select, Arrow, Line, Rectangle, Ellipse, Highlight, Pen, Text, Callout, Step, Blur, Spotlight, Stamp, Crop }

    public sealed class RenderCtx
    {
        public BitmapSource Image;
        public PixelCache Pixels;
        public int Width, Height;
    }

    public interface ITextual
    {
        string Text { get; set; }
        bool Editing { get; set; }
        Rect TextArea { get; }
        Brush TextBrush { get; }
        bool Bold { get; }
        string FontName { get; }
        TextAlignment Align { get; }
        void FitHeight();
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
    [JsonDerivedType(typeof(LineAnnotation), "line")]
    [JsonDerivedType(typeof(ArrowAnnotation), "arrow")]
    [JsonDerivedType(typeof(RectAnnotation), "rect")]
    [JsonDerivedType(typeof(EllipseAnnotation), "ellipse")]
    [JsonDerivedType(typeof(HighlightAnnotation), "highlight")]
    [JsonDerivedType(typeof(BlurAnnotation), "blur")]
    [JsonDerivedType(typeof(SpotlightAnnotation), "spotlight")]
    [JsonDerivedType(typeof(PenAnnotation), "pen")]
    [JsonDerivedType(typeof(TextAnnotation), "text")]
    [JsonDerivedType(typeof(CalloutAnnotation), "callout")]
    [JsonDerivedType(typeof(StepAnnotation), "step")]
    [JsonDerivedType(typeof(StampAnnotation), "stamp")]
    public abstract class Annotation
    {
        public string Stroke { get; set; } = "#FFE53935";
        public string Fill { get; set; } = "#00FFFFFF";
        public double Thickness { get; set; } = 4;
        public double FontSize { get; set; } = 24;
        public double Opacity { get; set; } = 1;
        public bool Shadow { get; set; } = true;

        public abstract Tool Kind { get; }
        public abstract string DisplayName { get; }
        public virtual bool UsesColor => true;
        public virtual bool UsesFill => false;
        public virtual bool UsesThickness => true;
        public virtual bool UsesFont => false;
        public virtual bool SupportsShadow => true;
        public virtual string ColorLabel => "Color";
        public virtual string ThicknessLabel => "Thickness";

        public abstract Rect Bounds { get; }
        public virtual Point[] Handles => Array.Empty<Point>();
        public virtual void MoveHandle(int index, Point p, bool shift) { }
        public abstract void Offset(Vector v);
        public abstract bool HitTest(Point p, double tol);
        public abstract void CreateDrag(Point start, Point current, bool shift);
        public virtual bool FinishCreate() { var b = Bounds; return b.Width >= 4 || b.Height >= 4; }
        public abstract void Render(DrawingContext dc, RenderCtx ctx);
        public virtual Annotation Clone() => (Annotation)MemberwiseClone();

        // ---------- helpers ----------
        static readonly Dictionary<string, SolidColorBrush> _brushes = new Dictionary<string, SolidColorBrush>();

        public static Color ToColor(string hex)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return Colors.Red; }
        }

        public static string ToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

        public static SolidColorBrush BrushOf(string hex)
        {
            hex ??= "#00000000";
            if (!_brushes.TryGetValue(hex, out var b))
            {
                b = new SolidColorBrush(ToColor(hex));
                b.Freeze();
                _brushes[hex] = b;
            }
            return b;
        }

        protected static bool HasAlpha(string hex) => ToColor(hex).A > 0;

        protected Pen MakePen(double? thickness = null)
        {
            var p = new Pen(BrushOf(Stroke), thickness ?? Thickness)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
            };
            p.Freeze();
            return p;
        }

        public static Brush Contrast(Color c)
        {
            double l = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            return l > 0.62 ? Brushes.Black : Brushes.White;
        }

        public static double DistToSeg(Point p, Point a, Point b)
        {
            Vector ab = b - a;
            double len2 = ab.LengthSquared;
            if (len2 < 1e-6) return (p - a).Length;
            double t = Math.Clamp(((p - a) * ab) / len2, 0, 1);
            return (p - (a + ab * t)).Length;
        }

        public static Point Snap45(Point s, Point c)
        {
            Vector v = c - s;
            double step = Math.PI / 4;
            double ang = Math.Round(Math.Atan2(v.Y, v.X) / step) * step;
            return new Point(s.X + Math.Cos(ang) * v.Length, s.Y + Math.Sin(ang) * v.Length);
        }

        public static FormattedText MakeText(string text, string family, double size, bool bold, Brush brush, double maxWidth, TextAlignment align)
        {
            var ft = new FormattedText(text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily(family), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                Math.Max(1, size), brush, 1.0);
            if (maxWidth > 0) ft.MaxTextWidth = Math.Max(1, maxWidth);
            ft.TextAlignment = align;
            return ft;
        }

        public static Dictionary<Tool, Annotation> CreateTemplates() => new Dictionary<Tool, Annotation>
        {
            [Tool.Arrow] = new ArrowAnnotation { Thickness = 6 },
            [Tool.Line] = new LineAnnotation { Thickness = 4 },
            [Tool.Rectangle] = new RectAnnotation { Thickness = 4 },
            [Tool.Ellipse] = new EllipseAnnotation { Thickness = 4 },
            [Tool.Highlight] = new HighlightAnnotation { Stroke = "#FFFFEB3B", Shadow = false },
            [Tool.Pen] = new PenAnnotation { Thickness = 4, Shadow = false },
            [Tool.Text] = new TextAnnotation { FontSize = 28, Shadow = false },
            [Tool.Callout] = new CalloutAnnotation { Thickness = 3, Fill = "#FFFFFFFF", FontSize = 20 },
            [Tool.Step] = new StepAnnotation { FontSize = 22 },
            [Tool.Blur] = new BlurAnnotation { Thickness = 12, Shadow = false },
            [Tool.Spotlight] = new SpotlightAnnotation { Opacity = 0.6, Shadow = false },
            [Tool.Stamp] = new StampAnnotation { Stamp = "check", Stroke = "#FFE53935", Shadow = true },
        };
    }

    // ===================================================================== lines
    public class LineAnnotation : Annotation
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }

        public override Tool Kind => Tool.Line;
        public override string DisplayName => "Line";
        public override Rect Bounds => new Rect(new Point(X1, Y1), new Point(X2, Y2));
        public override Point[] Handles => new[] { new Point(X1, Y1), new Point(X2, Y2) };

        public override void MoveHandle(int i, Point p, bool shift)
        {
            if (i == 0) { if (shift) p = Snap45(new Point(X2, Y2), p); X1 = p.X; Y1 = p.Y; }
            else { if (shift) p = Snap45(new Point(X1, Y1), p); X2 = p.X; Y2 = p.Y; }
        }

        public override void Offset(Vector v) { X1 += v.X; Y1 += v.Y; X2 += v.X; Y2 += v.Y; }
        public override bool HitTest(Point p, double tol) => DistToSeg(p, new Point(X1, Y1), new Point(X2, Y2)) <= tol + Thickness / 2;

        public override void CreateDrag(Point s, Point c, bool shift)
        {
            X1 = s.X; Y1 = s.Y;
            if (shift) c = Snap45(s, c);
            X2 = c.X; Y2 = c.Y;
        }

        public override bool FinishCreate() => Math.Abs(X2 - X1) + Math.Abs(Y2 - Y1) >= 5;
        public override void Render(DrawingContext dc, RenderCtx ctx) => dc.DrawLine(MakePen(), new Point(X1, Y1), new Point(X2, Y2));
    }

    public class ArrowAnnotation : LineAnnotation
    {
        public override Tool Kind => Tool.Arrow;
        public override string DisplayName => "Arrow";
        public override bool HitTest(Point p, double tol) => DistToSeg(p, new Point(X1, Y1), new Point(X2, Y2)) <= tol + Thickness * 1.5;

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            var a = new Point(X1, Y1);
            var b = new Point(X2, Y2);
            Vector v = b - a;
            double len = v.Length;
            if (len < 0.5) return;
            v /= len;
            double head = Math.Max(12, Thickness * 3.2);
            if (head > len * 0.9) head = len * 0.9;
            double hw = head * 0.58;
            Point basePt = b - v * head;
            var perp = new Vector(-v.Y, v.X);
            dc.DrawLine(MakePen(), a, b - v * head * 0.6);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(b, true, true);
                c.LineTo(basePt + perp * hw, true, true);
                c.LineTo(basePt - perp * hw, true, true);
            }
            g.Freeze();
            dc.DrawGeometry(BrushOf(Stroke), MakePen(1), g);
        }
    }

    // ===================================================================== boxes
    public abstract class BoxAnnotation : Annotation
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }

        public Rect Box => new Rect(new Point(X1, Y1), new Point(X2, Y2));
        public override Rect Bounds => Box;

        public override Point[] Handles => new[] { new Point(X1, Y1), new Point(X2, Y1), new Point(X2, Y2), new Point(X1, Y2) };

        public override void MoveHandle(int i, Point p, bool shift)
        {
            switch (i)
            {
                case 0: X1 = p.X; Y1 = p.Y; break;
                case 1: X2 = p.X; Y1 = p.Y; break;
                case 2: X2 = p.X; Y2 = p.Y; break;
                case 3: X1 = p.X; Y2 = p.Y; break;
            }
        }

        public override void Offset(Vector v) { X1 += v.X; Y1 += v.Y; X2 += v.X; Y2 += v.Y; }

        public override void CreateDrag(Point s, Point c, bool shift)
        {
            X1 = s.X; Y1 = s.Y;
            if (shift)
            {
                double d = Math.Max(Math.Abs(c.X - s.X), Math.Abs(c.Y - s.Y));
                c = new Point(s.X + (c.X >= s.X ? d : -d), s.Y + (c.Y >= s.Y ? d : -d));
            }
            X2 = c.X; Y2 = c.Y;
        }

        public void Normalize()
        {
            var b = Box;
            X1 = b.Left; Y1 = b.Top; X2 = b.Right; Y2 = b.Bottom;
        }

        public override bool HitTest(Point p, double tol)
        {
            var b = Box;
            b.Inflate(tol, tol);
            return b.Contains(p);
        }

        protected bool HitOutline(Point p, double tol)
        {
            var outer = Box;
            double t = tol + Thickness / 2;
            outer.Inflate(t, t);
            if (!outer.Contains(p)) return false;
            var inner = Box;
            if (inner.Width > 2 * t && inner.Height > 2 * t) { inner.Inflate(-t, -t); return !inner.Contains(p); }
            return true;
        }
    }

    public class RectAnnotation : BoxAnnotation
    {
        public double Radius { get; set; } = 4;
        public override Tool Kind => Tool.Rectangle;
        public override string DisplayName => "Rectangle";
        public override bool UsesFill => true;
        public override bool HitTest(Point p, double tol) => HasAlpha(Fill) ? base.HitTest(p, tol) : HitOutline(p, tol);
        public override void Render(DrawingContext dc, RenderCtx ctx) =>
            dc.DrawRoundedRectangle(HasAlpha(Fill) ? BrushOf(Fill) : null, MakePen(), Box, Radius, Radius);
    }

    public class EllipseAnnotation : BoxAnnotation
    {
        public override Tool Kind => Tool.Ellipse;
        public override string DisplayName => "Ellipse";
        public override bool UsesFill => true;

        public override bool HitTest(Point p, double tol)
        {
            var b = Box;
            double cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
            double t = tol + Thickness / 2;
            double Norm(double rx, double ry) =>
                rx <= 0 || ry <= 0 ? double.MaxValue : Math.Pow((p.X - cx) / rx, 2) + Math.Pow((p.Y - cy) / ry, 2);
            if (Norm(b.Width / 2 + t, b.Height / 2 + t) > 1) return false;
            if (HasAlpha(Fill)) return true;
            return Norm(b.Width / 2 - t, b.Height / 2 - t) >= 1;
        }

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            var b = Box;
            dc.DrawEllipse(HasAlpha(Fill) ? BrushOf(Fill) : null, MakePen(), new Point(b.X + b.Width / 2, b.Y + b.Height / 2), b.Width / 2, b.Height / 2);
        }
    }

    public class HighlightAnnotation : BoxAnnotation
    {
        public override Tool Kind => Tool.Highlight;
        public override string DisplayName => "Highlight";
        public override bool UsesThickness => false;
        public override bool SupportsShadow => false;
        public override string ColorLabel => "Highlight color";

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            var c = ToColor(Stroke);
            c.A = (byte)(c.A * 0.45);
            var b = new SolidColorBrush(c);
            b.Freeze();
            dc.DrawRectangle(b, null, Box);
        }
    }

    public class BlurAnnotation : BoxAnnotation
    {
        public override Tool Kind => Tool.Blur;
        public override string DisplayName => "Blur";
        public override bool UsesColor => false;
        public override bool SupportsShadow => false;
        public override string ThicknessLabel => "Pixel size";

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            if (ctx.Pixels == null) return;
            var b = Box;
            int x1 = (int)Math.Floor(Math.Clamp(b.Left, 0, ctx.Width));
            int y1 = (int)Math.Floor(Math.Clamp(b.Top, 0, ctx.Height));
            int x2 = (int)Math.Ceiling(Math.Clamp(b.Right, 0, ctx.Width));
            int y2 = (int)Math.Ceiling(Math.Clamp(b.Bottom, 0, ctx.Height));
            if (x2 - x1 < 1 || y2 - y1 < 1) return;
            var img = ctx.Pixels.Pixelate(new Int32Rect(x1, y1, x2 - x1, y2 - y1), Math.Max(2, (int)Math.Round(Thickness)));
            dc.DrawImage(img, new Rect(x1, y1, x2 - x1, y2 - y1));
        }
    }

    public class SpotlightAnnotation : BoxAnnotation
    {
        public override Tool Kind => Tool.Spotlight;
        public override string DisplayName => "Spotlight";
        public override bool UsesColor => false;
        public override bool UsesThickness => false;
        public override bool SupportsShadow => false;

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            var full = new RectangleGeometry(new Rect(-4000, -4000, ctx.Width + 8000, ctx.Height + 8000));
            var hole = new RectangleGeometry(Box, 6, 6);
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, ctx.Width, ctx.Height)));
            dc.DrawGeometry(Brushes.Black, null, new CombinedGeometry(GeometryCombineMode.Exclude, full, hole));
            dc.Pop();
        }
    }

    // ===================================================================== freehand
    public class PenAnnotation : Annotation
    {
        public List<double> Points { get; set; } = new List<double>();

        public override Tool Kind => Tool.Pen;
        public override string DisplayName => "Pen";

        IEnumerable<Point> Pts()
        {
            for (int i = 0; i + 1 < Points.Count; i += 2) yield return new Point(Points[i], Points[i + 1]);
        }

        public override Rect Bounds
        {
            get
            {
                if (Points.Count < 2) return Rect.Empty;
                var pts = Pts().ToList();
                double x1 = pts.Min(p => p.X), y1 = pts.Min(p => p.Y), x2 = pts.Max(p => p.X), y2 = pts.Max(p => p.Y);
                return new Rect(x1, y1, x2 - x1, y2 - y1);
            }
        }

        public override void Offset(Vector v)
        {
            for (int i = 0; i + 1 < Points.Count; i += 2) { Points[i] += v.X; Points[i + 1] += v.Y; }
        }

        public override bool HitTest(Point p, double tol)
        {
            var pts = Pts().ToList();
            for (int i = 1; i < pts.Count; i++)
                if (DistToSeg(p, pts[i - 1], pts[i]) <= tol + Thickness / 2) return true;
            return false;
        }

        public override void CreateDrag(Point s, Point c, bool shift)
        {
            if (Points.Count == 0) { Points.Add(s.X); Points.Add(s.Y); }
            var last = new Point(Points[^2], Points[^1]);
            if ((c - last).Length >= 1.5) { Points.Add(c.X); Points.Add(c.Y); }
        }

        public override bool FinishCreate() => Points.Count >= 4;

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            var pts = Pts().ToList();
            if (pts.Count < 2) return;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(pts[0], false, false);
                c.PolyLineTo(pts.Skip(1).ToList(), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, MakePen(), g);
        }

        public override Annotation Clone()
        {
            var c = (PenAnnotation)base.Clone();
            c.Points = new List<double>(Points);
            return c;
        }
    }

    // ===================================================================== text
    public class TextAnnotation : BoxAnnotation, ITextual
    {
        const double Pad = 6;
        public string Text { get; set; } = "";
        public string FontName { get; set; } = "Segoe UI";
        public bool Bold { get; set; } = true;
        [JsonIgnore] public bool Editing { get; set; }

        public override Tool Kind => Tool.Text;
        public override string DisplayName => "Text";
        public override bool UsesFill => true;
        public override bool UsesThickness => false;
        public override bool UsesFont => true;
        public override string ColorLabel => "Text color";
        public TextAlignment Align => TextAlignment.Left;
        public Brush TextBrush => BrushOf(Stroke);
        public Rect TextArea { get { var b = Box; return new Rect(b.X + Pad, b.Y + Pad, Math.Max(10, b.Width - 2 * Pad), Math.Max(10, b.Height - 2 * Pad)); } }

        public override bool FinishCreate()
        {
            Normalize();
            if (X2 - X1 < 30) X2 = X1 + 280;
            Y2 = Math.Max(Y2, Y1 + FontSize * 1.4 + 2 * Pad);
            return true;
        }

        public void FitHeight()
        {
            Normalize();
            var ft = MakeText(string.IsNullOrEmpty(Text) ? "Ag" : Text + (Text.EndsWith("\n") ? "Ag" : ""), FontName, FontSize, Bold, TextBrush, TextArea.Width, Align);
            double need = ft.Height + 2 * Pad;
            if (Y2 - Y1 < need) Y2 = Y1 + need;
        }

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            if (HasAlpha(Fill)) dc.DrawRoundedRectangle(BrushOf(Fill), null, Box, 4, 4);
            if (Editing || string.IsNullOrEmpty(Text)) return;
            var a = TextArea;
            dc.DrawText(MakeText(Text, FontName, FontSize, Bold, TextBrush, a.Width, Align), a.TopLeft);
        }
    }

    public class CalloutAnnotation : BoxAnnotation, ITextual
    {
        const double Pad = 12;
        public string Text { get; set; } = "";
        public string FontName { get; set; } = "Segoe UI";
        public bool Bold { get; set; } = true;
        public double TX { get; set; }
        public double TY { get; set; }
        [JsonIgnore] public bool Editing { get; set; }

        public override Tool Kind => Tool.Callout;
        public override string DisplayName => "Callout";
        public override bool UsesFill => true;
        public override bool UsesFont => true;
        public override string ColorLabel => "Border color";
        public TextAlignment Align => TextAlignment.Center;

        public Brush TextBrush
        {
            get
            {
                var f = ToColor(Fill);
                return f.A < 60 ? BrushOf(Stroke) : Contrast(f);
            }
        }

        public Rect TextArea { get { var b = Box; return new Rect(b.X + Pad, b.Y + Pad, Math.Max(10, b.Width - 2 * Pad), Math.Max(10, b.Height - 2 * Pad)); } }

        public override Point[] Handles => base.Handles.Append(new Point(TX, TY)).ToArray();

        public override void MoveHandle(int i, Point p, bool shift)
        {
            if (i == 4) { TX = p.X; TY = p.Y; } else base.MoveHandle(i, p, shift);
        }

        public override void Offset(Vector v) { base.Offset(v); TX += v.X; TY += v.Y; }

        public override Rect Bounds
        {
            get { var b = Box; b.Union(new Point(TX, TY)); return b; }
        }

        void DefaultTail()
        {
            var b = Box;
            TX = b.Left + b.Width * 0.22;
            TY = b.Bottom + Math.Clamp(b.Height * 0.7, 30, 70);
        }

        public override void CreateDrag(Point s, Point c, bool shift)
        {
            base.CreateDrag(s, c, shift);
            DefaultTail();
        }

        public override bool FinishCreate()
        {
            Normalize();
            if (X2 - X1 < 40 || Y2 - Y1 < 24) { X2 = X1 + 240; Y2 = Y1 + 80; }
            DefaultTail();
            return true;
        }

        public void FitHeight()
        {
            Normalize();
            var ft = MakeText(string.IsNullOrEmpty(Text) ? "Ag" : Text + (Text.EndsWith("\n") ? "Ag" : ""), FontName, FontSize, Bold, TextBrush, TextArea.Width, Align);
            double need = ft.Height + 2 * Pad;
            if (Y2 - Y1 < need)
            {
                double grow = Y1 + need - Y2;
                Y2 += grow;
                if (TY > Y2 - grow) TY += grow;
            }
        }

        public override bool HitTest(Point p, double tol)
        {
            if (base.HitTest(p, tol)) return true;
            var b = Box;
            return DistToSeg(p, new Point(b.X + b.Width / 2, b.Y + b.Height / 2), new Point(TX, TY)) <= tol + 6;
        }

        public Geometry BuildGeometry()
        {
            var box = Box;
            var c = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            var tail = new Point(TX, TY);
            Vector dir = tail - c;
            if (dir.Length < 1) dir = new Vector(0, 1);
            dir.Normalize();
            var perp = new Vector(-dir.Y, dir.X);
            double w = Math.Max(6, Math.Min(box.Width, box.Height) * 0.18);
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(c + perp * w, true, true);
                g.LineTo(tail, true, true);
                g.LineTo(c - perp * w, true, true);
            }
            var geom = new CombinedGeometry(GeometryCombineMode.Union, new RectangleGeometry(box, 10, 10), tri);
            geom.Freeze();
            return geom;
        }

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            dc.DrawGeometry(HasAlpha(Fill) ? BrushOf(Fill) : null, Thickness > 0 ? MakePen() : null, BuildGeometry());
            if (Editing || string.IsNullOrEmpty(Text)) return;
            var a = TextArea;
            dc.DrawText(MakeText(Text, FontName, FontSize, Bold, TextBrush, a.Width, Align), a.TopLeft);
        }
    }

    // ===================================================================== steps
    public class StepAnnotation : Annotation
    {
        public double CX { get; set; }
        public double CY { get; set; }
        public int Number { get; set; } = 1;

        double R => Math.Max(8, FontSize * 0.85);
        public override Tool Kind => Tool.Step;
        public override string DisplayName => "Step";
        public override bool UsesThickness => false;
        public override bool UsesFont => true;
        public override Rect Bounds => new Rect(CX - R, CY - R, 2 * R, 2 * R);
        public override void Offset(Vector v) { CX += v.X; CY += v.Y; }
        public override bool HitTest(Point p, double tol) => (p - new Point(CX, CY)).Length <= R + tol;
        public override void CreateDrag(Point s, Point c, bool shift) { CX = c.X; CY = c.Y; }
        public override bool FinishCreate() => true;

        public override void Render(DrawingContext dc, RenderCtx ctx)
        {
            var fill = ToColor(Stroke);
            var center = new Point(CX, CY);
            var ring = new Pen(Brushes.White, Math.Max(1.5, R * 0.1));
            ring.Freeze();
            dc.DrawEllipse(BrushOf(Stroke), ring, center, R, R);
            var ft = MakeText(Number.ToString(), "Segoe UI", FontSize, true, Contrast(fill), 0, TextAlignment.Left);
            dc.DrawText(ft, new Point(CX - ft.WidthIncludingTrailingWhitespace / 2, CY - ft.Height / 2));
        }
    }

    // ===================================================================== pixel cache (for blur)
    public sealed class PixelCache
    {
        readonly byte[] _px;
        public readonly int Width, Height;
        readonly Dictionary<(int, int, int, int, int), BitmapSource> _cache = new Dictionary<(int, int, int, int, int), BitmapSource>();

        public PixelCache(BitmapSource src)
        {
            BitmapSource c = src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            Width = c.PixelWidth;
            Height = c.PixelHeight;
            _px = new byte[Width * Height * 4];
            c.CopyPixels(_px, Width * 4, 0);
        }

        public BitmapSource Pixelate(Int32Rect r, int block)
        {
            var key = (r.X, r.Y, r.Width, r.Height, block);
            if (_cache.TryGetValue(key, out var hit)) return hit;
            if (_cache.Count > 64) _cache.Clear();

            var outPx = new byte[r.Width * r.Height * 4];
            // Align blocks to the absolute image grid so moving the region looks stable.
            int startX = r.X - r.X % block, startY = r.Y - r.Y % block;
            for (int by = startY; by < r.Y + r.Height; by += block)
            {
                for (int bx = startX; bx < r.X + r.Width; bx += block)
                {
                    int x0 = Math.Max(bx, r.X), y0 = Math.Max(by, r.Y);
                    int x1 = Math.Min(bx + block, r.X + r.Width), y1 = Math.Min(by + block, r.Y + r.Height);
                    long sb = 0, sg = 0, sr = 0;
                    int n = (x1 - x0) * (y1 - y0);
                    if (n <= 0) continue;
                    for (int y = y0; y < y1; y++)
                    {
                        int si = (y * Width + x0) * 4;
                        for (int x = x0; x < x1; x++, si += 4) { sb += _px[si]; sg += _px[si + 1]; sr += _px[si + 2]; }
                    }
                    byte B = (byte)(sb / n), G = (byte)(sg / n), R = (byte)(sr / n);
                    for (int y = y0; y < y1; y++)
                    {
                        int di = ((y - r.Y) * r.Width + (x0 - r.X)) * 4;
                        for (int x = x0; x < x1; x++, di += 4) { outPx[di] = B; outPx[di + 1] = G; outPx[di + 2] = R; outPx[di + 3] = 255; }
                    }
                }
            }
            var bmp = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgra32, null, outPx, r.Width * 4);
            bmp.Freeze();
            _cache[key] = bmp;
            return bmp;
        }
    }
}
