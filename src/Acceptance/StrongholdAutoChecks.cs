using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GuardStudy.Core;
using GuardStudy.Vision;

namespace GuardStudy.Desktop
{
    internal static class StrongholdAutoChecks
    {
        internal static void Run(string folder, Vocabulary vocabulary, Action<string> pass)
        {
            string file = Environment.GetEnvironmentVariable("GUARDSTUDY_REFERENCE_FRAME");
            if (string.IsNullOrWhiteSpace(file)) return;
            BitmapSource frame = ReplayImages.Load(file);
            string region = Environment.GetEnvironmentVariable("GUARDSTUDY_REFERENCE_CLIENT_RECT");
            if (!string.IsNullOrWhiteSpace(region))
            {
                var rect = region.Split(',').Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
                if (rect.Length != 4) throw new FormatException("参考图客户区应为 x,y,width,height。");
                frame = new CroppedBitmap(frame, new Int32Rect(rect[0], rect[1], rect[2], rect[3]));
            }
            frame.Freeze();
            var elapsed = Stopwatch.StartNew();
            var detector = new StrongholdAutoVision();
            var exact = detector.Read(frame);
            Check(exact.Phase == "Battle" && exact.Round == 2 && exact.Leak == 4 && exact.SelfMarker,
                $"实战截图应识别为作战、回合 2、本人冲线 4，实际 {exact.Phase}/{exact.Round}/{exact.Leak} · {exact.Reason}");
            pass($"用户提供的 PC 实战截图自动识别到回合 2、冲线 4；首帧 {elapsed.ElapsedMilliseconds} ms，截图仅在内存读取");

            var shrunk = new TransformedBitmap(frame, new ScaleTransform(.50, .50));
            shrunk.Freeze();
            var lower = new StrongholdAutoVision().Read(shrunk);
            Check(lower.Phase == "Battle" && lower.Round == 2 && lower.Leak == 4 && lower.SelfMarker,
                $"50% 缩小后的画面应识别同一读数，实际 {lower.Phase}/{lower.Round}/{lower.Leak} · {lower.Reason}");
            pass("同一实战截图按 50% 缩放，仍读取回合 2 和本人冲线 4");

            var team = new StrongholdAutoVision();
            var ownView = TeamFixture(frame, false, true);
            team.Read(ownView);
            var owner = team.Read(ownView);
            Check(owner.Phase == "Battle" && owner.PracticeAllowed && owner.SelfMarker && owner.Leak == 4,
                $"联合模拟本人视角应读取 ×4，实际 {owner.Phase}/{owner.Round}/{owner.Leak} · {owner.Reason}");
            var watched = team.Read(TeamFixture(frame, true, true));
            Check(watched.Phase == "Battle" && watched.PracticeAllowed && !watched.SelfMarker && watched.Leak == null,
                $"在本人绿色栏仍可见的情况下，切到队友后也只能练习，实际 {watched.Phase}/{watched.Round}/{watched.Leak} · {watched.Reason}");
            var returning = team.Read(ownView);
            Check(returning.Phase == "Battle" && !returning.SelfMarker, "切回本人后的单帧要等视角稳定");
            Check(team.Read(ownView).Leak == 4, "本人视角稳定后重新允许读数");
            var eyeOnly = team.Read(TeamFixture(frame, false, true, eyeOnly: true));
            Check(eyeOnly.Phase == "Battle" && eyeOnly.PracticeAllowed && !eyeOnly.SelfMarker && eyeOnly.Leak == null,
                "观战条切换未绘完时，左栏青色观战标志仍需拦截中央读数");
            var unknownOwner = new StrongholdAutoVision().Read(TeamFixture(frame, false, false));
            Check(unknownOwner.Phase == "Battle" && unknownOwner.PracticeAllowed && !unknownOwner.SelfMarker && unknownOwner.Leak == null,
                "找不到本人栏时仍可练习，不能以当前视角代替本人");
            pass("基于实战 HUD 的联合模拟合成对照：本人绿色栏可计，队友观战条拦截中央 ×4，无本人栏仍能练习");

            var noMode = Clear(frame, .075, .013, .107, .057);
            var uncertain = new StrongholdAutoVision().Read(noMode);
            Check(uncertain.Phase != "Battle" && !uncertain.SelfMarker && uncertain.Leak == null, "缺少本人独立模拟标志的画面不允许计账");
            var noBattle = Clear(frame, .86, .71, .127, .138);
            uncertain = new StrongholdAutoVision().Read(noBattle);
            Check(uncertain.Phase != "Battle" && uncertain.Leak == null, "缺少作战独有详情按钮时不允许计账");

            var noRunner = Clear(frame, .487, .048, .06, .034);
            var empty = new StrongholdAutoVision().Read(noRunner);
            Check(empty.Phase == "Battle" && empty.Leak == 0, "已确认同一作战 HUD 时读取空冲线栏为零");
            var partial = Clear(frame, .5175, .057, .023, .016);
            uncertain = new StrongholdAutoVision().Read(partial);
            Check(uncertain.Phase == "Battle" && uncertain.SelfMarker && uncertain.Leak == null, "识别到冲线图标但数字缺失，不能填零");
            pass("同一截图的遮挡对照：移除本人/作战证据则拒绝计账，空冲线栏和损坏读数明确区分");

            using (var ledger = new StudyEngine(Path.Combine(folder, Guid.NewGuid().ToString("N")), vocabulary))
            {
                for (int i = 0; i < 3; i++) ledger.Observe(new FrameObservation("reference", empty.Round, FramePhase.AutoBattle, empty.Leak));
                for (int i = 0; i < 6; i++) ledger.Observe(new FrameObservation("reference", exact.Round, FramePhase.AutoBattle, exact.Leak));
                Check(ledger.Debt == 4, "识别结果 0 → 4 → 4 实际只增加四题");
            }
            pass("实战截图解析与合成空栏连入实际账本，0→4→4 只增加 4 题");
            CheckTeamImages(pass);
        }

        private static void CheckTeamImages(Action<string> pass)
        {
            var own = LoadOptional("GUARDSTUDY_TEAM_OWN", "GUARDSTUDY_TEAM_OWN_RECT");
            var watch = LoadOptional("GUARDSTUDY_TEAM_WATCH", "GUARDSTUDY_TEAM_WATCH_RECT");
            if (own == null || watch == null) return;

            var recognizer = new StrongholdAutoVision();
            recognizer.Read(own);
            var self = recognizer.Read(own);
            Check(self.Phase == "Battle" && self.Round == 11 && self.PracticeAllowed && (!self.SelfMarker || self.Leak == 0),
                $"多人本人视角应确认第 11 回合作战，且遮挡时不得误计，实际 {self.Phase}/{self.Round}/{self.Leak} · {self.Reason}");
            pass(self.SelfMarker ? "用户提供的联合模拟截图识别第 11 回合、本人的空冲线栏" :
                "用户提供的联合模拟截图识别第 11 回合作战，左侧本人标记被浮层遮挡，因此暂停新增计账");
            var spectator = recognizer.Read(watch);
            Check(spectator.Phase == "Battle" && spectator.Round == 11 && spectator.PracticeAllowed && !spectator.SelfMarker && spectator.Leak == null,
                $"多人观战应确认第 11 回合作战并拦截队友数字，实际 {spectator.Phase}/{spectator.Round}/{spectator.Leak} · {spectator.Reason}");
            pass("用户提供的队友视角截图识别第 11 回合与观战信号，允许继续已有题，中央进度和生命值均不入账");
        }

        private static BitmapSource LoadOptional(string imageVariable, string rectVariable)
        {
            string file = Environment.GetEnvironmentVariable(imageVariable);
            if (string.IsNullOrWhiteSpace(file)) return null;
            BitmapSource frame = ReplayImages.Load(file);
            string value = Environment.GetEnvironmentVariable(rectVariable);
            if (string.IsNullOrWhiteSpace(value)) return frame;
            var rect = value.Split(',').Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
            if (rect.Length != 4) throw new FormatException("联合模拟参考图选区应为 x,y,width,height。");
            var cropped = new CroppedBitmap(frame, new Int32Rect(rect[0], rect[1], rect[2], rect[3]));
            cropped.Freeze();
            return cropped;
        }

        private static BitmapSource Clear(BitmapSource input, double x, double y, double w, double h)
        {
            var image = new FormatConvertedBitmap(input, PixelFormats.Bgr32, null, 0);
            int stride = image.PixelWidth * 4;
            var bytes = new byte[stride * image.PixelHeight];
            image.CopyPixels(bytes, stride, 0);
            int left = (int)Math.Floor(x * image.PixelWidth), right = (int)Math.Ceiling((x + w) * image.PixelWidth);
            int top = (int)Math.Floor(y * image.PixelHeight), bottom = (int)Math.Ceiling((y + h) * image.PixelHeight);
            for (int row = top; row < bottom; row++) Array.Clear(bytes, row * stride + left * 4, (right - left) * 4);
            var output = BitmapSource.Create(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Bgr32, null, bytes, stride);
            output.Freeze();
            return output;
        }

        private static BitmapSource TeamFixture(BitmapSource input, bool watch, bool drawOwn, bool eyeOnly = false)
        {
            int w = input.PixelWidth, h = input.PixelHeight;
            var visual = new DrawingVisual();
            using (var layer = visual.RenderOpen())
            {
                layer.DrawImage(input, new Rect(0, 0, w, h));
                layer.DrawRectangle(Brushes.Black, null, new Rect(w * .075, h * .012, w * .108, h * .057));
                var title = new FormattedText("终极模拟", CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"), h * .022, Brushes.OrangeRed, 1.0);
                layer.DrawText(title, new Point(w * .091, h * .025));
                layer.DrawRectangle(new SolidColorBrush(Color.FromRgb(22, 26, 23)), null, new Rect(0, h * .178, h * .155, h * .487));
                for (int i = 0; i < 4; i++)
                    layer.DrawRectangle(Brushes.DarkSlateGray, null, new Rect(h * .023, h * (.193 + i * .113), h * .105, h * .110));
                if (drawOwn)
                {
                    var green = new SolidColorBrush(Color.FromRgb(60, 212, 119));
                    var pen = new Pen(green, h * .003);
                    double x = h * .023, y = h * .419;
                    layer.DrawLine(pen, new Point(x, y), new Point(x, y + h * .11));
                    layer.DrawLine(pen, new Point(x, y), new Point(x + h * .036, y));
                    layer.DrawLine(pen, new Point(x, y + h * .11), new Point(x + h * .036, y + h * .11));
                    layer.DrawRectangle(green, null, new Rect(h * .012, y + h * .051, h * .007, h * .008));
                }
                if (watch)
                    layer.DrawRectangle(new SolidColorBrush(Color.FromRgb(26, 184, 160)), null, new Rect(w * .40, h * .833, w * .20, h * .056));
                if (eyeOnly)
                    layer.DrawRectangle(new SolidColorBrush(Color.FromRgb(26, 184, 160)), null, new Rect(h * .037, h * .312, h * .028, h * .012));
            }
            var frame = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            frame.Render(visual);
            frame.Freeze();
            return frame;
        }

        private static void Check(bool condition, string description)
        { if (!condition) throw new InvalidDataException(description); }
    }
}
