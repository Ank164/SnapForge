using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SnapForge
{
    /// <summary>Frame extraction, trimming and GIF export for recorded MP4s (Windows.Media.Editing).</summary>
    public static class VideoTools
    {
        static async Task<(MediaComposition comp, MediaClip clip)> OpenAsync(string path)
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var clip = await MediaClip.CreateFromFileAsync(file);
            var comp = new MediaComposition();
            comp.Clips.Add(clip);
            return (comp, clip);
        }

        public static async Task<TimeSpan> GetDurationAsync(string path) => (await OpenAsync(path)).clip.OriginalDuration;

        public static async Task<BitmapSource> GetFrameAsync(string path, TimeSpan at, int maxHeight = 0)
        {
            var (comp, clip) = await OpenAsync(path);
            var props = clip.GetVideoEncodingProperties();
            int w = (int)props.Width, h = (int)props.Height;
            if (maxHeight > 0 && h > maxHeight) { w = (int)Math.Round(w * (double)maxHeight / h); h = maxHeight; }
            var max = clip.OriginalDuration - TimeSpan.FromMilliseconds(1);
            if (at > max) at = max;
            if (at < TimeSpan.Zero) at = TimeSpan.Zero;
            var img = await comp.GetThumbnailAsync(at, w, h, VideoFramePrecision.NearestFrame);
            return Decode(img);
        }

        static BitmapSource Decode(IRandomAccessStream img)
        {
            using var s = img.AsStreamForRead();
            var ms = new MemoryStream();
            s.CopyTo(ms);
            ms.Position = 0;
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var conv = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
            var px = new byte[conv.PixelWidth * conv.PixelHeight * 4];
            conv.CopyPixels(px, conv.PixelWidth * 4, 0);
            var bmp = BitmapSource.Create(conv.PixelWidth, conv.PixelHeight, 96, 96, PixelFormats.Bgra32, null, px, conv.PixelWidth * 4);
            bmp.Freeze();
            return bmp;
        }

        public static async Task TrimAsync(string src, string dst, TimeSpan start, TimeSpan end)
        {
            var srcFile = await StorageFile.GetFileFromPathAsync(src);
            File.Create(dst).Dispose();
            var dstFile = await StorageFile.GetFileFromPathAsync(dst);
            var profile = await MediaEncodingProfile.CreateFromFileAsync(srcFile);
            // Software encoding: MediaComposition's renderer always uses the GPU encoder, which stalls on some systems.
            var transcoder = new Windows.Media.Transcoding.MediaTranscoder
            {
                HardwareAccelerationEnabled = VideoRecorder.HardwareEncoding,
                TrimStartTime = start < TimeSpan.Zero ? TimeSpan.Zero : start,
                TrimStopTime = end
            };
            var prep = await transcoder.PrepareFileTranscodeAsync(srcFile, dstFile, profile);
            if (!prep.CanTranscode) throw new InvalidOperationException("Trimming failed: " + prep.FailureReason);
            var job = prep.TranscodeAsync().AsTask();
            if (await Task.WhenAny(job, Task.Delay(TimeSpan.FromMinutes(10))) != job) throw new TimeoutException("Trimming took too long.");
            await job;
        }

        public static async Task ExportGifAsync(string src, string dst, TimeSpan start, TimeSpan end, int fps, int maxWidth, IProgress<double> progress = null)
        {
            var (comp, clip) = await OpenAsync(src);
            var props = clip.GetVideoEncodingProperties();
            int w = (int)props.Width, h = (int)props.Height;
            if (w > maxWidth) { h = (int)Math.Round(h * (double)maxWidth / w); w = maxWidth; }
            if (end > clip.OriginalDuration) end = clip.OriginalDuration;

            var times = new List<TimeSpan>();
            for (double t = start.TotalSeconds; t < end.TotalSeconds && times.Count < 900; t += 1.0 / fps)
                times.Add(TimeSpan.FromSeconds(t));
            if (times.Count == 0) times.Add(start);

            var frames = new List<BitmapSource>();
            for (int i = 0; i < times.Count; i += 20)
            {
                var chunk = times.Skip(i).Take(20).ToList();
                var imgs = await comp.GetThumbnailsAsync(chunk, w, h, VideoFramePrecision.NearestFrame);
                foreach (var img in imgs) frames.Add(Decode(img));
                progress?.Report(0.8 * Math.Min(1.0, (i + chunk.Count) / (double)times.Count));
            }
            await Task.Run(() => GifWriter.Write(dst, frames, (int)Math.Round(100.0 / fps)));
            progress?.Report(1.0);
        }
    }

    /// <summary>Animated GIF via WPF's encoder, patched with frame delays and a loop-forever extension.</summary>
    public static class GifWriter
    {
        public static void Write(string path, IList<BitmapSource> frames, int delayCs)
        {
            var enc = new GifBitmapEncoder();
            foreach (var f in frames)
            {
                // Per-frame optimised palette (WPF's default is a fixed web palette).
                var palette = new BitmapPalette(f, 256);
                var indexed = new FormatConvertedBitmap(f, PixelFormats.Indexed8, palette, 0);
                enc.Frames.Add(BitmapFrame.Create(indexed));
            }
            using var ms = new MemoryStream();
            enc.Save(ms);
            File.WriteAllBytes(path, Patch(ms.ToArray(), Math.Max(2, delayCs)));
        }

        static byte[] Patch(byte[] g, int delay)
        {
            var o = new MemoryStream();
            int p = 13;
            o.Write(g, 0, 13); // header + logical screen descriptor
            byte flags = g[10];
            if ((flags & 0x80) != 0) { int sz = 3 * (1 << ((flags & 7) + 1)); o.Write(g, p, sz); p += sz; }

            o.Write(new byte[] { 0x21, 0xFF, 0x0B });
            o.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            o.Write(new byte[] { 3, 1, 0, 0, 0 }); // loop forever

            byte[] Gce() => new byte[] { 0x21, 0xF9, 0x04, 0x04, (byte)delay, (byte)(delay >> 8), 0x00, 0x00 };
            bool haveGce = false;
            while (p < g.Length)
            {
                byte b = g[p];
                if (b == 0x21 && p + 1 < g.Length)
                {
                    byte label = g[p + 1];
                    int q = p + 2;
                    while (q < g.Length && g[q] != 0) q += g[q] + 1;
                    q++;
                    if (label == 0xF9) { o.Write(Gce()); haveGce = true; }
                    else if (!(label == 0xFF && q - p > 13 && Encoding.ASCII.GetString(g, p + 3, 8) == "NETSCAPE")) o.Write(g, p, q - p);
                    p = q;
                }
                else if (b == 0x2C)
                {
                    if (!haveGce) o.Write(Gce());
                    haveGce = false;
                    int q = p + 10;
                    byte lf = g[p + 9];
                    if ((lf & 0x80) != 0) q += 3 * (1 << ((lf & 7) + 1));
                    q++; // LZW minimum code size
                    while (q < g.Length && g[q] != 0) q += g[q] + 1;
                    q++;
                    o.Write(g, p, Math.Min(q, g.Length) - p);
                    p = q;
                }
                else if (b == 0x3B) break;
                else p++;
            }
            o.WriteByte(0x3B);
            return o.ToArray();
        }
    }
}
