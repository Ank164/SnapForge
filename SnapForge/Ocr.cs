using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace SnapForge
{
    /// <summary>"Grab Text" — uses the OCR engine built into Windows 10/11.</summary>
    public static class OcrHelper
    {
        public static async Task<string> RecognizeAsync(BitmapSource src)
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? throw new InvalidOperationException("No Windows OCR language pack is installed.");

            // Small UI text recognises much better when upscaled.
            double scale = src.PixelHeight < 900 && src.PixelWidth < 2000 ? 2.0 : 1.0;
            double maxDim = OcrEngine.MaxImageDimension;
            scale = Math.Min(scale, maxDim / Math.Max(src.PixelWidth, src.PixelHeight));
            BitmapSource scaled = Math.Abs(scale - 1) > 0.01 ? new TransformedBitmap(src, new ScaleTransform(scale, scale)) : src;
            var conv = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            var px = new byte[w * h * 4];
            conv.CopyPixels(px, w * 4, 0);

            using var sb = SoftwareBitmap.CreateCopyFromBuffer(px.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
            var result = await engine.RecognizeAsync(sb);
            return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
        }
    }
}
