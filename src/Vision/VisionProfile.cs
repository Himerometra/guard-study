using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GuardStudy.Vision
{
    public enum CalibrationRole { Battle, Rest, Setup, Results, Self, OtherPlayer, MatchStart, RoundStart, Round, Leak, TopBar }
    public enum InkColor { Light, Dark, Red }

    [DataContract]
    public sealed class NormalizedRegion
    {
        [DataMember] public double X { get; set; }
        [DataMember] public double Y { get; set; }
        [DataMember] public double Width { get; set; }
        [DataMember] public double Height { get; set; }
        public double Bottom => Y + Height;
        public bool IsValid => X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1.000001 && Bottom <= 1.000001;
        public bool Overlaps(NormalizedRegion other) =>
            X < other.X + other.Width && X + Width > other.X && Y < other.Bottom && Bottom > other.Y;
        public bool Contains(NormalizedRegion other) =>
            other.X >= X && other.Y >= Y && other.X + other.Width <= X + Width + 0.000001 &&
            other.Bottom <= Bottom + 0.000001;
        public Int32Rect ToPixels(int width, int height)
        {
            int left = Math.Min(width - 1, (int)Math.Round(X * width));
            int top = Math.Min(height - 1, (int)Math.Round(Y * height));
            int right = Math.Min(width, Math.Max(left + 1, (int)Math.Round((X + Width) * width)));
            int bottom = Math.Min(height, Math.Max(top + 1, (int)Math.Round(Bottom * height)));
            return new Int32Rect(left, top, right - left, bottom - top);
        }
    }

    [DataContract]
    public sealed class MarkerTemplate
    {
        [DataMember] public CalibrationRole Role { get; set; }
        [DataMember] public NormalizedRegion Region { get; set; }
        [DataMember] public byte[] Fingerprint { get; set; }
    }

    [DataContract]
    public sealed class CounterSample
    {
        [DataMember] public int Value { get; set; }
        [DataMember] public byte[] Fingerprint { get; set; }
        [DataMember] public List<byte[]> Glyphs { get; set; }
    }

    [DataContract]
    public sealed class NumberRegion
    {
        [DataMember] public NormalizedRegion Region { get; set; }
        [DataMember] public InkColor Ink { get; set; }
        [DataMember] public List<CounterSample> Samples { get; set; } = new List<CounterSample>();
    }

    [DataContract]
    public sealed class VisionProfile
    {
        [DataMember] public List<MarkerTemplate> Markers { get; set; } = new List<MarkerTemplate>();
        [DataMember] public NumberRegion Round { get; set; }
        [DataMember] public NumberRegion Leak { get; set; }
        [DataMember] public NormalizedRegion TopBar { get; set; }
        [DataMember] public double AspectRatio { get; set; }
        public string LoadIssue { get; private set; }
        public double TopBarBottom => TopBar?.Bottom ?? 0.20;

        public bool IsUsable => TopBar?.IsValid == true && TopBar.Bottom < 0.55 &&
            Ready(Round, 1) && Ready(Leak, 0) &&
            TopBar.Contains(Leak.Region) && !Round.Region.Overlaps(Leak.Region) &&
            Markers.Any(m => m.Role == CalibrationRole.Self) &&
            Markers.Where(m => m.Role == CalibrationRole.Self).All(m => TopBar.Contains(m.Region) &&
                !m.Region.Overlaps(Leak.Region) && Math.Abs((m.Region.X + 0.5 * m.Region.Width) -
                (Leak.Region.X + 0.5 * Leak.Region.Width)) < 0.22) &&
            new[] { CalibrationRole.Battle, CalibrationRole.Rest, CalibrationRole.Setup, CalibrationRole.Results,
                CalibrationRole.MatchStart, CalibrationRole.RoundStart }.All(role => Markers.Any(m => m.Role == role));

        private static bool Ready(NumberRegion number, int startingValue) =>
            number?.Region?.IsValid == true && number.Samples.Any(s => s.Value == startingValue) &&
            number.Samples.Select(s => s.Value).Distinct().Count() >= 2;

        public static VisionProfile Load(string portableDataDir)
        {
            string path = Path.Combine(portableDataDir, "vision-profile.json");
            if (!File.Exists(path)) return new VisionProfile();
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    if (stream.Length > 5 * 1024 * 1024) throw new InvalidDataException("校准文件过大");
                    var profile = (VisionProfile)new DataContractJsonSerializer(typeof(VisionProfile)).ReadObject(stream);
                    if (profile == null) throw new InvalidDataException("校准文件内容为空");
                    profile.Markers = (profile.Markers ?? new List<MarkerTemplate>()).Where(m =>
                        m?.Region?.IsValid == true && m.Fingerprint?.Length == FramePixels.SignatureSize).Take(96).ToList();
                    profile.Round = Validate(profile.Round);
                    profile.Leak = Validate(profile.Leak);
                    if (profile.TopBar?.IsValid != true) profile.TopBar = null;
                    if (double.IsNaN(profile.AspectRatio) || profile.AspectRatio < 0.5 || profile.AspectRatio > 5)
                        profile.AspectRatio = 0;
                    return profile;
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is SerializationException || error is System.Xml.XmlException)
            {
                return new VisionProfile { LoadIssue = "无法读取校准文件，当前停用识别。 " + error.Message };
            }
        }

        private static NumberRegion Validate(NumberRegion number)
        {
            if (number?.Region?.IsValid != true) return null;
            number.Samples = (number.Samples ?? new List<CounterSample>()).Where(s =>
                s != null && s.Value >= 0 && s.Value <= 999 &&
                s.Fingerprint?.Length == FramePixels.SignatureSize).Take(96).ToList();
            foreach (var sample in number.Samples)
                if (sample.Glyphs == null || sample.Glyphs.Any(g => g?.Length != FramePixels.GlyphSize))
                    sample.Glyphs = new List<byte[]>();
            return number;
        }

        public void Save(string portableDataDir)
        {
            Directory.CreateDirectory(portableDataDir);
            string path = Path.Combine(portableDataDir, "vision-profile.json");
            string temporary = path + ".tmp";
            try
            {
                using (var stream = File.Open(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(VisionProfile)).WriteObject(stream, this);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                LoadIssue = null;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public bool AspectMatches(BitmapSource frame) => AspectRatio == 0 ||
            Math.Abs(frame.PixelWidth / (double)frame.PixelHeight / AspectRatio - 1) < 0.045;

        public void AddSample(CalibrationRole role, BitmapSource frame, NormalizedRegion region, int value, InkColor ink)
        {
            if (frame == null || region?.IsValid != true) throw new InvalidOperationException("请先读取画面并拖框。");
            if (!AspectMatches(frame))
                throw new InvalidOperationException("画面宽高比与校准不同。请裁掉录屏边框，或清空校准建立另一套。");
            AspectRatio = frame.PixelWidth / (double)frame.PixelHeight;
            if (role == CalibrationRole.TopBar)
            {
                if (region.Bottom >= 0.55) throw new InvalidOperationException("请只圈住窗口上方的完整顶部 Bar。");
                TopBar = region;
                return;
            }

            var pixels = new FramePixels(frame);
            var signature = pixels.Signature(region);
            if (role == CalibrationRole.Round || role == CalibrationRole.Leak)
            {
                if (value < (role == CalibrationRole.Round ? 1 : 0) || value > 999)
                    throw new InvalidOperationException("请输入 0–999 的可见漏怪量，或 1–999 的回合编号。");
                var number = role == CalibrationRole.Round ? Round : Leak;
                if (number == null)
                {
                    number = new NumberRegion { Region = region, Ink = ink };
                    if (role == CalibrationRole.Round) Round = number; else Leak = number;
                }
                if (number.Samples.Count >= 96) throw new InvalidOperationException("该数字区样本已达上限。");
                number.Samples.Add(new CounterSample
                {
                    Value = value,
                    Fingerprint = pixels.Signature(number.Region),
                    Glyphs = pixels.Glyphs(number.Region, number.Ink)
                });
                return;
            }
            if (Markers.Count >= 96) throw new InvalidOperationException("标记样本已达上限。");
            if (FramePixels.SignatureSpread(signature) < 9)
                throw new InvalidOperationException("标记选框近似纯色。请圈住有清晰形状的文字、徽标或图形。");
            Markers.Add(new MarkerTemplate { Role = role, Region = region, Fingerprint = signature });
        }

        public void Clear(CalibrationRole role)
        {
            switch (role)
            {
                case CalibrationRole.TopBar: TopBar = null; break;
                case CalibrationRole.Round: Round = null; break;
                case CalibrationRole.Leak: Leak = null; break;
                default: Markers.RemoveAll(marker => marker.Role == role); break;
            }
        }
    }

    internal sealed class FramePixels
    {
        private const int SignatureWidth = 24, SignatureHeight = 16;
        private const int GlyphWidth = 14, GlyphHeight = 20;
        public const int SignatureSize = SignatureWidth * SignatureHeight * 3;
        public const int GlyphSize = GlyphWidth * GlyphHeight;
        private readonly BitmapSource frame;
        public FramePixels(BitmapSource frame)
        {
            this.frame = frame.Format == PixelFormats.Bgr32 || frame.Format == PixelFormats.Bgra32 ?
                frame : new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
        }

        private byte[] Slice(NormalizedRegion region, out Int32Rect rect)
        {
            rect = region.ToPixels(frame.PixelWidth, frame.PixelHeight);
            var area = new byte[rect.Width * rect.Height * 4];
            frame.CopyPixels(rect, area, rect.Width * 4, 0);
            return area;
        }

        public byte[] Signature(NormalizedRegion region)
        {
            byte[] area = Slice(region, out var rect);
            var signature = new byte[SignatureSize];
            int offset = 0;
            for (int y = 0; y < SignatureHeight; y++)
            for (int x = 0; x < SignatureWidth; x++)
            {
                int x0 = x * rect.Width / SignatureWidth, y0 = y * rect.Height / SignatureHeight;
                int x1 = Math.Max(x0 + 1, (x + 1) * rect.Width / SignatureWidth);
                int y1 = Math.Max(y0 + 1, (y + 1) * rect.Height / SignatureHeight);
                int b = 0, g = 0, r = 0, n = (x1 - x0) * (y1 - y0);
                for (int py = y0; py < y1; py++)
                for (int px = x0; px < x1; px++)
                {
                    int i = 4 * (py * rect.Width + px);
                    b += area[i]; g += area[i + 1]; r += area[i + 2];
                }
                signature[offset++] = (byte)(b / n);
                signature[offset++] = (byte)(g / n);
                signature[offset++] = (byte)(r / n);
            }
            return signature;
        }

        public static double SignatureSpread(byte[] values)
        {
            double variance = 0;
            for (int channel = 0; channel < 3; channel++)
            {
                double sum = 0, squares = 0, count = values.Length / 3;
                for (int i = channel; i < values.Length; i += 3)
                { sum += values[i]; squares += values[i] * values[i]; }
                variance += squares / count - (sum / count) * (sum / count);
            }
            return Math.Sqrt(variance / 3);
        }

        public static double MarkerDistance(byte[] expected, byte[] actual)
        {
            double cross = 0, expectedVariance = 0, actualVariance = 0;
            for (int channel = 0; channel < 3; channel++)
            {
                double sumX = 0, sumY = 0, sumXX = 0, sumYY = 0, sumXY = 0;
                double count = expected.Length / 3.0;
                for (int i = channel; i < expected.Length; i += 3)
                {
                    double x = expected[i], y = actual[i];
                    sumX += x; sumY += y; sumXX += x * x; sumYY += y * y; sumXY += x * y;
                }
                cross += sumXY - sumX * sumY / count;
                expectedVariance += sumXX - sumX * sumX / count;
                actualVariance += sumYY - sumY * sumY / count;
            }
            if (expectedVariance <= 0 || actualVariance <= 0) return 1.0;
            double similarity = cross / Math.Sqrt(expectedVariance * actualVariance);
            return Math.Max(SignatureDistance(expected, actual), (1 - similarity) * 0.42);
        }

        public static double SignatureDistance(byte[] expected, byte[] actual)
        {
            double meanX = 0, meanY = 0, sumColor = 0, edgeMismatch = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                meanX += expected[i]; meanY += actual[i];
                sumColor += Math.Abs(expected[i] - actual[i]);
            }
            meanX /= expected.Length; meanY /= actual.Length;
            for (int i = 0; i < expected.Length; i++)
                edgeMismatch += Math.Min(90, Math.Abs(expected[i] - meanX - (actual[i] - meanY)));
            return 0.42 * sumColor / (expected.Length * 140) + 0.58 * edgeMismatch / (expected.Length * 75);
        }

        public List<byte[]> Glyphs(NormalizedRegion region, InkColor ink)
        {
            byte[] area = Slice(region, out var rect);
            int width = rect.Width, height = rect.Height;
            var intensity = new int[width * height];
            var histogram = new int[256];
            for (int i = 0; i < intensity.Length; i++)
            {
                int b = area[4 * i], g = area[4 * i + 1], r = area[4 * i + 2];
                int lum = (b + 2 * g + r) / 4;
                int level = ink == InkColor.Red ? Math.Max(0, r - Math.Max(b, g)) :
                    ink == InkColor.Dark ? 255 - lum : lum;
                intensity[i] = level;
                histogram[level]++;
            }
            int low = Percentile(histogram, intensity.Length, 0.18), high = Percentile(histogram, intensity.Length, 0.95);
            var result = new List<byte[]>();
            if (high - low < 25) return result;
            int threshold = low + (int)((high - low) * 0.57);
            var mask = intensity.Select(level => level > threshold).ToArray();
            int start = -1;
            for (int x = 0; x <= width; x++)
            {
                int occupied = 0;
                if (x < width)
                    for (int y = 0; y < height; y++) if (mask[y * width + x]) occupied++;
                if (occupied >= Math.Max(1, height / 10))
                {
                    if (start < 0) start = x;
                    continue;
                }
                if (start >= 0)
                {
                    AddGlyph(result, mask, width, height, start, x);
                    start = -1;
                }
            }
            return result;
        }

        private static int Percentile(int[] histogram, int count, double percentile)
        {
            int cumulative = 0, rank = Math.Max(1, (int)(count * percentile));
            for (int i = 0; i < histogram.Length; i++)
            {
                cumulative += histogram[i];
                if (cumulative >= rank) return i;
            }
            return 255;
        }

        private static void AddGlyph(List<byte[]> results, bool[] mask, int width, int height, int start, int end)
        {
            int top = height, bottom = -1;
            for (int y = 0; y < height; y++)
            for (int x = start; x < end; x++)
                if (mask[y * width + x]) { top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
            int glyphHeight = bottom - top + 1, glyphWidth = end - start;
            if (glyphHeight < Math.Max(4, height / 3) || glyphWidth > glyphHeight * 1.1) return;
            var glyph = new byte[GlyphSize];
            for (int y = 0; y < GlyphHeight; y++)
            for (int x = 0; x < GlyphWidth; x++)
            {
                int py = top + (2 * y + 1) * glyphHeight / (2 * GlyphHeight);
                int px = start + (2 * x + 1) * glyphWidth / (2 * GlyphWidth);
                glyph[y * GlyphWidth + x] = mask[py * width + px] ? (byte)1 : (byte)0;
            }
            results.Add(glyph);
        }
    }
}
