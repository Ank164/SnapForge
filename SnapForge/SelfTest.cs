using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapForge
{
    /// <summary>Run with: SnapForge.exe --selftest &lt;outDir&gt;. Exercises capture, every annotation, save/load, OCR and renders the UI.</summary>
    public static class SelfTest
    {
        public static async Task<int> Run(string outDir, string only = null)
        {
            // Never touch the user's real files: settings changes stay in memory, and per-user stores go to outDir.
            Settings.ReadOnly = true;
            QuickStyles.FilePath = Path.Combine(outDir, "quickstyles.json");
            StampLibrary.CustomFolder = Path.Combine(outDir, "stamps");
            StartupManager.RunKeyPath = @"Software\SnapForgeSelfTest\Run";
            if (only != null && only.StartsWith("checkicon:"))
            {
                // --selftest <dir> checkicon:<exe>  → asks the Windows shell for the exe's icon at 32 and 256 px.
                Directory.CreateDirectory(outDir);
                var clog = new List<string>();
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(only.Substring(10));
                foreach (uint size in new uint[] { 32, 256 })
                {
                    using var thumb = await file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, size,
                        Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail);
                    var ms = new MemoryStream();
                    using (var st = thumb.AsStreamForRead()) st.CopyTo(ms);
                    ms.Position = 0;
                    var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    var bmp = dec.Frames[0];
                    SavePng(bmp, Path.Combine(outDir, $"exe-icon-{size}.png"));
                    var px = Pixels(bmp);
                    int w = bmp.PixelWidth, h = bmp.PixelHeight;
                    // Sample a point inside the blue square, away from the white brackets and red dot.
                    int sx = (int)(w * 0.5), sy = (int)(h * 0.12);
                    int i = (sy * w + sx) * 4;
                    clog.Add($"shell icon {size}: {w}x{h}, sample at ({sx},{sy}) RGB({px[i + 2]},{px[i + 1]},{px[i]})");
                }
                File.WriteAllLines(Path.Combine(outDir, "selftest.log"), clog);
                return 0;
            }
            if (only == "memory")
            {
                await MemoryTest(outDir);
                return 0;
            }
            if (only == "makeicon")
            {
                // Build tool: --selftest <dir> makeicon  → writes <dir>\SnapForge.ico
                Directory.CreateDirectory(outDir);
                IconFactory.WriteIco(Path.Combine(outDir, "SnapForge.ico"));
                return 0;
            }
            if (only != null && only.StartsWith("smart:"))
            {
                // Diagnostics: overlay smart selection over real app windows (read-only, no input sent).
                Directory.CreateDirectory(outDir);
                var mlog = new List<string>();
                void MLog(string s) { mlog.Add(s); File.WriteAllLines(Path.Combine(outDir, "selftest.log"), mlog); }
                Settings.Load();
                Settings.Current.SmartSelect = true;
                foreach (var name in only.Substring(6).Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var proc = System.Diagnostics.Process.GetProcessesByName(name).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
                    if (proc == null) { MLog($"{name}: no window"); continue; }
                    Native.SetForegroundWindow(proc.MainWindowHandle);
                    await Task.Delay(1000);
                    Native.GetWindowRect(proc.MainWindowHandle, out var wr);
                    int cx = (wr.Left + wr.Right) / 2, cy = wr.Top + (int)((wr.Bottom - wr.Top) * 0.55);
                    var shot = ScreenCapture.CaptureVirtualScreen(false);
                    var ov = new CaptureOverlay(shot, ScreenCapture.EnumerateWindows(), null);
                    ov.Show();
                    await Task.Delay(300);
                    var first = await ov.SmartAtForTest(cx, cy, 0);
                    await Task.Delay(4500);
                    var later = await ov.SmartAtForTest(cx, cy, 0);
                    var up1 = await ov.SmartAtForTest(cx, cy, 1);
                    await ov.SmartAtForTest(cx, cy, 0);
                    await Task.Delay(200);
                    SaveWindow(ov, Path.Combine(outDir, $"smart-{name}.png"), 0.6);
                    ov.Close();
                    string S(Int32Rect? r) => r is Int32Rect x ? $"{x.Width}x{x.Height}" : "none";
                    MLog($"{name}: window {wr.Right - wr.Left}x{wr.Bottom - wr.Top}; hover at page centre → first {S(first)}, after rescans {S(later)}, one wheel step up {S(up1)}");
                }
                MLog("DONE");
                return 0;
            }
            if (only != null && only.StartsWith("scan:"))
            {
                // Diagnostics: --selftest <dir> scan:procA,procB  (read-only: walks window structure, no input)
                Directory.CreateDirectory(outDir);
                var slog = new List<string>();
                void SLog(string s) { slog.Add(s); File.WriteAllLines(Path.Combine(outDir, "selftest.log"), slog); }
                var names = only.Substring(5).Split(',', StringSplitOptions.RemoveEmptyEntries);
                var wins = ScreenCapture.EnumerateWindows();
                var vs = ScreenCapture.VirtualScreen;
                foreach (var name in names)
                {
                    foreach (var p in System.Diagnostics.Process.GetProcessesByName(name).Where(p => p.MainWindowHandle != IntPtr.Zero))
                    {
                        var w = wins.FirstOrDefault(x => x.Handle == p.MainWindowHandle);
                        if (w == null) { SLog($"{name}: main window not visible"); continue; }
                        var abs = new Int32Rect(w.Bounds.X + vs.X, w.Bounds.Y + vs.Y, w.Bounds.Width, w.Bounds.Height);
                        for (int pass = 1; pass <= 2; pass++)
                        {
                            var rects = await Task.Run(() => UiElementCache.Scan(w.Handle, abs));
                            int cx = abs.X + abs.Width / 2, cy = abs.Y + abs.Height / 2;
                            var hit = rects.Where(r => cx >= r.X && cy >= r.Y && cx < r.X + r.Width && cy < r.Y + r.Height)
                                           .OrderBy(r => (long)r.Width * r.Height).FirstOrDefault();
                            SLog($"{name} pass {pass}: {UiElementCache.LastStats}; centre picks {(hit.Width > 0 ? $"{hit.Width}x{hit.Height}" : "nothing (whole window)")} of window {abs.Width}x{abs.Height}");
                            if (pass == 1) await Task.Delay(2000);
                        }
                    }
                }
                SLog("DONE");
                return 0;
            }
            if (only == "features")
            {
                Directory.CreateDirectory(outDir);
                var flog = new List<string>();
                int ff = 0;
                void FLog(string s) { flog.Add(s); File.WriteAllLines(Path.Combine(outDir, "selftest.log"), flog); }
                Settings.Load();
                Settings.Current.LibraryFolder = Path.Combine(outDir, "library");
                try { await FeatureTests(outDir, (ok, what) => { FLog((ok ? "PASS " : "FAIL ") + what); if (!ok) ff++; }, FLog); }
                catch (Exception ex) { FLog("FAIL exception: " + ex); ff++; }
                FLog(ff == 0 ? "ALL PASSED" : $"{ff} FAILURE(S)");
                return ff;
            }
            if (only == "ui")
            {
                Directory.CreateDirectory(outDir);
                var ulog = new List<string>();
                int uf = 0;
                void ULog(string s) { ulog.Add(s); File.WriteAllLines(Path.Combine(outDir, "selftest.log"), ulog); }
                Settings.Load();
                Settings.Current.LibraryFolder = Path.Combine(outDir, "library");
                try { await UiTests(outDir, (ok, what) => { ULog((ok ? "PASS " : "FAIL ") + what); if (!ok) uf++; }, ULog); }
                catch (Exception ex) { ULog("FAIL exception: " + ex); uf++; }
                ULog(uf == 0 ? "ALL PASSED" : $"{uf} FAILURE(S)");
                return uf;
            }
            if (only == "video" || only == "video-noaudio")
            {
                _noAudio = only == "video-noaudio";
                Directory.CreateDirectory(outDir);
                var vlog = new List<string>();
                int vf = 0;
                void VLog(string s) { vlog.Add(s); File.WriteAllLines(Path.Combine(outDir, "selftest.log"), vlog); }
                Settings.Load();
                Settings.Current.LibraryFolder = Path.Combine(outDir, "library");
                try
                {
                    await VideoTests(outDir, (ok, what) => { VLog((ok ? "PASS " : "FAIL ") + what); if (!ok) vf++; }, VLog);
                }
                catch (Exception ex) { VLog("FAIL exception: " + ex); vf++; }
                VLog(vf == 0 ? "ALL PASSED" : $"{vf} FAILURE(S)");
                return vf;
            }
            Directory.CreateDirectory(outDir);
            var log = new List<string>();
            void Log(string s) { log.Add(s); File.WriteAllLines(Path.Combine(outDir, "selftest.log"), log); }
            int failures = 0;
            void Check(bool ok, string what) { Log((ok ? "PASS " : "FAIL ") + what); if (!ok) failures++; }

            try
            {
                Settings.Load();
                Settings.Current.LibraryFolder = Path.Combine(outDir, "library");

                var shot = ScreenCapture.CaptureVirtualScreen(true);
                Check(shot.PixelWidth > 0 && shot.PixelHeight > 0, $"virtual screen capture {shot.PixelWidth}x{shot.PixelHeight}");
                var wins = ScreenCapture.EnumerateWindows();
                Check(wins.Count > 0, $"window enumeration ({wins.Count} windows)");

                // Synthetic "screenshot" with text so OCR & blur have something to chew on
                var baseImg = MakeSample();
                var anns = new List<Annotation>
                {
                    new ArrowAnnotation { X1 = 520, Y1 = 380, X2 = 330, Y2 = 210, Thickness = 6 },
                    new RectAnnotation { X1 = 40, Y1 = 150, X2 = 330, Y2 = 230 },
                    new EllipseAnnotation { X1 = 600, Y1 = 60, X2 = 760, Y2 = 140, Stroke = "#FF1E88E5" },
                    new HighlightAnnotation { X1 = 40, Y1 = 270, X2 = 420, Y2 = 310, Stroke = "#FFFFEB3B", Shadow = false },
                    new BlurAnnotation { X1 = 40, Y1 = 330, X2 = 300, Y2 = 370, Thickness = 10, Shadow = false },
                    new PenAnnotation { Points = new List<double> { 600, 300, 640, 280, 680, 320, 720, 290, 760, 330 }, Stroke = "#FF43A047", Shadow = false },
                    new TextAnnotation { X1 = 440, Y1 = 400, X2 = 780, Y2 = 450, Text = "Click here to start", FontSize = 26, Shadow = false },
                    new CalloutAnnotation { X1 = 560, Y1 = 170, X2 = 790, Y2 = 240, TX = 520, TY = 270, Text = "New feature!", Fill = "#FFFFFFFF", Thickness = 3, FontSize = 20 },
                    new StepAnnotation { CX = 30, CY = 30, Number = 1, FontSize = 20 },
                    new StepAnnotation { CX = 30, CY = 120, Number = 2, FontSize = 20 },
                    new LineAnnotation { X1 = 440, Y1 = 470, X2 = 780, Y2 = 470, Stroke = "#FF8E24AA" },
                };

                var canvas = new AnnotationCanvas();
                canvas.Load(baseImg, anns);
                var flat = canvas.Flatten();
                Check(flat.PixelWidth == baseImg.PixelWidth, "flatten renders at image size");
                SavePng(flat, Path.Combine(outDir, "annotated.png"));

                string path = Library.CreateNew(baseImg);
                Library.Save(path, baseImg, anns, flat);
                var (img2, anns2) = Library.Load(path);
                Check(img2.PixelWidth == baseImg.PixelWidth && img2.PixelHeight == baseImg.PixelHeight, "snapx image round-trip");
                Check(anns2.Count == anns.Count, $"snapx annotation round-trip ({anns2.Count}/{anns.Count})");
                Check(anns2.Select(a => a.GetType()).SequenceEqual(anns.Select(a => a.GetType())), "annotation types preserved");
                Check(anns2.OfType<CalloutAnnotation>().First().Text == "New feature!", "callout text preserved");
                Check(Library.LoadThumbnail(path, 66).PixelHeight == 66, "thumbnail decode");

                // Undo / crop / effects
                canvas.Load(img2, anns2);
                canvas.AddBorder(Colors.Red, 5);
                Check(canvas.Image.PixelWidth == baseImg.PixelWidth + 10, "border effect");
                canvas.Undo();
                Check(canvas.Image.PixelWidth == baseImg.PixelWidth, "undo restores image");
                canvas.AddShadow();
                Check(canvas.Image.PixelWidth == baseImg.PixelWidth + 56, "shadow effect");
                canvas.Undo();

                try
                {
                    string text = await OcrHelper.RecognizeAsync(baseImg);
                    Check(text.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0, $"OCR found text: {text.Replace(Environment.NewLine, " | ")}");
                }
                catch (Exception ex) { Check(false, "OCR: " + ex.Message); }

                // Render real windows
                var editor = new EditorWindow();
                editor.Show();
                editor.OpenDocument(path);
                await Task.Delay(1500);
                SaveWindow(editor, Path.Combine(outDir, "editor.png"));
                editor.Close();

                var launcher = new LauncherWindow();
                launcher.Show();
                await Task.Delay(600);
                SaveWindow(launcher, Path.Combine(outDir, "launcher.png"));
                App.Current.MarkExiting();
                launcher.Close();

                await ScrollTests(outDir, Check, Log);
                await VideoTests(outDir, Check, Log);

                var overlay = new CaptureOverlay(shot, wins);
                overlay.Show();
                await Task.Delay(800);
                SaveWindow(overlay, Path.Combine(outDir, "overlay.png"), 0.35);
                overlay.Close();
            }
            catch (Exception ex)
            {
                Check(false, "exception: " + ex);
            }
            Log(failures == 0 ? "ALL PASSED" : $"{failures} FAILURE(S)");
            return failures;
        }

        static byte[] Pixels(BitmapSource b)
        {
            var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            var px = new byte[c.PixelWidth * c.PixelHeight * 4];
            c.CopyPixels(px, c.PixelWidth * 4, 0);
            return px;
        }

        static BitmapSource RenderBlock(int w, int h, Action<DrawingContext> draw)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) draw(dc);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static async Task ScrollTests(string outDir, Action<bool, string> Check, Action<string> Log)
        {
            // ---- 1. Synthetic: fixed header + footer, moving scrollbar, uneven scroll steps ----
            const int W = 700, H = 500, header = 50, footer = 30, sb = 14, contentH = 3000;
            int view = H - header - footer;
            var content = Pixels(RenderBlock(W, contentH, dc =>
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, contentH));
                for (int i = 0; i * 26 < contentH; i++)
                {
                    if (i % 9 == 8) continue; // blank gaps
                    dc.DrawText(Annotation.MakeText($"Row {i:000}: The quick brown fox jumps over the lazy dog #{i * 7919 % 1000}",
                        "Segoe UI", 15, i % 5 == 0, Brushes.Black, 0, TextAlignment.Left), new Point(12 + (i % 4) * 9, i * 26 + 4));
                }
            }));
            var headerPx = Pixels(RenderBlock(W, header, dc =>
            {
                dc.DrawRectangle(Brushes.SteelBlue, null, new Rect(0, 0, W, header));
                dc.DrawText(Annotation.MakeText("Sticky toolbar", "Segoe UI", 18, true, Brushes.White, 0, TextAlignment.Left), new Point(12, 12));
            }));
            var footerPx = Pixels(RenderBlock(W, footer, dc =>
            {
                dc.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, W, footer));
                dc.DrawText(Annotation.MakeText("Status bar", "Segoe UI", 13, false, Brushes.White, 0, TextAlignment.Left), new Point(12, 6));
            }));
            int stride = W * 4, maxOff = contentH - view;
            byte[] Frame(int off)
            {
                var f = new byte[stride * H];
                Buffer.BlockCopy(headerPx, 0, f, 0, header * stride);
                Buffer.BlockCopy(content, off * stride, f, header * stride, view * stride);
                Buffer.BlockCopy(footerPx, 0, f, (H - footer) * stride, footer * stride);
                int thumbY = header + (int)((view - 60) * (off / (double)maxOff));
                for (int y = header; y < H - footer; y++)
                    for (int x = W - sb; x < W; x++)
                    {
                        int i = (y * W + x) * 4;
                        byte v = (byte)(y >= thumbY && y < thumbY + 60 ? 120 : 230);
                        f[i] = f[i + 1] = f[i + 2] = v; f[i + 3] = 255;
                    }
                return f;
            }
            var st = new Stitcher(Frame(0), W, H);
            int off2 = 0;
            var steps = new[] { 37, 180, 233, 211, 199, 230, 120, 240 };
            int s = 0;
            while (off2 < maxOff)
            {
                off2 = Math.Min(maxOff, off2 + steps[s++ % steps.Length]);
                Check(st.Add(Frame(off2)) == Stitcher.Status.Added, $"synthetic step to offset {off2}");
            }
            Check(st.Add(Frame(off2)) == Stitcher.Status.NoChange, "synthetic end detected");
            var composed = st.Compose();
            SavePng(composed, Path.Combine(outDir, "scroll-synthetic.png"));
            Check(composed.PixelHeight == header + contentH + footer, $"synthetic height {composed.PixelHeight} (expected {header + contentH + footer})");
            Check(composed.PixelWidth == W - sb, $"synthetic scrollbar cropped (width {composed.PixelWidth}, expected {W - sb})");
            if (composed.PixelHeight == header + contentH + footer)
            {
                var got = Pixels(composed);
                int cw = composed.PixelWidth;
                int bad = 0;
                for (int y = 0; y < composed.PixelHeight; y++)
                {
                    byte[] src; int sy;
                    if (y < header) { src = headerPx; sy = y; }
                    else if (y < header + contentH) { src = content; sy = y - header; }
                    else { src = footerPx; sy = y - header - contentH; }
                    for (int x = 0; x < Math.Min(cw, W - sb); x++)
                        if (BitConverter.ToUInt32(got, (y * cw + x) * 4) != BitConverter.ToUInt32(src, (sy * W + x) * 4)) { bad++; break; }
                }
                Check(bad == 0, $"synthetic stitch is pixel-exact ({bad} mismatched rows)");
            }

            // ---- 2. Live: really scroll a window with synthetic wheel input ----
            const int lines = 150;
            var panel = new System.Windows.Controls.StackPanel { Background = Brushes.White };
            for (int i = 1; i <= lines; i++)
                panel.Children.Add(new System.Windows.Controls.TextBlock { Text = $"Line {i} of the scrolling capture test", FontSize = 16, Margin = new Thickness(10, 3, 10, 3), Foreground = Brushes.Black });
            var scroller = new System.Windows.Controls.ScrollViewer { Content = panel, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Visible };
            var win = new Window { Title = "Scroll test", Width = 520, Height = 420, Left = 120, Top = 120, Topmost = true, Content = scroller, WindowStartupLocation = WindowStartupLocation.Manual };
            win.Show();
            win.Activate();
            await Task.Delay(700);
            var tl = scroller.PointToScreen(new Point(0, 0));
            var br = scroller.PointToScreen(new Point(scroller.ActualWidth, scroller.ActualHeight));
            var vs = ScreenCapture.VirtualScreen;
            var rect = new Int32Rect((int)tl.X - vs.X, (int)tl.Y - vs.Y, (int)(br.X - tl.X), (int)(br.Y - tl.Y));
            ScrollingCapture.Debug = m => Log("DEBUG " + m);
            var result = await ScrollingCapture.Run(rect);
            win.Close();
            SavePng(result.Image, Path.Combine(outDir, "scroll-live.png"));
            Log($"INFO live scroll: {result.EndReason}; {result.Frames} frames; {result.Image.PixelWidth}x{result.Image.PixelHeight}");
            Check(result.Frames >= 4 && result.Image.PixelHeight > rect.Height * 3, $"live scroll produced a long image ({result.Image.PixelHeight}px from a {rect.Height}px viewport)");
            try
            {
                var text = await OcrHelper.RecognizeAsync(result.Image);
                var nums = System.Text.RegularExpressions.Regex.Matches(text, @"Line\s+(\d+)\s+of")
                    .Select(m => int.Parse(m.Groups[1].Value)).ToList();
                bool increasing = nums.Zip(nums.Skip(1), (a, b) => b > a).All(x => x);
                Log($"INFO OCR saw {nums.Count} line labels, first {nums.FirstOrDefault()}, last {nums.LastOrDefault()}");
                Check(nums.Count >= lines * 0.9 && increasing && nums.Distinct().Count() == nums.Count && nums.Last() == lines,
                    "live stitch reads Line 1…150 in order with no duplicates (OCR)");
            }
            catch (Exception ex) { Check(false, "live OCR: " + ex.Message); }
        }

        static async Task UiTests(string outDir, Action<bool, string> Check, Action<string> Log)
        {
            // 1. Window that draws its own shadow inside a transparent margin (like the window in the bug report).
            var inner = new System.Windows.Controls.Border
            {
                Margin = new Thickness(24), Background = Brushes.White,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Opacity = 0.6 },
                Child = new System.Windows.Controls.TextBlock { Text = "Custom-frame window", FontSize = 20, Margin = new Thickness(20) }
            };
            var layered = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                Width = 420, Height = 280, Left = 220, Top = 180, Topmost = true, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Content = inner
            };
            layered.Show();
            await Task.Delay(700);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(layered).Handle;
            var info = ScreenCapture.EnumerateWindows().FirstOrDefault(w => w.Handle == hwnd);
            Check(info != null && info.CustomFrame, "custom-frame window detected");
            var tl = inner.PointToScreen(new Point(0, 0));
            var br = inner.PointToScreen(new Point(inner.ActualWidth, inner.ActualHeight));
            var screen = ScreenCapture.CaptureVirtualScreen(false);
            var screenPx = Pixels(screen);
            var ob = ScreenCapture.OpaqueBounds(hwnd, screenPx, screen.PixelWidth, screen.PixelHeight);
            Log($"INFO window rect {info?.Bounds}; opaque {ob}; expected ({tl.X},{tl.Y})-({br.X},{br.Y}); {ScreenCapture.LastTrimInfo}");
            Check(ob is Int32Rect o && Math.Abs(o.X - tl.X) <= 2 && Math.Abs(o.Y - tl.Y) <= 2
                  && Math.Abs(o.X + o.Width - br.X) <= 2 && Math.Abs(o.Y + o.Height - br.Y) <= 2,
                  "transparent shadow margin trimmed to the visible window");
            layered.Close();

            // A normal framed window must not be trimmed.
            var normal = new Window { Width = 400, Height = 260, Left = 240, Top = 200, Topmost = true, Title = "Normal", WindowStartupLocation = WindowStartupLocation.Manual };
            normal.Show();
            await Task.Delay(500);
            var ninfo = ScreenCapture.EnumerateWindows().FirstOrDefault(w => w.Handle == new System.Windows.Interop.WindowInteropHelper(normal).Handle);
            Check(ninfo != null && !ninfo.CustomFrame, "standard window keeps its DWM frame bounds");
            normal.Close();

            // 2. Capture window, all three tabs.
            var launcher = new LauncherWindow();
            launcher.Show();
            for (int tab = 0; tab < 3; tab++)
            {
                (tab == 0 ? launcher.TabAll : tab == 1 ? launcher.TabImage : launcher.TabVideo).IsChecked = true;
                await Task.Delay(400);
                SaveWindow(launcher, Path.Combine(outDir, $"launcher-tab{tab}.png"));
            }
            launcher.TabAll.IsChecked = true;
            App.Current.MarkExiting();
            launcher.Close();

            // 3. All-in-One toolbar after a selection.
            var shot = ScreenCapture.CaptureVirtualScreen(false);
            var overlay = new CaptureOverlay(shot, new List<WindowInfo>(), "x", actionBar: true);
            overlay.Show();
            await Task.Delay(600);
            overlay.ShowActionBarForTest(new Int32Rect(200, 150, 600, 380));
            await Task.Delay(300);
            SaveWindow(overlay, Path.Combine(outDir, "overlay-actionbar.png"), 0.6);
            overlay.Close();

            // 4. Run at startup — exercised against a throwaway key, never the real Run key.
            string realKey = StartupManager.RunKeyPath;
            StartupManager.RunKeyPath = @"Software\SnapForgeSelfTest\Run";
            try
            {
                StartupManager.Set(true);
                bool on = StartupManager.IsEnabled;
                string cmd;
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupManager.RunKeyPath)) cmd = k?.GetValue(StartupManager.ValueName) as string;
                StartupManager.Set(false);
                Check(on && !StartupManager.IsEnabled && cmd != null && cmd.Contains("SnapForge.exe") && cmd.EndsWith("--tray"),
                      $"run-at-startup entry written and removed ({cmd})");
            }
            finally
            {
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\SnapForgeSelfTest", false);
                StartupManager.RunKeyPath = realKey;
            }

            // 5. Hotkey labels / defaults.
            Settings.Current.Hotkeys = new Dictionary<string, HotkeySpec>();
            Check(Hotkeys.Label("capture") == "Print Screen" && Hotkeys.Label("full") == "Ctrl+Shift+Print Screen"
                  && Hotkeys.Label("record") == "Shift+Print Screen" && Hotkeys.Label("pause") == "Shift+F9",
                  $"default hotkeys: {string.Join(", ", Hotkeys.All.Select(a => a.Id + "=" + Hotkeys.Label(a.Id)))}");
            Settings.Current.Hotkeys["capture"] = new HotkeySpec { Mods = Hotkeys.Ctrl | Hotkeys.Alt, Key = "D5" };
            Check(Hotkeys.Label("capture") == "Ctrl+Alt+5", "custom hotkey label " + Hotkeys.Label("capture"));
            Settings.Current.Hotkeys.Clear();

            // 6. Themes, resizable capture window, Preferences.
            foreach (var (theme, name) in new[] { (ThemeManager.Light, "light"), (ThemeManager.Dark, "dark") })
            {
                ThemeManager.Apply(theme);
                Check(ThemeManager.IsDark == (theme == ThemeManager.Dark), $"{name} theme applied");
                var l = new LauncherWindow();
                l.Show();
                l.Width = 644; l.Height = 230;
                await Task.Delay(400);
                SaveWindow(l, Path.Combine(outDir, $"launcher-{name}.png"));
                if (theme == ThemeManager.Dark)
                {
                    l.Width = 470; l.Height = 175;
                    await Task.Delay(300);
                    SaveWindow(l, Path.Combine(outDir, "launcher-small.png"));
                    l.Width = 900; l.Height = 310;
                    await Task.Delay(300);
                    SaveWindow(l, Path.Combine(outDir, "launcher-large.png"));
                }
                l.Close();

                var p = new PreferencesWindow(0);
                p.Show();
                for (int tab = 0; tab < 3; tab++)
                {
                    (tab == 0 ? p.TabGeneral : tab == 1 ? p.TabCapture : p.TabHotkeys).IsChecked = true;
                    await Task.Delay(300);
                    SaveWindow(p, Path.Combine(outDir, $"prefs-{name}-{tab}.png"));
                }
                p.Close();

                if (theme == ThemeManager.Light)
                {
                    var ed = new EditorWindow();
                    ed.Show();
                    var img = Library.CreateNew(MakeSample());
                    ed.OpenDocument(img);
                    await Task.Delay(900);
                    SaveWindow(ed, Path.Combine(outDir, "editor-light.png"), 0.7);
                    ed.Close();
                }
            }
        }

        static async Task FeatureTests(string outDir, Action<bool, string> Check, Action<string> Log)
        {
            Settings.Current.SmartSelect = true;
            Settings.Current.ShowMagnifier = Settings.Current.ShowCrosshair = true;

            // ---- 1. Smart selection: a window with real controls.
            var list = new System.Windows.Controls.ListBox { Width = 160 };
            for (int i = 1; i <= 4; i++) list.Items.Add($"Item {i}");
            var bar = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(6) };
            foreach (var n in new[] { "New", "Open", "Save" }) bar.Children.Add(new System.Windows.Controls.Button { Content = n, Width = 70, Height = 30, Margin = new Thickness(0, 0, 6, 0) });
            var text = new System.Windows.Controls.TextBox { Text = "Document body", AcceptsReturn = true, Margin = new Thickness(6) };
            var dock = new System.Windows.Controls.DockPanel();
            System.Windows.Controls.DockPanel.SetDock(bar, System.Windows.Controls.Dock.Top);
            System.Windows.Controls.DockPanel.SetDock(list, System.Windows.Controls.Dock.Left);
            dock.Children.Add(bar); dock.Children.Add(list); dock.Children.Add(text);
            var win = new Window { Title = "Smart select test", Width = 620, Height = 400, Left = 200, Top = 150, Topmost = true, Content = dock, WindowStartupLocation = WindowStartupLocation.Manual };
            win.Show();
            await Task.Delay(800);

            Int32Rect Abs(FrameworkElement el)
            {
                var a = el.PointToScreen(new Point(0, 0));
                var b = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
                return new Int32Rect((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Round(b.X - a.X), (int)Math.Round(b.Y - a.Y));
            }
            bool Near(Int32Rect? r, Int32Rect e, int tol = 3) => r is Int32Rect x &&
                Math.Abs(x.X - e.X) <= tol && Math.Abs(x.Y - e.Y) <= tol && Math.Abs(x.Width - e.Width) <= tol && Math.Abs(x.Height - e.Height) <= tol;

            var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            var shot = ScreenCapture.CaptureVirtualScreen(false);
            var windows = ScreenCapture.EnumerateWindows();
            var winInfo = windows.First(w => w.Handle == hwnd);
            var vs = ScreenCapture.VirtualScreen;
            var winAbs = new Int32Rect(winInfo.Bounds.X + vs.X, winInfo.Bounds.Y + vs.Y, winInfo.Bounds.Width, winInfo.Bounds.Height);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rects = UiElementCache.Scan(hwnd, winAbs);
            Log($"INFO UI scan found {rects.Count} elements in {sw.ElapsedMilliseconds} ms");
            var listR = Abs(list); var textR = Abs(text); var btnR = Abs((FrameworkElement)bar.Children[1]);
            Check(rects.Any(r => Near(r, listR)) && rects.Any(r => Near(r, textR)) && rects.Any(r => Near(r, btnR)),
                  "UI Automation finds the list, the text box and a toolbar button");

            var overlay = new CaptureOverlay(shot, windows, null);
            overlay.Show();
            await Task.Delay(500);
            var onButton = await overlay.SmartAtForTest(btnR.X + btnR.Width / 2, btnR.Y + btnR.Height / 2, 0);
            Check(Near(onButton, btnR), $"hover over a button selects just the button {onButton}");
            var listBelowItems = await overlay.SmartAtForTest(listR.X + listR.Width / 2, listR.Y + listR.Height - 20, 0);
            Check(Near(listBelowItems, listR), $"hover over the list background selects the list {listBelowItems}");
            var titleBar = await overlay.SmartAtForTest(winAbs.X + winAbs.Width / 2, winAbs.Y + 12, 0);
            Check(Near(titleBar, winAbs, 1), $"hover over the title bar selects the whole window {titleBar}");
            var wheel = await overlay.SmartAtForTest(btnR.X + btnR.Width / 2, btnR.Y + btnR.Height / 2, 99);
            Check(Near(wheel, winAbs, 1), "mouse wheel steps out to the whole window");
            await overlay.SmartAtForTest(listR.X + listR.Width / 2, listR.Y + listR.Height - 20, 0);
            await Task.Delay(200);
            SaveWindow(overlay, Path.Combine(outDir, "smart-select.png"), 0.6);
            overlay.Close();

            Settings.Current.SmartSelect = false;
            var off = new CaptureOverlay(shot, windows, null);
            off.Show();
            await Task.Delay(300);
            var plain = await off.SmartAtForTest(btnR.X + btnR.Width / 2, btnR.Y + btnR.Height / 2, 0);
            Check(Near(plain, winAbs, 1), "with smart selection off, hover selects the whole window");
            off.Close();
            Settings.Current.SmartSelect = true;
            win.Close();

            // ---- 2. Quick Styles.
            QuickStyles.FilePath = Path.Combine(outDir, "quickstyles.json");
            QuickStyles.ResetAllForTest();
            int previews = 0, tools = 0;
            foreach (Tool t in Enum.GetValues(typeof(Tool)))
            {
                var styles = QuickStyles.For(t);
                if (styles.Count == 0) continue;
                tools++;
                foreach (var s in styles) if (QuickStyles.Preview(t, s) is BitmapSource b && b.PixelWidth == 60) previews++;
            }
            Check(tools == 11 && previews == Enum.GetValues(typeof(Tool)).Cast<Tool>().Sum(t => QuickStyles.For(t).Count),
                  $"Quick Style previews render for {tools} tools ({previews} styles)");
            var arrow = new ArrowAnnotation { Stroke = "#FF123456", Thickness = 9, Shadow = false, Opacity = 0.5 };
            QuickStyles.Add(Tool.Arrow, QuickStyle.From(arrow));
            QuickStyles.ResetAllForTest(); // forces a reload from disk
            var reloaded = QuickStyles.For(Tool.Arrow).Last();
            Check(reloaded.Stroke == "#FF123456" && reloaded.Thickness == 9 && !reloaded.Shadow, "saved Quick Style persists to disk");
            var target = new ArrowAnnotation();
            reloaded.ApplyTo(target);
            Check(target.Stroke == "#FF123456" && target.Thickness == 9 && reloaded.Matches(target), "Quick Style applies to an arrow");
            QuickStyles.Remove(Tool.Arrow, reloaded);
            Check(!QuickStyles.For(Tool.Arrow).Any(s => s.Stroke == "#FF123456"), "Quick Style deleted");

            // ---- 3. Stamps.
            StampLibrary.CustomFolder = Path.Combine(outDir, "stamps");
            Directory.CreateDirectory(StampLibrary.CustomFolder);
            var customPng = Path.Combine(outDir, "logo.png");
            SavePng(RenderBlock(80, 40, dc => { dc.DrawRoundedRectangle(Brushes.Teal, null, new Rect(0, 0, 80, 40), 8, 8); dc.DrawText(Annotation.MakeText("LOGO", "Segoe UI", 18, true, Brushes.White, 0, TextAlignment.Left), new Point(14, 8)); }), customPng);
            StampLibrary.ImportCustom(customPng);
            var all = StampLibrary.All();
            Check(all.Count == StampLibrary.BuiltIn.Length + 1 && all.All(s => StampLibrary.Preview(s, "#FFE53935") is BitmapSource),
                  $"{all.Count} stamps render (incl. 1 custom image)");
            var stamps = new List<Annotation>();
            double x0 = 20;
            foreach (var s in all.Take(12))
            {
                var st = new StampAnnotation { Stamp = s.Id, Stroke = "#FFE53935" };
                st.CreateDrag(new Point(x0 + 28, 60), new Point(x0 + 28, 60), false);
                st.FinishCreate();
                stamps.Add(st);
                x0 += 70;
            }
            double bx = 20;
            foreach (var s in all.Skip(12))
            {
                var st = new StampAnnotation { Stamp = s.Id, Stroke = s.Id.Contains("APPROVED") ? "#FF2E7D32" : "#FF1E88E5" };
                if (s.ImagePath != null) st.ImageData = StampLibrary.LoadImageData(s.ImagePath);
                st.CreateDrag(new Point(bx, 120), new Point(bx, 120), false);
                st.FinishCreate();
                st.Offset(new Vector(st.Bounds.Width / 2, 0));
                bx += st.Bounds.Width + 12;
                stamps.Add(st);
            }
            var canvas = new AnnotationCanvas();
            canvas.Load(RenderBlock(900, 170, dc => dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 900, 170))), stamps);
            SavePng(canvas.Flatten(), Path.Combine(outDir, "stamps.png"));
            var sPath = Library.CreateNew(canvas.Image);
            Library.Save(sPath, canvas.Image, stamps, canvas.Flatten());
            var (_, back) = Library.Load(sPath);
            var custom = back.OfType<StampAnnotation>().FirstOrDefault(s => s.ImageData != null);
            Check(back.OfType<StampAnnotation>().Count() == stamps.Count && custom != null && StampLibrary.DecodeImage(custom.ImageData) != null,
                  "stamps (incl. embedded image) survive save and reopen");

            // ---- 4. Editor preferences.
            var big = MakeSample();
            string j50 = Path.Combine(outDir, "q50.jpg"), j95 = Path.Combine(outDir, "q95.jpg");
            Settings.Current.JpegQuality = 50; Library.Export(big, j50);
            Settings.Current.JpegQuality = 95; Library.Export(big, j95);
            Check(new FileInfo(j50).Length < new FileInfo(j95).Length, $"JPEG quality setting applies ({new FileInfo(j50).Length / 1024} KB at 50 vs {new FileInfo(j95).Length / 1024} KB at 95)");

            var ed = new EditorWindow();
            ed.Show();
            ed.OpenDocument(sPath);
            await Task.Delay(700);
            Settings.Current.ShowTray = false;
            ed.ApplyPreferences();
            Check(ed.TrayBar.Visibility == Visibility.Collapsed, "library tray can be hidden");
            Settings.Current.ShowTray = true;
            Settings.Current.DefaultFont = "Georgia";
            ed.ApplyPreferences();
            Check(((TextAnnotation)ed.Board.TemplateFor(Tool.Text)).FontName == "Georgia", "default text font applies to the Text tool");
            ed.Board.Tool = Tool.Arrow;
            ed.RefreshForTest();
            await Task.Delay(400);
            SaveWindow(ed, Path.Combine(outDir, "editor-quickstyles.png"), 0.8);
            ed.Board.Tool = Tool.Stamp;
            ed.RefreshForTest();
            await Task.Delay(400);
            SaveWindow(ed, Path.Combine(outDir, "editor-stamps.png"), 0.8);
            ed.Close();

            var prefs = new PreferencesWindow(2);
            prefs.Show();
            await Task.Delay(400);
            SaveWindow(prefs, Path.Combine(outDir, "prefs-editor.png"));
            prefs.Close();

            await IssueTests(outDir, Check, Log);
        }

        static T FindChild<T>(DependencyObject root, string name) where T : FrameworkElement
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T t && t.Name == name) return t;
                if (FindChild<T>(c, name) is T found) return found;
            }
            return null;
        }

        /// <summary>#3 repeat last capture, #12 delete button on library thumbnails.</summary>
        static async Task IssueTests(string outDir, Action<bool, string> Check, Action<string> Log)
        {
            var s = Settings.Current;
            s.OpenInEditor = false; s.CopyToClipboard = false; s.Effect = 0; s.Share = 0; s.ConfirmDelete = false;

            // ---- #3 Repeat last capture
            Check(Hotkeys.Label("repeat") == "Ctrl+Shift+Alt+Print Screen", "repeat hotkey default " + Hotkeys.Label("repeat"));
            var grid = new System.Windows.Controls.Grid { Width = 300, Height = 200 };
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition());
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition());
            var red = new System.Windows.Controls.Border { Background = Brushes.Red };
            var blue = new System.Windows.Controls.Border { Background = Brushes.Blue };
            System.Windows.Controls.Grid.SetRow(blue, 1);
            grid.Children.Add(red); grid.Children.Add(blue);
            var win = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, Left = 260, Top = 220, Topmost = true, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Content = grid };
            win.Show();
            await Task.Delay(500);
            var tl = grid.PointToScreen(new Point(0, 0));
            var br = grid.PointToScreen(new Point(grid.ActualWidth, grid.ActualHeight));
            var area = new Int32Rect((int)tl.X, (int)tl.Y, (int)(br.X - tl.X), (int)(br.Y - tl.Y));
            s.LastCaptureKind = 0; s.LastCaptureX = area.X; s.LastCaptureY = area.Y; s.LastCaptureWidth = area.Width; s.LastCaptureHeight = area.Height;
            Check(App.CanRepeat(App.LastCaptureArea), "last capture area is repeatable while on screen");

            var before = Library.List().ToList();
            await App.Current.RepeatLastCapture();
            var added = Library.List().Except(before).ToList();
            win.Close();
            Check(added.Count == 1, $"repeat created one new capture ({added.Count})");
            if (added.Count == 1)
            {
                var (img, _) = Library.Load(added[0]);
                var px = Pixels(img);
                (byte r, byte g, byte b) At(int x, int y) { int i = (y * img.PixelWidth + x) * 4; return (px[i + 2], px[i + 1], px[i]); }
                var top = At(5, 5); var bot = At(5, img.PixelHeight - 5);
                Check(img.PixelWidth == area.Width && img.PixelHeight == area.Height && top.r > 200 && top.b < 60 && bot.b > 200 && bot.r < 60,
                      $"repeat captured the same area {img.PixelWidth}x{img.PixelHeight} (top {top}, bottom {bot})");
            }
            var vs = ScreenCapture.VirtualScreen;
            Check(!App.CanRepeat(new Int32Rect(vs.X - 5000, vs.Y, 300, 200)), "an off-screen area is not repeated (falls back to choosing an area)");
            s.LastCaptureKind = -1;
            Check(!App.CanRepeat(new Int32Rect(area.X, area.Y, area.Width, area.Height)), "no previous capture → falls back to choosing an area");

            // ---- #12 Delete button on library thumbnails
            EditorWindow.PermanentDeleteForTests = true;
            var keep = Library.CreateNew(MakeSample());
            var victim = Library.CreateNew(RenderBlock(200, 120, dc => dc.DrawRectangle(Brushes.Orange, null, new Rect(0, 0, 200, 120))));
            var ed = new EditorWindow();
            ed.Show();
            ed.OpenDocument(keep);
            await Task.Delay(600);
            var item = ed.TrayList.Items.OfType<LibraryItem>().First(i => i.Path == victim);
            ed.TrayList.SelectedItem = ed.TrayList.Items.OfType<LibraryItem>().First(i => i.Path == keep);
            await Task.Delay(300);
            var keepContainer = (System.Windows.Controls.ListBoxItem)ed.TrayList.ItemContainerGenerator.ContainerFromItem(ed.TrayList.SelectedItem);
            var x = keepContainer != null ? FindChild<System.Windows.Controls.Button>(keepContainer, "DeleteBtn") : null;
            Check(x != null && x.IsVisible, "✕ delete button shows on the selected thumbnail");
            SaveWindow(ed, Path.Combine(outDir, "tray-delete-button.png"), 0.8);
            int count = ed.TrayList.Items.Count;
            ed.DeleteLibraryItem(item);
            await Task.Delay(300);
            Check(!File.Exists(victim) && ed.TrayList.Items.Count == count - 1 && ed.TrayList.Items.OfType<LibraryItem>().All(i => i.Path != victim),
                  "deleting via the thumbnail removes the file and its thumbnail");
            Check(File.Exists(keep) && ed.Board.Image != null, "the open capture is untouched when another item is deleted");
            ed.Close();
            EditorWindow.PermanentDeleteForTests = false;
        }

        /// <summary>
        /// --selftest &lt;dir&gt; memory : repeats typical activities and records memory after each phase,
        /// both as-is (what the app would sit at) and after a forced full cleanup (what is truly still referenced).
        /// </summary>
        static async Task MemoryTest(string outDir)
        {
            Directory.CreateDirectory(outDir);
            var log = new List<string>();
            void Log(string s) { log.Add(s); File.WriteAllLines(Path.Combine(outDir, "selftest.log"), log); }
            Settings.Load();
            Settings.Current.LibraryFolder = Path.Combine(outDir, "library");
            var s = Settings.Current;
            s.OpenInEditor = false; s.CopyToClipboard = false; s.Effect = 0; s.Share = 0;
            s.RecordMic = false; s.RecordSystemAudio = false; s.VideoFps = 30;
            App.Current.SuppressDialogs = true;
            var proc = System.Diagnostics.Process.GetCurrentProcess();

            string Mem()
            {
                proc.Refresh();
                return $"private {proc.PrivateMemorySize64 / 1048576,4} MB, working set {proc.WorkingSet64 / 1048576,4} MB, .NET heap {GC.GetTotalMemory(false) / 1048576,4} MB";
            }
            // Measures what the app sits at on its own: right after the activity, and after it has been idle long
            // enough for its scheduled cleanup to run (no cleanup is forced here).
            async Task Phase(string name)
            {
                await Task.Delay(300);
                string right = Mem();
                int c0 = App.Current.CleanupCount;
                await Task.Delay(9500);
                Log($"{name,-30} | right after: {right} | after 9.5 s idle: {Mem()} | cleanups ran: {App.Current.CleanupCount - c0}");
            }

            await Phase("start");
            var launcher = new LauncherWindow();
            launcher.Show(); await Task.Delay(400); launcher.Hide();
            await Phase("capture window shown + hidden");

            // Captures through the overlay (the common case).
            var sample = new Window { Width = 600, Height = 400, Left = 200, Top = 150, Topmost = true, Content = new System.Windows.Controls.TextBox { Text = "memory test" } };
            sample.Show();
            await Task.Delay(400);
            for (int round = 1; round <= 3; round++)
            {
                for (int i = 0; i < 10; i++)
                {
                    var shot = ScreenCapture.CaptureVirtualScreen(false);
                    var ov = new CaptureOverlay(shot, ScreenCapture.EnumerateWindows(), null, actionBar: true);
                    ov.Show();
                    await Task.Delay(120);
                    ov.Close();
                    App.Current.HandleCaptureForTest(ScreenCapture.Crop(shot, new Int32Rect(100, 100, 500, 350)));
                }
                await Phase($"10 captures (round {round})");
            }

            // Editor sessions: open, annotate, autosave (flatten), close.
            for (int round = 1; round <= 3; round++)
            {
                for (int i = 0; i < 3; i++)
                {
                    var ed = new EditorWindow();
                    ed.Show();
                    var path = Library.List().First();
                    ed.OpenDocument(path);
                    await Task.Delay(200);
                    for (int k = 0; k < 5; k++)
                    {
                        ed.Board.Annotations.Add(new ArrowAnnotation { X1 = 10 + k * 20, Y1 = 10, X2 = 200, Y2 = 150 });
                        ed.Board.Annotations.Add(new BlurAnnotation { X1 = 50, Y1 = 50, X2 = 250, Y2 = 150, Thickness = 10 });
                        ed.Board.Redraw();
                        ed.Board.NotifyChanged();
                        ed.SaveIfDirty();
                    }
                    ed.Close();
                    await Task.Delay(100);
                }
                await Phase($"3 editor sessions (round {round})");
            }

            // Smart-selection scans of a real window.
            var hwnd = new System.Windows.Interop.WindowInteropHelper(sample).Handle;
            for (int round = 1; round <= 2; round++)
            {
                for (int i = 0; i < 10; i++) UiElementCache.Scan(hwnd, new Int32Rect(200, 150, 600, 400));
                await Phase($"10 UI scans (round {round})");
            }

            // Short recordings.
            for (int round = 1; round <= 2; round++)
            {
                await App.Current.StartRecording(new Int32Rect(200, 150, 600, 400), countdown: false);
                await Task.Delay(2500);
                await App.Current.StopRecording(false, openEditor: false);
                await Phase($"3 s recording (round {round})");
            }
            sample.Close();
            await Phase("idle (end)");
            Log("DONE");
        }

        static bool _noAudio;

        static async Task VideoTests(string outDir, Action<bool, string> Check, Action<string> Log)
        {
            Settings.Current.RecordMic = false;
            Settings.Current.RecordSystemAudio = !_noAudio;
            Settings.Current.VideoFps = 30;
            Settings.Current.OpenInEditor = false;
            App.Current.SuppressDialogs = true;
            VideoRecorder.Debug = m => Log("DEBUG " + m);
            Log($"DEBUG ui thread={Environment.CurrentManagedThreadId}");

            // Test pattern: red top half, blue bottom half, a moving white block and a frame counter.
            var grid = new System.Windows.Controls.Grid { Width = 640, Height = 360 };
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition());
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition());
            var top = new System.Windows.Controls.Border { Background = Brushes.Red };
            var bottom = new System.Windows.Controls.Border { Background = Brushes.Blue };
            System.Windows.Controls.Grid.SetRow(bottom, 1);
            grid.Children.Add(top);
            grid.Children.Add(bottom);
            var block = new System.Windows.Shapes.Rectangle { Width = 60, Height = 60, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Controls.Grid.SetRowSpan(block, 2);
            grid.Children.Add(block);
            var counter = new System.Windows.Controls.TextBlock { FontSize = 40, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Controls.Grid.SetRowSpan(counter, 2);
            grid.Children.Add(counter);
            var win = new Window { Title = "Video test", SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, Left = 160, Top = 140, Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual, Content = grid };
            int tick = 0;
            var anim = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            anim.Tick += (s, e) => { tick++; block.Margin = new Thickness(tick * 7 % 580, 0, 0, 0); counter.Text = tick.ToString(); };
            win.Show();
            anim.Start();
            await Task.Delay(600);

            var tl = grid.PointToScreen(new Point(0, 0));
            var br = grid.PointToScreen(new Point(grid.ActualWidth, grid.ActualHeight));
            var area = new Int32Rect((int)tl.X, (int)tl.Y, (int)(br.X - tl.X), (int)(br.Y - tl.Y));

            await App.Current.StartRecording(area, countdown: false);
            var rec = App.Current.Recorder;
            Check(rec != null, "recording started" + (rec?.Warning != null ? " (warning: " + rec.Warning + ")" : ""));
            if (rec == null) { win.Close(); return; }
            Log($"INFO audio: system={rec.HasSystemAudio} mic={rec.HasMic}");
            await Task.Delay(800);
            if (App.Current.Hud != null) SaveWindow(App.Current.Hud, Path.Combine(outDir, "recording-hud.png"));
            System.Media.SystemSounds.Asterisk.Play();
            await Task.Delay(500);
            rec.Pause();
            await Task.Delay(700); // paused time must not appear in the video
            rec.Resume();
            await Task.Delay(1700);
            string path = await App.Current.StopRecording(false, openEditor: false);
            anim.Stop();
            win.Close();

            Check(path != null && File.Exists(path) && new FileInfo(path).Length > 10_000, $"MP4 written ({(path != null && File.Exists(path) ? new FileInfo(path).Length / 1024 : 0)} KB)");
            if (path == null) { Log("ERROR " + App.Current.LastRecordingError + $" | frames written {rec.FramesWritten}, dropped {rec.FramesDropped}"); return; }
            Log($"INFO frames written {rec.FramesWritten}, dropped {rec.FramesDropped}");
            Check(rec.FramesWritten >= 60, $"enough frames encoded ({rec.FramesWritten} for ~3 s at 30 fps)");

            try
            {
                var dur = await VideoTools.GetDurationAsync(path);
                Check(dur.TotalSeconds > 2.5 && dur.TotalSeconds < 3.6, $"duration {dur.TotalSeconds:0.00}s (≈3.0 s recorded, 0.7 s pause excluded)");
                var prof = await Windows.Media.MediaProperties.MediaEncodingProfile.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
                if (rec.HasAudio)
                    Check(prof.Audio != null && prof.Audio.SampleRate == 48000, $"audio track present ({prof.Audio?.Subtype} {prof.Audio?.SampleRate} Hz {prof.Audio?.ChannelCount} ch)");
                Check(prof.Video?.Subtype == "H264", $"video codec {prof.Video?.Subtype}");

                var frame = await VideoTools.GetFrameAsync(path, TimeSpan.FromSeconds(1));
                SavePng(frame, Path.Combine(outDir, "video-frame.png"));
                var px = Pixels(frame);
                int fw = frame.PixelWidth, fh = frame.PixelHeight;
                (byte r, byte g, byte b) At(int x, int y) { int i = (y * fw + x) * 4; return (px[i + 2], px[i + 1], px[i]); }
                var t = At(8, 8); var bt = At(8, fh - 8);
                Check(fw == (area.Width & ~1) && fh == (area.Height & ~1), $"video size {fw}x{fh}");
                Check(t.r > 180 && t.b < 80 && bt.b > 180 && bt.r < 80, $"video is upright (top {t}, bottom {bt})");

                string trimmed = Path.Combine(outDir, "trimmed.mp4");
                await VideoTools.TrimAsync(path, trimmed, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2.0));
                var tdur = await VideoTools.GetDurationAsync(trimmed);
                Check(Math.Abs(tdur.TotalSeconds - 1.5) < 0.25, $"trim 0.5–2.0 s gives {tdur.TotalSeconds:0.00}s");

                string gif = Path.Combine(outDir, "export.gif");
                await VideoTools.ExportGifAsync(path, gif, TimeSpan.Zero, TimeSpan.FromSeconds(2), 10, 400);
                var bytes = File.ReadAllBytes(gif);
                var dec = new GifBitmapDecoder(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                bool loops = System.Text.Encoding.ASCII.GetString(bytes).Contains("NETSCAPE2.0");
                Check(dec.Frames.Count >= 18 && dec.Frames.Count <= 21 && loops, $"GIF export: {dec.Frames.Count} frames, loops={loops}, {bytes.Length / 1024} KB");
                var md = dec.Frames[1].Metadata as BitmapMetadata;
                var delay = md?.GetQuery("/grctlext/Delay");
                Check(Convert.ToInt32(delay) == 10, $"GIF frame delay {delay} cs (expected 10)");

                Check(Library.LoadThumbnail(path, 66).PixelHeight == 66, "video thumbnail saved");

                var editor = new EditorWindow();
                editor.Show();
                editor.OpenDocument(path);
                await Task.Delay(2000);
                SaveWindow(editor, Path.Combine(outDir, "editor-video.png"));
                editor.Close();
            }
            catch (Exception ex) { Check(false, "video checks: " + ex); }
        }

        static BitmapSource MakeSample()
        {
            const int w = 820, h = 500;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF1, 0xF3, 0xF4)), null, new Rect(0, 0, w, 50));
                void T(string s, double x, double y, double size, bool bold = false) =>
                    dc.DrawText(Annotation.MakeText(s, "Segoe UI", size, bold, Brushes.Black, 0, TextAlignment.Left), new Point(x, y));
                T("Account Settings", 60, 10, 22, true);
                T("Display name: Jordan Example", 60, 170, 18);
                T("Email: jordan@example.com", 50, 335, 18);
                T("Enable two-factor authentication", 50, 275, 18);
                T("Notifications", 600, 85, 18);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8)), null, new Rect(300, 390, 130, 40), 6, 6);
                dc.DrawText(Annotation.MakeText("Save", "Segoe UI", 18, true, Brushes.White, 0, TextAlignment.Left), new Point(343, 398));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static void SavePng(BitmapSource img, string file)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var fs = File.Create(file);
            enc.Save(fs);
        }

        static void SaveWindow(Window w, string file, double scale = 1.0)
        {
            var el = (FrameworkElement)w.Content;
            int pw = (int)Math.Max(1, el.ActualWidth * scale), ph = (int)Math.Max(1, el.ActualHeight * scale);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawRectangle(w.Background, null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
                dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            }
            var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            SavePng(rtb, file);
        }
    }
}
