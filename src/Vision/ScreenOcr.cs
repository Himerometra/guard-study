using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GuardStudy.Vision
{
    public enum OcrMode { SimplifiedChinese, Latin }

    public sealed class OcrWord
    {
        public string Text { get; }
        public NormalizedRegion Bounds { get; }

        internal OcrWord(string text, NormalizedRegion bounds)
        {
            Text = text;
            Bounds = bounds;
        }
    }

    public sealed class OcrLine
    {
        public string Text { get; }
        public NormalizedRegion Bounds { get; }
        public IReadOnlyList<OcrWord> Words { get; }

        internal OcrLine(string text, NormalizedRegion bounds, IReadOnlyList<OcrWord> words)
        {
            Text = text;
            Bounds = bounds;
            Words = words;
        }
    }

    public sealed class OcrResult
    {
        public bool Available { get; }
        public string Diagnostic { get; }
        public string Language { get; }
        public IReadOnlyList<OcrLine> Lines { get; }
        public IReadOnlyList<OcrWord> Words { get; }

        internal OcrResult(string language, IReadOnlyList<OcrLine> lines, string diagnostic = null)
        {
            Available = diagnostic == null;
            Diagnostic = diagnostic ?? "系统离线 OCR · " + language;
            Language = language;
            Lines = lines;
            Words = lines.SelectMany(line => line.Words).ToArray();
        }

        internal static OcrResult Unavailable(string why) => new OcrResult(null, Array.Empty<OcrLine>(), why);
    }

    public sealed class ScreenOcr
    {
        private const int MaxSide = 2200;
        private const int EntryCapacity = 768;
        private const int TextCapacity = 12000;
        private const string NativeLibrary = "GuardStudy.Ocr.dll";

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeEntry
        {
            public int Line, Kind, TextOffset, TextLength;
            public float Left, Top, Width, Height;
        }

        [DllImport(NativeLibrary, CallingConvention = CallingConvention.StdCall)]
        private static extern int ReadScreenText(byte[] bgra, int width, int height, int mode,
            [Out] NativeEntry[] entries, int capacity, [Out] byte[] text, int textCapacity,
            [Out] byte[] language, int languageCapacity, out int count);

        public OcrResult Read(BitmapSource frame, NormalizedRegion region = null,
            OcrMode mode = OcrMode.SimplifiedChinese, double scale = 0)
        {
            if (frame == null) return OcrResult.Unavailable("没有可用的 OCR 画面");
            region = region ?? new NormalizedRegion { Width = 1, Height = 0.28 };
            if (!region.IsValid) return OcrResult.Unavailable("OCR 选区超出客户区");
            if (double.IsNaN(scale) || double.IsInfinity(scale) || scale < 0)
                throw new ArgumentOutOfRangeException(nameof(scale));

            var crop = region.ToPixels(frame.PixelWidth, frame.PixelHeight);
            double preferredScale = crop.Width < 250 ? Math.Max(1, Math.Min(6, 105.0 / crop.Height)) : Math.Max(1, Math.Min(2, 1600.0 / crop.Width));
            double fit = Math.Min(scale == 0 ? preferredScale : scale, (double)MaxSide / Math.Max(crop.Width, crop.Height));
            if (Math.Min(crop.Width, crop.Height) * fit < .5) return OcrResult.Unavailable("OCR 选区太小");
            BitmapSource image = new CroppedBitmap(frame, crop);
            if (Math.Abs(fit - 1) > 0.01) image = new TransformedBitmap(image, new ScaleTransform(fit, fit));
            if (image.Format != PixelFormats.Bgra32)
                image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int width = image.PixelWidth, height = image.PixelHeight;
            if (width <= 0 || height <= 0) return OcrResult.Unavailable("OCR 选区太小");
            int stride = checked(width * 4);
            var pixels = new byte[checked(stride * height)];
            image.CopyPixels(pixels, stride, 0);
            int frameWidth = frame.PixelWidth, frameHeight = frame.PixelHeight;

            // WinRT IAsyncOperation can block in an MTA, including a ThreadPool worker.
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return Task.Run(() => Recognize(pixels, width, height, mode, crop, frameWidth, frameHeight)).GetAwaiter().GetResult();
            return Recognize(pixels, width, height, mode, crop, frameWidth, frameHeight);
        }

        private static OcrResult Recognize(byte[] pixels, int width, int height, OcrMode mode,
            Int32Rect crop, int frameWidth, int frameHeight)
        {
            var entries = new NativeEntry[EntryCapacity];
            var text = new byte[TextCapacity * 2];
            var language = new byte[64];
            int status, count;
            try
            {
                status = ReadScreenText(pixels, width, height, (int)mode, entries, entries.Length,
                    text, TextCapacity, language, language.Length / 2, out count);
            }
            catch (Exception error) when (error is DllNotFoundException || error is EntryPointNotFoundException || error is BadImageFormatException)
            {
                return OcrResult.Unavailable("系统 OCR 组件不可用，请从完整便携目录启动");
            }
            if (status == 1) return OcrResult.Unavailable("Windows 未提供可用的简体中文或英文 OCR 语言");
            if (status < 0 || count < 0 || count > entries.Length)
                return OcrResult.Unavailable("Windows OCR 暂不可用 · 0x" + status.ToString("X8"));

            var words = new Dictionary<int, List<OcrWord>>();
            var lines = new List<OcrLine>();
            foreach (var entry in entries.Take(count))
            {
                if (entry.TextOffset < 0 || entry.TextLength < 0 || entry.TextOffset > TextCapacity - entry.TextLength)
                    return OcrResult.Unavailable("Windows OCR 返回了无效文本");
                var content = Encoding.Unicode.GetString(text, entry.TextOffset * 2, entry.TextLength * 2);
                var bounds = Normalize(entry, width, height, crop, frameWidth, frameHeight);
                if (!words.TryGetValue(entry.Line, out var lineWords)) words[entry.Line] = lineWords = new List<OcrWord>();
                if (entry.Kind == 0)
                    lineWords.Add(new OcrWord(content, bounds));
                else
                    lines.Add(new OcrLine(content, bounds, lineWords.ToArray()));
            }
            return new OcrResult(Encoding.Unicode.GetString(language).TrimEnd('\0'), lines.ToArray());
        }

        private static NormalizedRegion Normalize(NativeEntry entry, int width, int height, Int32Rect crop, int frameWidth, int frameHeight)
        {
            double left = Math.Max(0, Math.Min(width, entry.Left)), top = Math.Max(0, Math.Min(height, entry.Top));
            double right = Math.Max(left, Math.Min(width, entry.Left + entry.Width));
            double bottom = Math.Max(top, Math.Min(height, entry.Top + entry.Height));
            return new NormalizedRegion
            {
                X = (crop.X + left * crop.Width / width) / frameWidth,
                Y = (crop.Y + top * crop.Height / height) / frameHeight,
                Width = (right - left) * crop.Width / width / frameWidth,
                Height = (bottom - top) * crop.Height / height / frameHeight
            };
        }
    }
}
