using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace GuardStudy.Vision
{
    internal static class HudDigits
    {
        private const int CellsX = 12;
        private const int CellsY = 18;
        private const uint RowMask = (1 << CellsX) - 1;
        private static readonly Lazy<Shape[]> Templates = new Lazy<Shape[]>(CreateTemplates);

        internal static int? Read(int width, int height, bool[] pixels)
        {
            if (width <= 0 || height < 5 || pixels == null || (long)width * height != pixels.Length || pixels.Length > 64000)
                return null;
            var clean = RemoveSpecks(width, height, pixels);
            var ranges = Columns(width, height, clean);
            if (ranges.Count == 0 || ranges.Count > 2) return null;

            int number = 0;
            double? lastHeight = null;
            foreach (var range in ranges)
            {
                var shape = Sample(width, height, clean, range.Start, range.End);
                if (shape == null || shape.Height < 5 || shape.Aspect < .075 || shape.Aspect > .98)
                    return null;
                if (lastHeight.HasValue && Math.Min(lastHeight.Value, shape.Height) / Math.Max(lastHeight.Value, shape.Height) < .66)
                    return null;
                int? digit = Classify(shape);
                if (!digit.HasValue) return null;
                number = number * 10 + digit.Value;
                lastHeight = shape.Height;
            }
            return number;
        }

        private static bool[] RemoveSpecks(int width, int height, bool[] pixels)
        {
            var seen = new bool[pixels.Length];
            var clean = new bool[pixels.Length];
            var queue = new int[pixels.Length];
            for (int start = 0; start < pixels.Length; start++)
            {
                if (!pixels[start] || seen[start]) continue;
                int count = 1;
                seen[start] = true;
                queue[0] = start;
                for (int i = 0; i < count; i++)
                {
                    int y = queue[i] / width, x = queue[i] % width;
                    for (int row = Math.Max(0, y - 1); row <= Math.Min(height - 1, y + 1); row++)
                    for (int col = Math.Max(0, x - 1); col <= Math.Min(width - 1, x + 1); col++)
                    {
                        int next = row * width + col;
                        if (seen[next] || !pixels[next]) continue;
                        seen[next] = true;
                        queue[count++] = next;
                    }
                }
                if (count >= 2)
                    for (int i = 0; i < count; i++) clean[queue[i]] = true;
            }
            foreach (var range in Columns(width, height, pixels))
            {
                int top = height, bottom = -1, ink = 0;
                for (int y = 0; y < height; y++)
                for (int x = range.Start; x < range.End; x++)
                {
                    if (!pixels[y * width + x]) continue;
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                    ink++;
                }
                if (bottom - top < 4 || ink < 4) continue;
                for (int y = top; y <= bottom; y++)
                for (int x = range.Start; x < range.End; x++)
                    clean[y * width + x] = pixels[y * width + x];
            }
            return clean;
        }

        private static List<(int Start, int End)> Columns(int width, int height, bool[] pixels)
        {
            var ranges = new List<(int Start, int End)>(2);
            int start = -1;
            for (int x = 0; x <= width; x++)
            {
                bool occupied = false;
                if (x < width)
                {
                    for (int y = 0; y < height && !occupied; y++) occupied = pixels[y * width + x];
                }
                if (occupied && start < 0) start = x;
                if (occupied || start < 0) continue;
                ranges.Add((start, x));
                start = -1;
            }
            return ranges;
        }

        private static Shape Sample(int width, int height, bool[] pixels, int start, int end, int digit = -1)
        {
            int left = width, top = height, right = 0, bottom = 0;
            for (int y = 0; y < height; y++)
            for (int x = start; x < end; x++)
            {
                if (!pixels[y * width + x]) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
            }
            int glyphWidth = right - left, glyphHeight = bottom - top;
            if (glyphWidth < 1 || glyphHeight < 1) return null;
            var rows = new uint[CellsY];
            for (int y = 0; y < CellsY; y++)
            for (int x = 0; x < CellsX; x++)
            {
                int x0 = left + x * glyphWidth / CellsX, x1 = Math.Max(x0 + 1, left + (x + 1) * glyphWidth / CellsX);
                int y0 = top + y * glyphHeight / CellsY, y1 = Math.Max(y0 + 1, top + (y + 1) * glyphHeight / CellsY);
                int ink = 0;
                for (int row = y0; row < y1; row++)
                for (int col = x0; col < x1; col++)
                    if (pixels[row * width + col]) ink++;
                if (5 * ink >= 2 * (x1 - x0) * (y1 - y0)) rows[y] |= 1u << x;
            }
            return new Shape(digit, glyphWidth / (double)glyphHeight, glyphHeight, rows);
        }

        private static int? Classify(Shape sample)
        {
            var scores = new double[10];
            for (int i = 0; i < scores.Length; i++) scores[i] = double.PositiveInfinity;
            foreach (var reference in Templates.Value)
            {
                double aspectPenalty = Math.Abs(Math.Log(sample.Aspect / reference.Aspect)) * .23;
                if (aspectPenalty >= scores[reference.Digit]) continue;
                double distance = Distance(sample.Rows, reference.Rows) + aspectPenalty;
                if (distance < scores[reference.Digit]) scores[reference.Digit] = distance;
            }

            int best = 0;
            for (int i = 1; i < scores.Length; i++)
                if (scores[i] < scores[best]) best = i;
            double next = double.PositiveInfinity;
            for (int i = 0; i < scores.Length; i++)
                if (i != best && scores[i] < next) next = scores[i];
            return scores[best] <= .38 && next - scores[best] >= .066 ? best : (int?)null;
        }

        private static double Distance(uint[] sample, uint[] reference)
        {
            double best = 1;
            for (int shift = -1; shift <= 1; shift++)
            {
                int overlap = 0, combined = 0;
                for (int row = 0; row < CellsY; row++)
                {
                    uint adjusted = shift < 0 ? reference[row] >> 1 : shift > 0 ? (reference[row] << 1) & RowMask : reference[row];
                    overlap += PopCount(sample[row] & adjusted);
                    combined += PopCount(sample[row] | adjusted);
                }
                if (combined != 0)
                    best = Math.Min(best, 1 - overlap / (double)combined + .025 * Math.Abs(shift));
            }
            return best;
        }

        private static int PopCount(uint value)
        {
            value -= (value >> 1) & 0x55555555u;
            value = (value & 0x33333333u) + ((value >> 2) & 0x33333333u);
            return (int)(((value + (value >> 4)) & 0x0f0f0f0fu) * 0x01010101u >> 24);
        }

        private static Shape[] CreateTemplates()
        {
            var values = new List<Shape>
            {
                // Reduced 12 × 18 silhouettes measured from the visible PC HUD. No source pixels are retained.
                new Shape(2, 19.0 / 27, 27, new uint[] {0x3f8, 0x7fc, 0xf1e, 0xe0e, 0xc07, 0xc00, 0xc00, 0xe00, 0xf00, 0x780, 0x7c0, 0x3c0, 0xf0, 0x78, 0x3c, 0xffe, 0xfff, 0xfff}),
                new Shape(4, 16.0 / 20, 20, new uint[] {0x300, 0x300, 0x380, 0x3c0, 0x3e0, 0x360, 0x360, 0x330, 0x318, 0x30c, 0x306, 0x706, 0xfff, 0xfff, 0x700, 0x300, 0x300, 0x300})
            };
            const int side = 48;
            using (var bitmap = new Bitmap(side, side, PixelFormat.Format32bppRgb))
            using (var drawing = Graphics.FromImage(bitmap))
            {
                drawing.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var color = new byte[side * side * 4];
                var mask = new bool[side * side];
                foreach (var family in new[] { "Segoe UI", "Arial", "Bahnschrift", "Tahoma", "Microsoft YaHei UI" })
                foreach (var style in new[] { FontStyle.Regular, FontStyle.Bold })
                foreach (float size in new[] { 13f, 20f, 29f })
                {
                    using (var font = new Font(family, size, style, GraphicsUnit.Pixel))
                    for (int digit = 0; digit < 10; digit++)
                    {
                        drawing.Clear(Color.Black);
                        drawing.DrawString(digit.ToString(CultureInfo.InvariantCulture), font, Brushes.White,
                            new PointF(2, 2), StringFormat.GenericTypographic);
                        var bytes = bitmap.LockBits(new Rectangle(0, 0, side, side), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                        try { Marshal.Copy(bytes.Scan0, color, 0, color.Length); }
                        finally { bitmap.UnlockBits(bytes); }
                        foreach (int threshold in new[] { 96, 165 })
                        {
                            for (int i = 0; i < mask.Length; i++) mask[i] = color[i * 4] >= threshold;
                            var shape = Sample(side, side, mask, 0, side, digit);
                            if (shape != null) values.Add(shape);
                        }
                    }
                }
            }
            return values.ToArray();
        }

        private sealed class Shape
        {
            internal readonly int Digit, Height;
            internal readonly double Aspect;
            internal readonly uint[] Rows;

            internal Shape(int digit, double aspect, int height, uint[] rows)
            {
                Digit = digit;
                Aspect = aspect;
                Height = height;
                Rows = rows;
            }
        }
    }
}
