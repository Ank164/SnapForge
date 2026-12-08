using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapForge
{
    public sealed class Settings
    {
        public bool CopyToClipboard { get; set; } = true;
        public bool OpenInEditor { get; set; } = true;
        public bool IncludeCursor { get; set; }
        public int DelaySeconds { get; set; }
        public int CaptureMode { get; set; }
        /// <summary>0 = All-in-One, 1 = Image, 2 = Video (the capture window's tabs).</summary>
        public int LauncherTab { get; set; }
        /// <summary>Image tab: 0 = region/window, 1 = full screen, 2 = scrolling.</summary>
        public int ImageSelection { get; set; }
        /// <summary>0 = none, 1 = border, 2 = drop shadow, 3 = border + shadow.</summary>
        public int Effect { get; set; }
        /// <summary>0 = none, 1 = save PNG to Desktop, 2 = save PNG to Pictures.</summary>
        public int Share { get; set; }
        /// <summary>Video tab: 0 = region/window, 1 = full screen (monitor under the cursor).</summary>
        public int VideoSelection { get; set; }
        public bool DelayEnabled { get; set; }
        /// <summary>0 = dark, 1 = light, 2 = follow Windows.</summary>
        public int Theme { get; set; }
        public bool ShowMagnifier { get; set; } = true;
        public bool ShowCrosshair { get; set; } = true;
        public bool SmartSelect { get; set; } = true;
        /// <summary>Repeat last capture: -1 = none yet, 0 = image, 1 = scrolling, 2 = video. Area is absolute screen pixels.</summary>
        public int LastCaptureKind { get; set; } = -1;
        public int LastCaptureX { get; set; }
        public int LastCaptureY { get; set; }
        public int LastCaptureWidth { get; set; }
        public int LastCaptureHeight { get; set; }
        // Editor preferences
        public string DefaultSaveFormat { get; set; } = "png";
        public int JpegQuality { get; set; } = 92;
        /// <summary>0 = remember the last Save As folder, 1 = always start in SaveFolder.</summary>
        public int SaveFolderMode { get; set; }
        public string SaveFolder { get; set; }
        public string LastSaveFolder { get; set; }
        /// <summary>0 = fit to window, 1 = actual size.</summary>
        public int DefaultZoom { get; set; }
        public string DefaultFont { get; set; } = "Segoe UI";
        public bool ShowTray { get; set; } = true;
        public bool ConfirmDelete { get; set; } = true;
        public bool HideDuringCapture { get; set; } = true;
        public bool VideoScale1080 { get; set; } = true;
        public bool HardwareEncoding { get; set; }
        public Dictionary<string, HotkeySpec> Hotkeys { get; set; } = new Dictionary<string, HotkeySpec>();
        public double LauncherWidth { get; set; }
        public double LauncherHeight { get; set; }
        public bool VideoCursor { get; set; } = true;
        public bool VideoCountdown { get; set; } = true;
        public bool RecordMic { get; set; }
        public bool RecordSystemAudio { get; set; } = true;
        public int VideoFps { get; set; } = 30;
        public string LibraryFolder { get; set; }

        public static Settings Current { get; private set; } = new Settings();

        static string FilePath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapForge", "settings.json");

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { Current = new Settings(); }
            if (string.IsNullOrWhiteSpace(Current.LibraryFolder))
                Current.LibraryFolder = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SnapForge Library");
        }

        /// <summary>
        /// Set by the self-tests: tests change settings in memory only and must never overwrite the user's real
        /// settings file (they once switched off Preview in Editor / Copy to Clipboard and moved the library).
        /// </summary>
        public static bool ReadOnly { get; set; }

        public static void Save()
        {
            if (ReadOnly) return;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }

    /// <summary>Every capture is stored as a .snapx (zip: original image + editable annotations + flattened preview).</summary>
    public static class Library
    {
        public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { IgnoreReadOnlyProperties = true };

        public static string Folder
        {
            get { Directory.CreateDirectory(Settings.Current.LibraryFolder); return Settings.Current.LibraryFolder; }
        }

        public static IEnumerable<string> List() =>
            Directory.GetFiles(Folder, "*.snapx").Concat(Directory.GetFiles(Folder, "*.mp4")).OrderByDescending(File.GetCreationTime);

        public static bool IsVideo(string path) => System.IO.Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);

        public static string NewVideoPath(string suffix = "")
        {
            string baseName = $"Recording {DateTime.Now:yyyy-MM-dd HH.mm.ss}{suffix}";
            string path = System.IO.Path.Combine(Folder, baseName + ".mp4");
            for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(Folder, $"{baseName} ({i}).mp4");
            return path;
        }

        static string ThumbPath(string videoPath)
        {
            var dir = System.IO.Path.Combine(Folder, ".thumbs");
            if (!Directory.Exists(dir))
            {
                var di = Directory.CreateDirectory(dir);
                di.Attributes |= FileAttributes.Hidden;
            }
            return System.IO.Path.Combine(dir, System.IO.Path.GetFileName(videoPath) + ".png");
        }

        public static void SaveVideoThumbnail(string videoPath, BitmapSource frame)
        {
            try
            {
                var thumb = MakeThumbnail(frame, 132);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(thumb));
                using var fs = File.Create(ThumbPath(videoPath));
                enc.Save(fs);
            }
            catch { }
        }

        public static void DeleteVideoThumbnail(string videoPath)
        {
            try { File.Delete(ThumbPath(videoPath)); } catch { }
        }

        static BitmapSource VideoPlaceholder()
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x35, 0x3C)), null, new Rect(0, 0, 160, 90));
                dc.DrawText(Annotation.MakeText("▶", "Segoe UI Symbol", 30, false, Brushes.White, 0, TextAlignment.Left), new Point(68, 24));
            }
            var rtb = new RenderTargetBitmap(160, 90, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static string CreateNew(BitmapSource img)
        {
            string baseName = $"Capture {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
            string path = System.IO.Path.Combine(Folder, baseName + ".snapx");
            for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(Folder, $"{baseName} ({i}).snapx");
            Save(path, img, new List<Annotation>(), img);
            return path;
        }

        public static void Save(string path, BitmapSource image, List<Annotation> annotations, BitmapSource flattened)
        {
            string tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WritePng(zip, "image.png", image);
                WritePng(zip, "flattened.png", flattened ?? image);
                var entry = zip.CreateEntry("annotations.json", CompressionLevel.Optimal);
                using (var s = entry.Open()) JsonSerializer.Serialize(s, annotations, JsonOptions);
                var meta = zip.CreateEntry("meta.json");
                using (var s = meta.Open()) JsonSerializer.Serialize(s, new { version = 1, app = "SnapForge" });
            }
            File.Move(tmp, path, true);
        }

        public static (BitmapSource image, List<Annotation> annotations) Load(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            var img = ReadPng(zip.GetEntry("image.png"), 0);
            var anns = new List<Annotation>();
            var je = zip.GetEntry("annotations.json");
            if (je != null)
            {
                using var s = je.Open();
                anns = JsonSerializer.Deserialize<List<Annotation>>(s, JsonOptions) ?? new List<Annotation>();
            }
            return (img, anns);
        }

        public static BitmapSource LoadThumbnail(string path, int height)
        {
            if (IsVideo(path))
            {
                var tp = ThumbPath(path);
                if (!File.Exists(tp)) return VideoPlaceholder();
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                if (height > 0) bi.DecodePixelHeight = height;
                bi.UriSource = new Uri(tp);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            using var zip = ZipFile.OpenRead(path);
            return ReadPng(zip.GetEntry("flattened.png") ?? zip.GetEntry("image.png"), height);
        }

        public static BitmapSource MakeThumbnail(BitmapSource src, int height)
        {
            double s = Math.Min(1.0, (double)height / src.PixelHeight);
            var t = new TransformedBitmap(src, new ScaleTransform(s, s));
            var wb = new WriteableBitmap(t);
            wb.Freeze();
            return wb;
        }

        static void WritePng(ZipArchive zip, string name, BitmapSource img)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            using var s = entry.Open();
            ms.Position = 0;
            ms.CopyTo(s);
        }

        static BitmapSource ReadPng(ZipArchiveEntry entry, int decodeHeight)
        {
            var ms = new MemoryStream();
            using (var s = entry.Open()) s.CopyTo(ms);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile;
            if (decodeHeight > 0) bi.DecodePixelHeight = decodeHeight;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }

        public static BitmapSource ImportImage(string file)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.UriSource = new Uri(file);
            bi.EndInit();
            var conv = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
            var px = new byte[conv.PixelWidth * conv.PixelHeight * 4];
            conv.CopyPixels(px, conv.PixelWidth * 4, 0);
            var result = BitmapSource.Create(conv.PixelWidth, conv.PixelHeight, 96, 96, PixelFormats.Bgra32, null, px, conv.PixelWidth * 4);
            result.Freeze();
            return result;
        }

        public static void Export(BitmapSource img, string file)
        {
            string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
            BitmapEncoder enc = ext switch
            {
                ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = Math.Clamp(Settings.Current.JpegQuality, 10, 100) },
                ".bmp" => new BmpBitmapEncoder(),
                ".gif" => new GifBitmapEncoder(),
                ".tif" or ".tiff" => new TiffBitmapEncoder(),
                _ => new PngBitmapEncoder()
            };
            BitmapSource src = img;
            if (enc is JpegBitmapEncoder || enc is BmpBitmapEncoder) src = OnWhite(img);
            enc.Frames.Add(BitmapFrame.Create(src));
            using var fs = File.Create(file);
            enc.Save(fs);
        }

        static BitmapSource OnWhite(BitmapSource img)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var r = new Rect(0, 0, img.PixelWidth, img.PixelHeight);
                dc.DrawRectangle(Brushes.White, null, r);
                dc.DrawImage(img, r);
            }
            var rtb = new RenderTargetBitmap(img.PixelWidth, img.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }

    public sealed class LibraryItem : INotifyPropertyChanged
    {
        BitmapSource _thumb;
        public LibraryItem(string path, BitmapSource thumb) { Path = path; _thumb = thumb; }
        public string Path { get; }
        public string Title => System.IO.Path.GetFileNameWithoutExtension(Path);
        public bool IsVideo => Library.IsVideo(Path);
        public BitmapSource Thumb
        {
            get => _thumb;
            set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb))); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public static class ClipboardHelper
    {
        public static bool SetImage(BitmapSource img)
        {
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    var data = new DataObject();
                    data.SetImage(img);
                    var ms = new MemoryStream();
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(img));
                    enc.Save(ms);
                    data.SetData("PNG", ms, false);
                    Clipboard.SetDataObject(data, true);
                    return true;
                }
                catch (COMException) { Thread.Sleep(80); }
                catch (ExternalException) { Thread.Sleep(80); }
            }
            return false;
        }

        public static bool SetText(string text)
        {
            for (int i = 0; i < 6; i++)
            {
                try { Clipboard.SetText(text); return true; }
                catch (COMException) { Thread.Sleep(80); }
                catch (ExternalException) { Thread.Sleep(80); }
            }
            return false;
        }
    }

    public static class IconFactory
    {
        public static BitmapSource WindowIcon { get; } = Render(64);

        /// <summary>Writes a multi-size .ico (PNG-compressed frames) of the logo — used to build SnapForge.ico.</summary>
        public static void WriteIco(string path, params int[] sizes)
        {
            if (sizes.Length == 0) sizes = new[] { 16, 20, 24, 32, 40, 48, 64, 256 };
            var frames = new List<byte[]>();
            foreach (var s in sizes)
            {
                var src = new FormatConvertedBitmap(Render(s), PixelFormats.Bgra32, null, 0);
                if (s >= 256)
                {
                    // Large frame: PNG-compressed (the standard for 256 px).
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(src));
                    using var ms = new MemoryStream();
                    enc.Save(ms);
                    frames.Add(ms.ToArray());
                    continue;
                }
                // Small frames: classic 32-bit DIB (bottom-up BGRA + empty 1-bit AND mask) for widest compatibility.
                var px = new byte[s * s * 4];
                src.CopyPixels(px, s * 4, 0);
                int maskStride = ((s + 31) / 32) * 4;
                using var dib = new MemoryStream();
                using (var bw = new BinaryWriter(dib, System.Text.Encoding.UTF8, true))
                {
                    bw.Write(40); bw.Write(s); bw.Write(s * 2); bw.Write((short)1); bw.Write((short)32);
                    bw.Write(0); bw.Write(s * s * 4 + maskStride * s); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
                    for (int y = s - 1; y >= 0; y--) bw.Write(px, y * s * 4, s * 4);
                    bw.Write(new byte[maskStride * s]);
                }
                frames.Add(dib.ToArray());
            }
            using var fs = File.Create(path);
            using var w = new BinaryWriter(fs);
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); // ICONDIR
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)                               // ICONDIRENTRY
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var f in frames) w.Write(f);
        }

        static BitmapSource Render(int size)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                double s = size / 32.0;
                dc.PushTransform(new ScaleTransform(s, s));
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), null, new Rect(1, 1, 30, 30), 7, 7);
                var pen = new Pen(Brushes.White, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                void Corner(double x, double y, double dx, double dy)
                {
                    dc.DrawLine(pen, new Point(x, y), new Point(x + dx, y));
                    dc.DrawLine(pen, new Point(x, y), new Point(x, y + dy));
                }
                Corner(7, 7, 5, 5); Corner(25, 7, -5, 5); Corner(7, 25, 5, -5); Corner(25, 25, -5, -5);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), null, new Point(16, 16), 4.5, 4.5);
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static System.Drawing.Icon CreateTrayIcon()
        {
            const int w = 32;
            var conv = new FormatConvertedBitmap(Render(w), PixelFormats.Bgra32, null, 0);
            var px = new byte[w * w * 4];
            conv.CopyPixels(px, w * 4, 0);
            using var bmp = new System.Drawing.Bitmap(w, w, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, w), System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            Marshal.Copy(px, 0, data.Scan0, px.Length);
            bmp.UnlockBits(data);
            return System.Drawing.Icon.FromHandle(bmp.GetHicon());
        }
    }

    public static class Countdown
    {
        public static async Task Run(int seconds)
        {
            var tb = new TextBlock
            {
                FontSize = 64, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                Topmost = true, ShowInTaskbar = false, ShowActivated = false, Width = 140, Height = 140,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, IsHitTestVisible = false,
                Content = new Border { CornerRadius = new CornerRadius(70), Background = new SolidColorBrush(Color.FromArgb(210, 20, 22, 26)), Child = tb }
            };
            w.Show();
            for (int i = seconds; i > 0; i--)
            {
                tb.Text = i.ToString();
                await Task.Delay(1000);
            }
            w.Close();
            await Task.Delay(150);
        }
    }
}
