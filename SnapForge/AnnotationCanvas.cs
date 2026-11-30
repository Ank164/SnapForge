using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SnapForge
{
    /// <summary>
    /// Draws the capture plus its annotation objects. Coordinates are image pixels;
    /// zoom is applied by the host via LayoutTransform.
    /// </summary>
    public sealed class AnnotationCanvas : FrameworkElement
    {
        sealed class Snapshot
        {
            public BitmapSource Image;
            public List<Annotation> Annotations;
        }

        enum DragMode { None, Create, Move, Handle, Crop }

        static readonly DropShadowEffect ShadowFx = MakeShadow();
        static readonly Brush AccentBrush = MakeFrozen(Color.FromRgb(0x3B, 0x82, 0xF6));

        readonly VisualCollection _children;
        readonly DrawingVisual _base = new DrawingVisual();
        readonly ContainerVisual _layer = new ContainerVisual();
        readonly DrawingVisual _overlay = new DrawingVisual();
        readonly Stack<Snapshot> _undo = new Stack<Snapshot>();
        readonly Stack<Snapshot> _redo = new Stack<Snapshot>();
        RenderCtx _ctx = new RenderCtx();

        DragMode _mode;
        Point _start, _last;
        int _handle;
        bool _changed;
        Annotation _creating;
        Annotation _lastModTarget;
        DateTime _lastModTime;
        Tool _tool = Tool.Arrow;
        double _viewScale = 1;

        public BitmapSource Image { get; private set; }
        public List<Annotation> Annotations { get; private set; } = new List<Annotation>();
        public Annotation Selected { get; private set; }
        public Dictionary<Tool, Annotation> Templates { get; } = Annotation.CreateTemplates();
        public Rect? CropRect { get; private set; }
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        public event EventHandler SelectionChanged;
        public event EventHandler DocumentChanged;
        public event Action<Annotation> TextEditRequested;

        public AnnotationCanvas()
        {
            _children = new VisualCollection(this) { _base, _layer, _overlay };
            Focusable = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        public Tool Tool
        {
            get => _tool;
            set { _tool = value; CropRect = null; Select(null); DrawOverlay(); }
        }

        public double ViewScale
        {
            get => _viewScale;
            set
            {
                _viewScale = value;
                RenderOptions.SetBitmapScalingMode(this, value >= 1.5 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
                DrawOverlay();
            }
        }

        public Annotation TemplateFor(Tool t) => Templates.TryGetValue(t, out var a) ? a : null;

        protected override int VisualChildrenCount => _children.Count;
        protected override Visual GetVisualChild(int index) => _children[index];

        protected override Size MeasureOverride(Size availableSize) =>
            Image == null ? new Size(0, 0) : new Size(Image.PixelWidth, Image.PixelHeight);

        protected override void OnRender(DrawingContext dc)
        {
            if (Image != null) dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Image.PixelWidth, Image.PixelHeight));
        }

        // ------------------------------------------------------------------ document
        public void Load(BitmapSource img, List<Annotation> anns)
        {
            Image = img;
            Annotations = anns ?? new List<Annotation>();
            _undo.Clear(); _redo.Clear();
            Selected = null; CropRect = null; _mode = DragMode.None;
            RebuildCtx();
            RenderAll();
            InvalidateMeasure();
            InvalidateVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Clear() => Load(null, new List<Annotation>());

        void RebuildCtx()
        {
            _ctx = Image == null ? new RenderCtx()
                : new RenderCtx { Image = Image, Pixels = new PixelCache(Image), Width = Image.PixelWidth, Height = Image.PixelHeight };
        }

        void SetImage(BitmapSource img)
        {
            Image = img;
            CropRect = null;
            RebuildCtx();
            RenderAll();
            InvalidateMeasure();
            InvalidateVisual();
            Changed();
        }

        public void RenderAll()
        {
            using (var dc = _base.RenderOpen())
                if (Image != null) dc.DrawImage(Image, new Rect(0, 0, Image.PixelWidth, Image.PixelHeight));
            Redraw();
        }

        public void Redraw()
        {
            _layer.Children.Clear();
            if (Image != null)
                foreach (var a in Annotations) _layer.Children.Add(BuildVisual(a));
            DrawOverlay();
        }

        Visual BuildVisual(Annotation a)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) a.Render(dc, _ctx);
            dv.Opacity = Math.Clamp(a.Opacity, 0.05, 1);
            if (a.Shadow && a.SupportsShadow) dv.Effect = ShadowFx;
            return dv;
        }

        public BitmapSource Flatten()
        {
            if (Image == null) return null;
            int w = Image.PixelWidth, h = Image.PixelHeight;
            var root = new ContainerVisual();
            var b = new DrawingVisual();
            using (var dc = b.RenderOpen()) dc.DrawImage(Image, new Rect(0, 0, w, h));
            root.Children.Add(b);
            foreach (var a in Annotations) root.Children.Add(BuildVisual(a));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            rtb.Freeze();
            return rtb;
        }

        void DrawOverlay()
        {
            using var dc = _overlay.RenderOpen();
            if (Image == null) return;
            double s = 1 / Math.Max(0.01, _viewScale);
            int w = Image.PixelWidth, h = Image.PixelHeight;

            if (CropRect is Rect cr)
            {
                var full = new RectangleGeometry(new Rect(0, 0, w, h));
                dc.DrawGeometry(MakeFrozen(Color.FromArgb(150, 0, 0, 0)), null,
                    new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(cr)));
                var p = new Pen(Brushes.White, 1.5 * s) { DashStyle = DashStyles.Dash };
                dc.DrawRectangle(null, p, cr);
                var label = Annotation.MakeText($"{Math.Round(cr.Width)} × {Math.Round(cr.Height)}", "Segoe UI", 12 * s, true, Brushes.White, 0, TextAlignment.Left);
                var lr = new Rect(cr.X, Math.Max(0, cr.Y - label.Height - 6 * s), label.Width + 10 * s, label.Height + 4 * s);
                dc.DrawRoundedRectangle(MakeFrozen(Color.FromArgb(220, 28, 30, 34)), null, lr, 3 * s, 3 * s);
                dc.DrawText(label, new Point(lr.X + 5 * s, lr.Y + 2 * s));
            }

            if (Selected != null && _mode != DragMode.Create)
            {
                if (!(Selected is LineAnnotation))
                {
                    var b = Selected.Bounds;
                    if (!b.IsEmpty)
                    {
                        b.Inflate(4 * s, 4 * s);
                        dc.DrawRectangle(null, new Pen(AccentBrush, 1 * s) { DashStyle = DashStyles.Dash }, b);
                    }
                }
                var hp = new Pen(AccentBrush, 1.5 * s);
                var hs = Selected.Handles;
                for (int i = 0; i < hs.Length; i++)
                {
                    var hpt = hs[i];
                    bool tail = Selected is CalloutAnnotation && i == 4;
                    if (tail) dc.DrawEllipse(Brushes.Gold, hp, hpt, 5.5 * s, 5.5 * s);
                    else dc.DrawRectangle(Brushes.White, hp, new Rect(hpt.X - 4.5 * s, hpt.Y - 4.5 * s, 9 * s, 9 * s));
                }
            }
        }

        // ------------------------------------------------------------------ undo
        Snapshot Take() => new Snapshot { Image = Image, Annotations = Annotations.Select(a => a.Clone()).ToList() };

        public void PushUndo()
        {
            _undo.Push(Take());
            _redo.Clear();
            _lastModTarget = null;
            if (_undo.Count > 150)
            {
                var keep = _undo.Take(100).Reverse().ToList();
                _undo.Clear();
                foreach (var k in keep) _undo.Push(k);
            }
        }

        void DiscardLastUndo() { if (_undo.Count > 0) _undo.Pop(); }

        void Restore(Snapshot s)
        {
            bool imgChanged = !ReferenceEquals(s.Image, Image);
            Image = s.Image;
            Annotations = s.Annotations.Select(a => a.Clone()).ToList();
            Selected = null;
            CropRect = null;
            _lastModTarget = null;
            if (imgChanged) { RebuildCtx(); InvalidateMeasure(); InvalidateVisual(); }
            RenderAll();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            Changed();
        }

        public void Undo() { if (_undo.Count == 0) return; _redo.Push(Take()); Restore(_undo.Pop()); }
        public void Redo() { if (_redo.Count == 0) return; _undo.Push(Take()); Restore(_redo.Pop()); }

        void Changed() => DocumentChanged?.Invoke(this, EventArgs.Empty);
        public void NotifyChanged() => Changed();

        // ------------------------------------------------------------------ editing API
        public void Select(Annotation a)
        {
            if (ReferenceEquals(Selected, a)) { DrawOverlay(); return; }
            Selected = a;
            DrawOverlay();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Applies a property change to the selection; rapid edits (slider drags) share one undo step.</summary>
        public void ModifySelected(Action<Annotation> set)
        {
            if (Selected == null) return;
            if (!ReferenceEquals(_lastModTarget, Selected) || (DateTime.Now - _lastModTime).TotalSeconds > 1.2)
            {
                PushUndo();
                _lastModTarget = Selected;
            }
            _lastModTime = DateTime.Now;
            set(Selected);
            if (Selected is ITextual t) t.FitHeight();
            Redraw();
            Changed();
        }

        public void Remove(Annotation a)
        {
            Annotations.Remove(a);
            if (ReferenceEquals(Selected, a)) Select(null);
            Redraw();
        }

        public void DeleteSelected()
        {
            if (Selected == null) return;
            PushUndo();
            Annotations.Remove(Selected);
            Select(null);
            Redraw();
            Changed();
        }

        public void DuplicateSelected()
        {
            if (Selected == null) return;
            PushUndo();
            var c = Selected.Clone();
            c.Offset(new Vector(16, 16));
            if (c is StepAnnotation st) st.Number = NextStepNumber();
            Annotations.Add(c);
            Select(c);
            Redraw();
            Changed();
        }

        public void Nudge(Vector v)
        {
            if (Selected == null) return;
            ModifySelected(a => a.Offset(v));
        }

        public void BringToFront()
        {
            if (Selected == null) return;
            PushUndo();
            Annotations.Remove(Selected);
            Annotations.Add(Selected);
            Redraw();
            Changed();
        }

        public void SendToBack()
        {
            if (Selected == null) return;
            PushUndo();
            Annotations.Remove(Selected);
            Annotations.Insert(0, Selected);
            Redraw();
            Changed();
        }

        int NextStepNumber() => Annotations.OfType<StepAnnotation>().Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;

        public void CancelCrop() { CropRect = null; DrawOverlay(); }

        public void ApplyCrop()
        {
            if (CropRect is not Rect cr || Image == null) return;
            int x = (int)Math.Round(Math.Max(0, cr.X)), y = (int)Math.Round(Math.Max(0, cr.Y));
            int w = (int)Math.Round(Math.Min(Image.PixelWidth, cr.Right)) - x;
            int h = (int)Math.Round(Math.Min(Image.PixelHeight, cr.Bottom)) - y;
            CropRect = null;
            if (w < 2 || h < 2) { DrawOverlay(); return; }
            PushUndo();
            var cropped = ScreenCapture.Crop(Image, new Int32Rect(x, y, w, h));
            foreach (var a in Annotations) a.Offset(new Vector(-x, -y));
            SetImage(cropped);
        }

        public void AddBorder(Color color, int width)
        {
            if (Image == null) return;
            PushUndo();
            int w = Image.PixelWidth + width * 2, h = Image.PixelHeight + width * 2;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(MakeFrozen(color), null, new Rect(0, 0, w, h));
                dc.DrawImage(Image, new Rect(width, width, Image.PixelWidth, Image.PixelHeight));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            foreach (var a in Annotations) a.Offset(new Vector(width, width));
            SetImage(rtb);
        }

        public void AddShadow()
        {
            if (Image == null) return;
            PushUndo();
            const int m = 28;
            int w = Image.PixelWidth + m * 2, h = Image.PixelHeight + m * 2;
            var root = new ContainerVisual();
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawImage(Image, new Rect(m, m, Image.PixelWidth, Image.PixelHeight));
            dv.Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 7, Direction = 300, Opacity = 0.55, Color = Colors.Black };
            root.Children.Add(dv);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            rtb.Freeze();
            foreach (var a in Annotations) a.Offset(new Vector(m, m));
            SetImage(rtb);
        }

        public void Rotate(bool clockwise)
        {
            if (Image == null) return;
            PushUndo();
            int w = Image.PixelWidth, h = Image.PixelHeight;
            var flat = Flatten();
            var rotated = new TransformedBitmap(flat, new RotateTransform(clockwise ? 90 : -90));
            var wb = new WriteableBitmap(rotated);
            wb.Freeze();
            // Rotation bakes annotations into the image (they can't all rotate as objects).
            Annotations.Clear();
            Selected = null;
            SetImage(wb);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        // ------------------------------------------------------------------ mouse
        Point ClampToImage(Point p) => Image == null ? p
            : new Point(Math.Clamp(p.X, 0, Image.PixelWidth), Math.Clamp(p.Y, 0, Image.PixelHeight));

        Annotation HitAnnotation(Point p)
        {
            double tol = 5 / Math.Max(0.01, _viewScale);
            for (int i = Annotations.Count - 1; i >= 0; i--)
                if (Annotations[i].HitTest(p, tol)) return Annotations[i];
            return null;
        }

        int HitHandle(Point p)
        {
            if (Selected == null) return -1;
            double tol = 8 / Math.Max(0.01, _viewScale);
            var hs = Selected.Handles;
            for (int i = hs.Length - 1; i >= 0; i--)
                if ((hs[i] - p).Length <= tol) return i;
            return -1;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (Image == null) return;
            Focus();
            var p = e.GetPosition(this);
            e.Handled = true;

            if (e.ClickCount == 2)
            {
                if (_tool == Tool.Crop && CropRect is Rect cr0 && cr0.Contains(p)) { ApplyCrop(); return; }
                var hit2 = HitAnnotation(p);
                if (hit2 is ITextual)
                {
                    Select(hit2);
                    PushUndo();
                    TextEditRequested?.Invoke(hit2);
                    return;
                }
            }

            _start = _last = p;
            _changed = false;
            CaptureMouse();

            if (_tool == Tool.Crop)
            {
                _mode = DragMode.Crop;
                CropRect = new Rect(ClampToImage(p), ClampToImage(p));
                DrawOverlay();
                return;
            }

            int h = HitHandle(p);
            if (h >= 0)
            {
                PushUndo();
                _mode = DragMode.Handle;
                _handle = h;
                return;
            }

            var hit = HitAnnotation(p);
            if (hit != null)
            {
                Select(hit);
                PushUndo();
                _mode = DragMode.Move;
                return;
            }

            if (_tool == Tool.Select || !Templates.TryGetValue(_tool, out var tpl))
            {
                Select(null);
                _mode = DragMode.None;
                return;
            }

            PushUndo();
            var a = tpl.Clone();
            if (a is PenAnnotation pen) pen.Points = new List<double>();
            if (a is StepAnnotation step) step.Number = NextStepNumber();
            if (a is ITextual t) t.Text = "";
            var cp = ClampToImage(p);
            a.CreateDrag(cp, cp, false);
            Annotations.Add(a);
            _creating = a;
            Selected = a;
            _mode = DragMode.Create;
            Redraw();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Image == null) return;
            var p = e.GetPosition(this);
            if (!IsMouseCaptured || _mode == DragMode.None)
            {
                UpdateCursor(p);
                return;
            }
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            switch (_mode)
            {
                case DragMode.Move:
                    if (Selected != null) { Selected.Offset(p - _last); _changed = true; }
                    break;
                case DragMode.Handle:
                    if (Selected != null) { Selected.MoveHandle(_handle, p, shift); _changed = true; }
                    break;
                case DragMode.Create:
                    _creating.CreateDrag(_start, ClampToImage(p), shift);
                    _changed = true;
                    break;
                case DragMode.Crop:
                    var a = ClampToImage(_start);
                    var b = ClampToImage(p);
                    if (shift)
                    {
                        double d = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
                        b = ClampToImage(new Point(a.X + (b.X >= a.X ? d : -d), a.Y + (b.Y >= a.Y ? d : -d)));
                    }
                    CropRect = new Rect(a, b);
                    DrawOverlay();
                    _last = p;
                    return;
            }
            _last = p;
            Redraw();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            var mode = _mode;
            _mode = DragMode.None;

            switch (mode)
            {
                case DragMode.Create:
                    var a = _creating;
                    _creating = null;
                    if (!a.FinishCreate())
                    {
                        Annotations.Remove(a);
                        Selected = null;
                        DiscardLastUndo();
                        Redraw();
                        SelectionChanged?.Invoke(this, EventArgs.Empty);
                        return;
                    }
                    Selected = null;
                    Select(a);
                    Redraw();
                    Changed();
                    if (a is ITextual) TextEditRequested?.Invoke(a);
                    return;

                case DragMode.Move:
                case DragMode.Handle:
                    if (!_changed) DiscardLastUndo();
                    else
                    {
                        if (Selected is ITextual t) t.FitHeight();
                        Changed();
                    }
                    Redraw();
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                    return;

                case DragMode.Crop:
                    if (CropRect is Rect cr && (cr.Width < 3 || cr.Height < 3)) CropRect = null;
                    DrawOverlay();
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                    return;
            }
        }

        void UpdateCursor(Point p)
        {
            if (_tool != Tool.Crop && HitHandle(p) >= 0) Cursor = Cursors.Hand;
            else if (_tool != Tool.Crop && HitAnnotation(p) != null) Cursor = Cursors.SizeAll;
            else Cursor = _tool switch { Tool.Select => Cursors.Arrow, Tool.Text => Cursors.IBeam, _ => Cursors.Cross };
        }

        static Brush MakeFrozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        static DropShadowEffect MakeShadow()
        {
            var fx = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 3, Direction = 300, Opacity = 0.45, Color = Colors.Black };
            fx.Freeze();
            return fx;
        }
    }
}
