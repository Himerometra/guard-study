using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GuardStudy.Core;
using GuardStudy.Vision;

namespace GuardStudy.Desktop
{
    internal static class Acceptance
    {
        internal static Task Run(DeskWindow window) => window.RunAcceptance();
    }

    internal sealed partial class DeskWindow
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct TestPoint { internal int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TestRect { internal int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(TestPoint point);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out TestRect rect);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr first, IntPtr second);

        internal async Task RunAcceptance()
        {
            var output = Path.Combine(data, "result.txt");
            File.WriteAllText(output, "卫戍补课 Windows 便携版验收 " + DateTimeOffset.Now.ToString("o") + Environment.NewLine);
            void Pass(string text) => File.AppendAllText(output, "PASS " + text + Environment.NewLine);

            var found = GameWindows.Enumerate().Where(w => string.Equals(w.ProcessName, "Arknights", StringComparison.OrdinalIgnoreCase)
                && string.Equals(w.Title, "明日方舟", StringComparison.Ordinal)).ToArray();
            File.AppendAllText(output, "本机游戏窗口 " + string.Join(" | ", found.Select(w => w.Title + (GameWindows.TryGetClient(w.Handle, out _) ? "（客户区可用）" : "（客户区不可用）"))) + Environment.NewLine);
            if (found.Length == 1)
            {
                Check(gameSelection?.Handle == found[0].Handle && customVision.IsChecked != true, "唯一明日方舟窗口应自动连接并使用默认识别");
                Pass("实际 Windows 桌面中，软件自动连接唯一的 Arknights 窗口且未启用自定义校准");
            }
            CoreChecks.Run(root, Path.Combine(data, "core-checks", Guid.NewGuid().ToString("N")), Pass);
            MultiplayerOwnershipChecks.Run(Pass);
            MultiplayerLedgerChecks.Run(Path.Combine(data, "joint-ledger"), vocabulary, Pass);
            OverlayStabilityChecks.Run(Pass);
            VisionChecks.Run(Path.Combine(data, "vision-checks"), Pass);
            StrongholdAutoChecks.Run(Path.Combine(data, "stronghold-checks"), vocabulary, Pass);
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GUARDSTUDY_REFERENCE_FRAME")) && found.Length == 1 && GameWindows.TryGetClient(found[0].Handle, out _))
            {
                string observation = await Task.Run(() => ProbeSelectedGame(found[0].Handle));
                File.AppendAllText(output, observation + Environment.NewLine);
            }
            Activate();
            Topmost = true; // Keep the test window above unrelated desktop windows while probing hit testing.
            tabs.SelectedIndex = 1;
            await Task.Delay(240);
            Check(IsActive, "桌面入口应能激活 WPF 主窗口");
            Check(fixture.IsVisible, "回放界面已挂载");

            await Invoke(stepButton);
            Check(replay.Debt == 0 && !card.IsVisible, "零债开场不显示卡片");
            var desktopDpi = CardWindow.GetDpiForWindow(mainHandle);
            var foregroundBeforeEntry = GetForegroundWindow();
            await Invoke(stepButton, 30);
            var foregroundAtEntry = GetForegroundWindow();
            Check(replay.Debt == 2 && card.IsVisible, "首次确认漏怪自动显示卡片");
            Check(!SystemParameters.ClientAreaAnimation || card.IsSliding, "词卡应启动滑入动画");
            int slideStarts = card.SlideStarts;
            await Task.Delay(270);
            var foregroundAfterEntry = GetForegroundWindow();
            Check(foregroundAtEntry != card.Handle && foregroundAfterEntry != card.Handle &&
                (foregroundAfterEntry == mainHandle || foregroundAfterEntry == foregroundBeforeEntry),
                $"词卡滑入应保持原前台窗口，前={foregroundBeforeEntry}，主窗={mainHandle}，词卡={card.Handle}，滑入时={foregroundAtEntry}，滑入后={foregroundAfterEntry}");
            Check(SendMessage(card.Handle, 0x0021, IntPtr.Zero, IntPtr.Zero).ToInt64() == 3, "词卡点击不激活");
            Pass("程序入口、首次确认漏怪自动滑入及词卡不抢焦点");
            var alpha = ReadOverlayOpacity(card);
            Check(alpha >= 170 && alpha <= 210, $"页面应有可辨识的半透明背景，实测 alpha={alpha}/255");
            Pass($"内存渲染验证半透明页面背景，alpha={alpha}/255");

            var first = replay.CurrentQuestion;
            var wrong = (first.CorrectIndex + 1) % 4;
            await Invoke(card.Options[wrong]);
            Check(replay.Debt == 1 && feedbackText.Contains(first.Options[first.CorrectIndex]), "答错扣 1 并显示正确答案");
            await Task.Delay(1600);
            Check(card.IsVisible && replay.CurrentQuestion != null, "自动进入下一题");
            Pass("答错扣 1、显示正确答案、自动切下一题");

            var current = QuestionKey(replay.CurrentQuestion);
            await Invoke(stepButton);
            Check(replay.Debt == 4 && QuestionKey(replay.CurrentQuestion) == current, "新漏只增题，不替换原题");
            await Invoke(stepButton);
            await Invoke(stepButton);
            await Invoke(stepButton);
            await Invoke(stepButton);
            await Invoke(stepButton);
            Check(replay.Debt == 4, "重复值、孤立高值、短暂归零均未加债");
            Pass("新漏只增加待背数，同回合重复读数、单帧 29 和短暂归零均未加债");

            var originalBounds = card.Bounds;
            var originalFixture = GetFixtureBounds();
            int windowEventsReceived = 0;
            using var testWindowEvents = new TargetWindowEvents(() => windowEventsReceived++);
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
                testWindowEvents.Watch(new GameWindow(mainHandle, (uint)process.Id, process.ProcessName, Title));
            const double factor = 0.8;
            fixture.Width = fixture.ActualWidth * factor;
            fixture.Height = fixture.ActualHeight * factor;
            Left += 34;
            Top += 27;
            Width -= 130;
            await Task.Delay(180);
            var moved = card.Bounds;
            Check(originalBounds.X != moved.X && originalBounds.Y != moved.Y && card.IsVisible, "移动缩放后词卡跟随");
            Check(windowEventsReceived > 0, "系统发送了绑定目标的窗口变化通知");
            var resizedFixture = GetFixtureBounds();
            CheckScaled(originalFixture, resizedFixture, factor, "实际回放区域");
            CheckScaled(originalBounds, moved, factor, "实际词卡窗口");
            Check(moved.Equals(CardWindow.Locate(resizedFixture, 46 / fixture.ActualHeight)), "词卡跟随目标区域最新物理坐标");
            Check(GetWindowRect(card.Handle, out var nativeBounds)
                && Math.Abs(nativeBounds.Left - moved.X) <= 2 && Math.Abs(nativeBounds.Top - moved.Y) <= 2
                && Math.Abs(nativeBounds.Right - nativeBounds.Left - moved.Width) <= 2
                && Math.Abs(nativeBounds.Bottom - nativeBounds.Top - moved.Height) <= 2, "系统窗口外框跟随等比布局结果");
            var pointsOutside = new[] { new Point(.25, .32), new Point(.35, .48), new Point(.43, .62) };
            var outsideHits = pointsOutside.Select(point => fixture.PointToScreen(new Point(point.X * fixture.ActualWidth, point.Y * fixture.ActualHeight)))
                .Where(point => point.X < moved.X)
                .Select(point => WindowFromPoint(new TestPoint { X = (int)point.X, Y = (int)point.Y })).ToArray();
            Check(outsideHits.Length == pointsOutside.Length && outsideHits.All(hwnd => hwnd != card.Handle), "卡外坐标不得命中词卡 HWND");
            var insideHit = WindowFromPoint(new TestPoint { X = moved.X + moved.Width / 2, Y = moved.Y + moved.Height / 2 });
            Check(insideHit == card.Handle, $"卡内应命中词卡 HWND，实际 HWND={insideHit}，词卡={card.Handle}");
            await Invoke(fixtureClick);
            Check(backgroundClicks == 1 && card.IsVisible, "卡外按钮可响应");
            Pass($"Windows [{desktopDpi} DPI] 收到目标窗口变化通知，实际页面等比缩到 {factor:P0}，卡内命中词卡、卡外不命中词卡且卡外按钮响应");
            if (outsideHits.Any(hwnd => hwnd == mainHandle)) Pass("至少一个卡外采样点直接命中测试窗 HWND");
            Topmost = false;

            const double topBar = 0.20;
            var baseClient = new ScreenArea(25, 140, 1360, 816);
            var baseCard = CardWindow.Locate(baseClient, topBar);
            foreach (var scale in new[] { 0.5, 0.8, 1.0, 1.25, 1.5, 2.0 })
            {
                var rect = new ScreenArea(-880, -140, (int)(baseClient.Width * scale), (int)(baseClient.Height * scale));
                var projected = CardWindow.Locate(rect, topBar);
                CheckOverlayPlacement(rect, projected, topBar);
                CheckScaled(baseCard, projected, scale, "相同宽高比的物理客户区");
                Check(Math.Abs((projected.Y - rect.Y) - (baseCard.Y - baseClient.Y) * scale) <= 3
                    && Math.Abs((rect.X + rect.Width - projected.X - projected.Width)
                        - (baseClient.X + baseClient.Width - baseCard.X - baseCard.Width) * scale) <= 3,
                    "相同宽高比窗口的词卡位置按比例锚定");
            }
            foreach (var rect in new[] { new ScreenArea(0, 0, 2560, 720), new ScreenArea(100, 50, 960, 900) })
                CheckOverlayPlacement(rect, CardWindow.Locate(rect, 0.60), 0.60);
            Check(CardWindow.Locate(new ScreenArea(0, 0, 270, 155), topBar).Width == 0, "目标过小，不显示无法阅读的词卡");
            Pass("50% 至 200% 客户区等比缩放、宽屏和窄屏、负坐标以及顶栏避让的布局验证");

            await Invoke(stepButton);
            Check(!card.IsVisible && QuestionKey(replay.CurrentQuestion) == current, "失焦隐藏且原题保留");
            await Invoke(stepButton);
            Check(card.IsVisible && QuestionKey(replay.CurrentQuestion) == current, "重新聚焦恢复同一道题");
            Check(card.SlideStarts == slideStarts, "同一回合重新聚焦不重新滑入");
            var other = new Window { Width = 250, Height = 120, Title = "卫戍补课验收 · 切换前台", ShowInTaskbar = false };
            other.Show();
            other.Activate();
            await Task.Delay(200);
            Check(!card.IsVisible && !IsActive, "非目标窗口成为实际 Windows 前台时隐藏");
            other.Close();
            Activate();
            await Task.Delay(350);
            Check(card.IsVisible && QuestionKey(replay.CurrentQuestion) == current, "从另一实际窗口切回来保持原题");
            WindowState = WindowState.Minimized;
            await Task.Delay(200);
            Check(!card.IsVisible, "真正最小化后隐藏");
            WindowState = WindowState.Normal;
            Activate();
            await Task.Delay(380);
            Check(card.IsVisible && QuestionKey(replay.CurrentQuestion) == current, "实际窗口恢复后继续原题");
            Pass("Windows 实际切窗和最小化时隐藏，恢复后继续原题");
            await Invoke(card.CollapseButton);
            Check(!card.IsVisible, "点击收起");
            await Task.Delay(250);
            Check(!card.IsVisible, "同回合不会自动再弹");
            Resume();
            Check(card.IsVisible, "手动恢复获得原题");
            Check(card.SlideStarts == slideStarts, "同一回合手动恢复直接显示");
            await Invoke(stepButton);
            Check(!card.IsVisible, "休整隐藏");
            await Invoke(stepButton);
            Check(card.IsVisible && QuestionKey(replay.CurrentQuestion) == current, "新回合继续原题");
            Check(card.SlideStarts == slideStarts + (SystemParameters.ClientAreaAnimation ? 1 : 0), "新回合只滑入一次");
            await Invoke(stepButton);
            Check(replay.Debt == 5, "下一回合 0 到 1 只增加 1");
            await Invoke(stepButton);
            Check(!card.IsVisible, "结算隐藏");
            Pass("失焦、休整、结算隐藏，回来保持原题和选项顺序，同回合收起及手动恢复");

            replay.SetPacks(new[] { "cet6", "academic" });
            Check(replay.Progress.ContainsKey(first.SenseId), "切换词库保留判错进度");
            LoadReplay(defaultReplay, replayFolder);
            Check(replay.Progress.ContainsKey(first.SenseId) && replay.Debt == 5, "重建进程内引擎从磁盘保留进度和债");
            while (AdvanceReplay()) { }
            Check(replay.Debt == 5 && QuestionKey(replay.CurrentQuestion) == current, "磁盘恢复后重放不会重复计账");
            Pass("跨词库保留进度，从磁盘恢复后重复观测不增加题数");
            File.WriteAllLines(Path.Combine(data, "restart-fixture.txt"), new[] { replayFolder, Convert.ToBase64String(Encoding.UTF8.GetBytes(current)), first.SenseId });

            bool captured = WindowCapture.TryCapture(mainHandle, out var ownWindowImage, out var captureReason);
            for (int retry = 0; !captured && retry < 5; retry++)
            {
                await Task.Delay(120);
                captured = WindowCapture.TryCapture(mainHandle, out ownWindowImage, out captureReason);
            }
            Check(captured, "捕获选定测试窗口: " + captureReason);
            Check(ownWindowImage.PixelWidth > 0 && ownWindowImage.PixelHeight > 0, "窗口抓取结果含像素");
            Pass($"选定 WPF 测试窗的客户区抓取 {ownWindowImage.PixelWidth}×{ownWindowImage.PixelHeight} · {captureReason}");

        }

        private static string ProbeSelectedGame(IntPtr target)
        {
            var detector = new StrongholdAutoVision();
            try
            {
                string reason = "没有帧";
                for (int retry = 0; retry < 5; retry++)
                {
                    if (WindowCapture.TryCapture(target, out var source, out reason))
                    {
                        var reading = detector.Read(source);
                        return $"实时选中窗口客户区 {source.PixelWidth}×{source.PixelHeight} · {reading.Phase} · 回合 {reading.Round?.ToString() ?? "待确认"} · 冲线 {reading.Leak?.ToString() ?? "待确认"} · {reading.Reason}";
                    }
                    System.Threading.Thread.Sleep(130);
                }
                return "实时客户端截取待确认 · " + reason;
            }
            finally { WindowCapture.Close(target); }
        }

        internal void RunRestartAcceptance()
        {
            var facts = File.ReadAllLines(Path.Combine(data, "restart-fixture.txt"));
            using (var restarted = new StudyEngine(facts[0], vocabulary))
            {
                foreach (var step in ReplayStep.Load(defaultReplay))
                    for (int i = 0; i < step.Frames; i++) restarted.Observe(step.Frame);
                Check(restarted.Debt == 5 && QuestionKey(restarted.CurrentQuestion) == Encoding.UTF8.GetString(Convert.FromBase64String(facts[1])) && restarted.Progress.ContainsKey(facts[2]),
                    "重新启动便携 EXE 重放原局不重复计账，保留原题和进度");
                File.AppendAllText(Path.Combine(data, "result.txt"), "PASS 新 EXE 进程重启、重放、题目和进度持久化" + Environment.NewLine);
            }
        }

        private static async Task Invoke(Button button, int delay = 80)
        {
            var peer = new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer).Invoke();
            await Task.Delay(delay);
        }

        private ScreenArea GetFixtureBounds()
        {
            var origin = fixture.PointToScreen(new Point());
            var corner = fixture.PointToScreen(new Point(fixture.ActualWidth, fixture.ActualHeight));
            return new ScreenArea((int)origin.X, (int)origin.Y, (int)(corner.X - origin.X), (int)(corner.Y - origin.Y));
        }

        private static byte ReadOverlayOpacity(CardWindow page)
        {
            var visual = (FrameworkElement)page.Content;
            int width = (int)Math.Ceiling(visual.ActualWidth), height = (int)Math.Ceiling(visual.ActualHeight);
            var raster = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            raster.Render(visual);
            var pixel = new byte[4];
            raster.CopyPixels(new Int32Rect((int)(width * 0.025), height / 2, 1, 1), pixel, 4, 0);
            return pixel[3];
        }

        private static void CheckScaled(ScreenArea initial, ScreenArea resized, double scale, string label)
        {
            Check(Math.Abs(initial.Width * scale - resized.Width) <= 3 && Math.Abs(initial.Height * scale - resized.Height) <= 3,
                $"{label}应等比缩放，初始 {initial.Width}×{initial.Height}，缩放后 {resized.Width}×{resized.Height}，比例 {scale}");
        }

        private static void CheckOverlayPlacement(ScreenArea client, ScreenArea page, double topBar)
        {
            Check(page.Width > 0 && page.X >= client.X && page.Y > client.Y + client.Height * topBar
                && page.X + page.Width <= client.X + client.Width && page.Y + page.Height <= client.Y + client.Height,
                "页面位于客户区内并避开顶栏");
            Check(Math.Abs(page.Width * 416.0 / 330 - page.Height) <= 1, "页面保持设计宽高比");
        }

        private static string QuestionKey(Question question) => question?.Prompt + "|" + string.Join("|", question?.Options ?? Array.Empty<string>());
        private static void Check(bool condition, string what) { if (!condition) throw new InvalidOperationException(what); }
    }
}
