using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GuardStudy.Vision;

namespace GuardStudy.Desktop
{
    internal static class VisionChecks
    {
        private const int Width = 800, Height = 480;
        private static readonly NormalizedRegion leak = Region(320, 12, 67, 39);
        private static readonly NormalizedRegion round = Region(488, 12, 67, 39);
        private static readonly NormalizedRegion bar = Region(0, 0, 800, 77);
        private static readonly Dictionary<CalibrationRole, NormalizedRegion> marks = new Dictionary<CalibrationRole, NormalizedRegion>
        {
            { CalibrationRole.Battle, Region(70, 96, 60, 48) }, { CalibrationRole.Rest, Region(150, 96, 60, 48) },
            { CalibrationRole.Setup, Region(230, 96, 60, 48) }, { CalibrationRole.Results, Region(310, 96, 60, 48) },
            { CalibrationRole.Self, Region(263, 12, 46, 39) }, { CalibrationRole.OtherPlayer, Region(620, 12, 46, 39) },
            { CalibrationRole.MatchStart, Region(390, 96, 60, 48) }, { CalibrationRole.RoundStart, Region(470, 96, 60, 48) }
        };

        internal static void Run(string folder, Action<string> pass)
        {
            var profile = new VisionProfile();
            profile.AddSample(CalibrationRole.TopBar, Frame(1, 0), bar, 0, InkColor.Light);
            foreach (var mark in marks) profile.AddSample(mark.Key, Frame(1, 0, mark.Key), mark.Value, 0, InkColor.Light);
            foreach (var value in new[] { 1, 2, 8 }) profile.AddSample(CalibrationRole.Round, Frame(value, 0), round, value, InkColor.Light);
            foreach (var value in new[] { 0, 1, 2, 5, 8 }) profile.AddSample(CalibrationRole.Leak, Frame(1, value), leak, value, InkColor.Light);
            profile.Save(folder);
            var detector = new VisionRecognizer(VisionProfile.Load(folder));
            var start = detector.Read(Frame(1, 0, CalibrationRole.Battle, CalibrationRole.Self, CalibrationRole.MatchStart, CalibrationRole.RoundStart));
            Check(start.Phase == "Battle" && start.Round == 1 && start.Leak == 0 && start.StartMarker && start.RoundStart, "首回合模板和数字识别");
            var count = detector.Read(Frame(1, 5, CalibrationRole.Battle, CalibrationRole.Self));
            Check(count.Phase == "Battle" && count.Leak == 5 && !count.StartMarker, "数字 5 识别");
            var newRound = detector.Read(Frame(2, 1, CalibrationRole.Battle, CalibrationRole.Self));
            Check(newRound.Round == 2 && newRound.Leak == 1 && !newRound.RoundStart, "不同回合不能借用之前的开场证据");
            var ally = detector.Read(Frame(2, 8, CalibrationRole.Battle, CalibrationRole.Self, CalibrationRole.OtherPlayer));
            Check(ally.Phase == "Unknown" && ally.Leak == null && !ally.SelfMarker, "拒绝观战或队友槽位");
            Check(detector.Read(Frame(2, 5, CalibrationRole.Battle, CalibrationRole.Self, CalibrationRole.Rest)).Phase == "Rest", "休整模板优先 veto");
            Check(detector.Read(Frame(2, 5, CalibrationRole.Battle)).Phase == "Unknown", "缺少本人标记时拒绝");
            pass("合成像素通过客户区模板和数字 OCR、回合证据、休整覆盖、队友/未知拒绝；没有使用游戏画面");
        }

        private static BitmapSource Frame(int roundValue, int leakValue, params CalibrationRole[] visible)
        {
            var pixels = new byte[Width * Height * 4];
            foreach (var role in visible)
            {
                var r = marks[role].ToPixels(Width, Height);
                Paint(pixels, r.X + 3, r.Y + 3, r.Width / 2, r.Height - 6);
                Paint(pixels, r.X + r.Width / 2, r.Y + r.Height / 2, r.Width / 2 - 3, 10);
            }
            Digit(pixels, round, roundValue);
            Digit(pixels, leak, leakValue);
            var image = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, pixels, Width * 4);
            image.Freeze();
            return image;
        }

        private static void Digit(byte[] pixels, NormalizedRegion region, int digit)
        {
            const int top = 1, tr = 2, br = 4, bottom = 8, bl = 16, tl = 32, middle = 64;
            int mask = new[] { 63, 6, 91, 79, 102, 109, 125, 7, 127, 111 }[digit];
            var bounds = region.ToPixels(Width, Height);
            int x = bounds.X + 18, y = bounds.Y + 2;
            if ((mask & top) != 0) Paint(pixels, x, y, 26, 5);
            if ((mask & tr) != 0) Paint(pixels, x + 21, y, 5, 19);
            if ((mask & br) != 0) Paint(pixels, x + 21, y + 16, 5, 19);
            if ((mask & bottom) != 0) Paint(pixels, x, y + 30, 26, 5);
            if ((mask & bl) != 0) Paint(pixels, x, y + 16, 5, 19);
            if ((mask & tl) != 0) Paint(pixels, x, y, 5, 19);
            if ((mask & middle) != 0) Paint(pixels, x, y + 15, 26, 5);
        }

        private static void Paint(byte[] pixels, int left, int top, int width, int height)
        {
            for (int y = top; y < top + height; y++)
                for (int x = left; x < left + width; x++)
                {
                    int i = 4 * (y * Width + x);
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = 250;
                }
        }

        private static NormalizedRegion Region(int left, int top, int width, int height) => new NormalizedRegion
        { X = left / (double)Width, Y = top / (double)Height, Width = width / (double)Width, Height = height / (double)Height };

        private static void Check(bool condition, string label)
        { if (!condition) throw new InvalidDataException(label); }
    }
}
