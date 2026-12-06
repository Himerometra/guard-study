using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GuardStudy.Vision
{
    internal sealed partial class StrongholdAutoVision
    {
        // Fractional locations measured from the default CN PC client. Numbers, markers and phase evidence
        // are evaluated independently. A layout alone never confirms a frame.
        private static readonly NormalizedRegion mode = Region(.077, .015, .101, .052);
        private static readonly NormalizedRegion modeRedText = Region(.106, .025, .076, .036);
        private static readonly NormalizedRegion roundBox = Region(.373, .032, .029, .026);
        private static readonly NormalizedRegion roundDigit = Region(.378, .035, .019, .021);
        private static readonly NormalizedRegion goldBadge = Region(.442, .015, .119, .042);
        private static readonly NormalizedRegion battleFraction = Region(.480, .026, .059, .035);
        private static readonly NormalizedRegion soloTower = Region(.604, .030, .017, .029);
        private static readonly NormalizedRegion runner = Region(.492, .054, .0176, .0232);
        private static readonly NormalizedRegion multiply = Region(.5075, .059, .008, .016);
        private static readonly NormalizedRegion leakDigit = Region(.5175, .057, .023, .016);
        private static readonly NormalizedRegion clock = Region(.884, .031, .071, .079);
        private static readonly NormalizedRegion ready = Region(.875, .116, .119, .096);
        private static readonly NormalizedRegion restBanner = Region(.433, .012, .137, .101);
        private static readonly NormalizedRegion inspect = Region(.890, .756, .029, .024);
        private static readonly NormalizedRegion inspectTextOcr = Region(.888, .754, .033, .031);
        private static readonly NormalizedRegion magnifier = Region(.896, .728, .018, .026);
        private static readonly NormalizedRegion hideDetails = Region(.912, .218, .086, .107);
        private static readonly NormalizedRegion modal = Region(.29, .19, .44, .45);
        private static readonly NormalizedRegion setupHeader = Region(.31, .01, .32, .09);
        private static readonly NormalizedRegion resultBanner = Region(.05, .215, .35, .24);
        private static readonly NormalizedRegion resultButton = Region(.755, .815, .241, .183);

        // Reduced shape features of the running-enemy and single-player tower icons. No game frame is embedded.
        private const string RunnerShape = "...XXX....." + "....X......" + "....XXXX..." + "...XXX.X..." + "..XXXX....."
            + "....XXX...." + "...XX.XX..X" + "...XX......" + "....X......";
        private const string TowerShape = "..........." + "...XXXXXXX." + "...XXXXXXX." + "....XXXXX.." + "....XXXX..."
            + "....XXXXX.." + "....XXXXX.." + "...XXXXXX.." + "....XXXXX..";
        private const string InspectIcon = "..........." + "...XXX....." + "..XX.XX...." + "..X...X...." + "..X...X...."
            + "..XX.XX...." + "...XXXXX..." + ".......XX.." + "...........";
        private const string InspectText = "..........." + "..........." + "..XXXX.XX.." + "..XXX.XXXX." + "..XXXX.XXX."
            + "..XXX.XXXX." + "..XXX..X.X." + "..XXX..X.X." + "...........";
        private static readonly Regex SoloLabel = new Regex(@"(?:规程等级|規程等級)[0-9]{1,2}|极速模拟|極速模擬|入门协议|入門協議",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex TeamLabel = new Regex(@"(?:标准|標準|险境|險境|绝境|絕境|终极|終極|联合|聯合|同盟)(?:模拟|模擬)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Digits = new Regex(@"^[0-9]{1,2}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex ProgressFraction = new Regex(@"^[0-9]{1,3}[/／][0-9]{1,3}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly string[] PrepWords = { "准备就绪", "準備就緒", "准备完成", "取消准备", "休息一下", "休整阶段" };
        private static readonly string[] StopWords = { "暂离模拟", "暫離模擬", "中止模拟", "继续模拟", "战斗超时", "断线重连", "重新连接", "战斗将重新进行", "指挥暂停", "完美作战", "作战结束" };
        private static readonly string[] SharedCombatWords = { "联防阶段", "聯防階段", "最终攻势", "最終攻勢" };
        private static readonly string[] ResultWords = { "模拟完成", "模拟中断", "模拟结束", "结算报告", "结算详情", "同盟结算" };
        private static readonly string[] SetupWords = { "确认本局信息", "选择策略", "自选编队", "选择编队", "确认编队", "选择盟约", "确认选择" };
        private static readonly string[] MatchSetupWords = { "确认本局信息", "选择策略", "确定自选编队" };

        private readonly ScreenOcr ocr = new ScreenOcr();
        private readonly Stopwatch time = Stopwatch.StartNew();
        private int? preparingRound;
        private int preparationFrames;
        private long preparationAt;
        private long verifiedModeAt = -10000;
        private long scannedModeAt = -10000;
        private long scannedModalAt = -10000;
        private long protocolStartAt = -10000;
        private string modeSignature;
        private bool verifiedTeam;
        private int openingRound = 1;
        private string nonBattlePhase;
        private bool matchSetup;
        private bool sharedCombat;
        private long lastFrameAt;
        private int? lastRound;

        internal static double TopBarBottom => 0.19;


        internal VisionReading Read(BitmapSource source)
        {
            double aspect = source == null ? 0 : source.PixelWidth / (double)source.PixelHeight;
            if (source == null || source.PixelWidth < 590 || source.PixelHeight < 328 || aspect < 1.66 || aspect > 2.36)
                return Unknown("默认识别等待可见的宽屏游戏客户区");

            long now = time.ElapsedMilliseconds;
            var frame = new HudFrame(source);
            bool badge = frame.Mask(goldBadge, Amber).Ratio >= .034;
            bool tower = frame.Mask(soloTower, Teal).Matches(TowerShape, .46);
            bool hasClock = frame.Mask(clock, Teal).Ratio >= .105;
            bool hasRoundBox = frame.Mask(roundBox, Grey).Ratio >= .43;
            int? round = hasRoundBox ? ReadNumber(frame.Mask(roundDigit, Dark), 1, 20) : null;
            var modeInk = frame.Mask(mode, ModeInk);
            bool cachedModeMatches = modeSignature != null && modeInk.Matches(modeSignature, .68);

            if (now - scannedModeAt >= (cachedModeMatches ? 850 : 260))
            {
                var text = ocr.Read(source, frame.Map(mode));
                scannedModeAt = now;
                if (!text.Available) return Unknown(text.Diagnostic);
                string label = Text(text);
                if (!SoloLabel.IsMatch(label) && !TeamLabel.IsMatch(label))
                {
                    var difficultyInk = frame.Mask(modeRedText, RedLabel);
                    if (IsUltimateMode(difficultyInk)) label = "终极模拟";
                    else
                    {
                        var labelImage = difficultyInk.NumberImage();
                        if (labelImage != null)
                            label = Text(ocr.Read(labelImage, Region(0, 0, 1, 1), OcrMode.SimplifiedChinese, 1));
                    }
                }
                bool soloLabel = SoloLabel.IsMatch(label), teamLabel = TeamLabel.IsMatch(label);
                if (soloLabel != teamLabel)
                {
                    verifiedModeAt = now;
                    verifiedTeam = teamLabel;
                    modeSignature = modeInk.Ratio >= .02 ? modeInk.Signature() : null;
                    openingRound = Has(label, "极速模拟", "極速模擬") ? 6 : 1;
                    cachedModeMatches = true;
                }
                else { verifiedModeAt = -10000; modeSignature = null; }
            }
            bool knownMode = now == verifiedModeAt || (cachedModeMatches && now - verifiedModeAt <= 1600);
            bool knownSoloMode = knownMode && !verifiedTeam;
            bool knownTeamMode = knownMode && verifiedTeam;
            bool solo = tower && knownSoloMode;

            if (now - scannedModalAt >= (badge && hasClock ? 450 : 750) || now - lastFrameAt > 700)
            {
                var text = ocr.Read(source, frame.Map(modal), OcrMode.SimplifiedChinese, .75);
                if (!text.Available) return Unknown(text.Diagnostic, round);
                string words = Text(text);
                if (Has(words, "协议启动", "協議啟動")) protocolStartAt = now;
                sharedCombat = Has(words, SharedCombatWords);
                nonBattlePhase = Has(words, StopWords) ? "Unknown" : Has(words, SetupWords) ? "Setup" : null;
                matchSetup = false;
                if (!hasRoundBox || !badge)
                {
                    var header = Text(ocr.Read(source, frame.Map(setupHeader)));
                    matchSetup = Has(header, MatchSetupWords);
                    if (Has(header, SetupWords)) nonBattlePhase = "Setup";
                    else if (nonBattlePhase == null && Has(Text(ocr.Read(source, frame.Map(resultBanner))), ResultWords) &&
                        Has(Text(ocr.Read(source, frame.Map(resultButton))), "返回主页", "返回主頁")) nonBattlePhase = "Results";
                }
                scannedModalAt = now;
            }
            lastFrameAt = now;
            if (nonBattlePhase != null)
            {
                ResetOwnCameraProof();
                ClearPreparation();
                return new VisionReading(nonBattlePhase, round, null, false, false, false, "默认识别 · 检测到暂停、准备或结算界面", matchSetup);
            }

            if (knownMode && round.HasValue && (Has(Text(ocr.Read(source, frame.Map(ready))), PrepWords) ||
                (!badge && Has(Text(ocr.Read(source, frame.Map(restBanner))), PrepWords))))
            {
                ResetOwnCameraProof();
                if (preparingRound != round) preparationFrames = 0;
                preparingRound = round;
                preparationFrames = Math.Min(3, preparationFrames + 1);
                preparationAt = now;
                if (lastRound.HasValue && round < lastRound) lastRound = null;
                return new VisionReading("Rest", round, null, false, false, false, "默认识别 · 休整", firstRound: openingRound);
            }

            bool watching = knownTeamMode && hasClock && HasSpectatorView(source, frame);
            if ((!badge && !(knownTeamMode && (sharedCombat || watching))) || !round.HasValue || (!solo && !knownTeamMode))
            {
                ResetOwnCameraProof();
                string missing = !knownMode ? "卫戍协议模式标签" : !knownTeamMode && !tower ? "本人生命值图标" : !round.HasValue ? "回合数字" : "作战进度牌";
                return Unknown("默认识别 · 待确认" + missing, round);
            }

            bool detailsButton = hasClock && frame.Mask(magnifier, Grey).Matches(InspectIcon, .52) &&
                (frame.Mask(inspect, Grey).Matches(InspectText, .54) || Has(Text(ocr.Read(source, frame.Map(inspectTextOcr))), "查看", "檢視"));
            bool battleUi = hasClock && (watching || detailsButton ||
                (knownTeamMode && badge && ProgressFraction.IsMatch(Text(ocr.Read(source, frame.Map(battleFraction), OcrMode.Latin)))) ||
                Has(Text(ocr.Read(source, frame.Map(hideDetails))), "隐藏", "隱藏"));
            if (!battleUi)
            {
                ResetOwnCameraProof();
                return Unknown("默认识别 · 待确认作战倒计时和作战详情按钮", round);
            }

            var icon = frame.Mask(runner, Orange);
            var cross = frame.Mask(multiply, Orange);
            var counter = frame.Mask(leakDigit, Orange);
            bool blank = icon.Ratio < .025 && cross.Ratio < .025 && counter.Ratio < .015;
            int? leak = blank ? 0 : icon.Matches(RunnerShape, .38) && cross.Ratio >= .04
                ? ReadNumber(counter, 0, 99) : null;

            bool start = preparingRound == round && preparationFrames >= 2 && now - preparationAt <= 5500;
            bool matchStart = round == openingRound && (start || now - protocolStartAt <= 8000);
            if (lastRound.HasValue && round.Value < lastRound.Value && !matchStart)
                return Unknown("默认识别 · 回合数字倒退，等待确认为新局", round);
            if (knownTeamMode)
            {
                if (sharedCombat) ResetOwnCameraProof();
                var ownership = sharedCombat
                    ? new MultiplayerReading(true, null, null, false, "联防／最终攻势 · 继续已有待背题，计数等待本人普通作战栏")
                    : ReadMultiplayer(source, frame, round.Value, leak, watching);
                lastRound = round;
                return new VisionReading("Battle", round, ownership.OwnLeak, matchStart,
                    (start || matchStart) && ownership.OwnLeak == 0, ownership.CounterTrusted, ownership.Reason,
                    firstRound: openingRound, practiceAllowed: ownership.CanShow);
            }
            if (sharedCombat) return Unknown("默认识别 · 领袖或联防计数不能用作本人累计冲线数", round);
            if (leak.HasValue) lastRound = round;
            string detail = !leak.HasValue ? "本人冲线图标或数字不清晰" : blank ? "本人冲线栏为空，读作 0" :
                "本人冲线图标与 ×数字匹配";
            return new VisionReading("Battle", round, leak, matchStart, (start || matchStart) && leak == 0, true, "默认识别 · " + detail, firstRound: openingRound);
        }

        private void ClearPreparation()
        {
            preparingRound = null;
            preparationFrames = 0;
        }

        private int? ReadNumber(InkMask mask, int minimum, int maximum)
        {
            if (mask.Ratio < .014 || mask.Ratio > .64) return null;
            int? shape = mask.ReadDigits();
            if (shape.HasValue) return shape.Value >= minimum && shape.Value <= maximum ? shape : null;
            var binary = mask.NumberImage();
            if (binary == null) return null;
            var text = ocr.Read(binary, Region(0, 0, 1, 1), OcrMode.Latin, 1);
            string value = Text(text);
            if (Digits.IsMatch(value) && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                && n >= minimum && n <= maximum) return n;
            return null;
        }

        private static VisionReading Unknown(string reason, int? round = null) => new VisionReading("Unknown", round, null, false, false, false, reason);
        private static NormalizedRegion Region(double x, double y, double width, double height) =>
            new NormalizedRegion { X = x, Y = y, Width = width, Height = height };
        private static bool Has(string value, params string[] terms) => terms.Any(value.Contains);
        private static string Text(OcrResult text) => text.Available
            ? string.Concat(string.Concat(text.Lines.Select(line => line.Text)).Where(ch => !char.IsWhiteSpace(ch))) : "";
        private static bool Grey(int r, int g, int b) => Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 23 && Math.Min(r, Math.Min(g, b)) > 105;
        private static bool Dark(int r, int g, int b) => Math.Max(r, Math.Max(g, b)) < 82;
        private static bool Teal(int r, int g, int b) => g > 112 && g - r > 62 && b - r > 42;
        private static bool Orange(int r, int g, int b) => r > 179 && r - g > 64 && g - b >= 29;
        private static bool Amber(int r, int g, int b) => r > 160 && g > 90 && r - g > 20 && g - b > 45;
        private static bool ModeInk(int r, int g, int b) => (r > 135 && r - g > 65 && r - b > 49) || Teal(r, g, b) || Grey(r, g, b);
        private static bool RedLabel(int r, int g, int b) => r > 133 && r - g > 65 && r - b > 49;

        private sealed class HudFrame
        {
            private const double ReferenceAspect = 2558.0 / 1464.0;
            private readonly BitmapSource image;
            internal HudFrame(BitmapSource frame) => image = frame.Format == PixelFormats.Bgr32 || frame.Format == PixelFormats.Bgra32
                ? frame : new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);

            internal NormalizedRegion Map(NormalizedRegion region)
            {
                double factor = ReferenceAspect * image.PixelHeight / image.PixelWidth;
                double anchor = region.X < .20 ? 0 : region.X >= .75 ? 1 : .5;
                double left = Math.Max(0, anchor + (region.X - anchor) * factor);
                double right = Math.Min(1, anchor + (region.X + region.Width - anchor) * factor);
                return Region(left, region.Y, right - left, region.Height);
            }

            internal InkMask Mask(NormalizedRegion region, Func<int, int, int, bool> isInk)
            {
                var rect = Map(region).ToPixels(image.PixelWidth, image.PixelHeight);
                var data = new byte[rect.Width * rect.Height * 4];
                image.CopyPixels(rect, data, rect.Width * 4, 0);
                var pixels = new bool[rect.Width * rect.Height];
                for (int i = 0; i < pixels.Length; i++) pixels[i] = isInk(data[4 * i + 2], data[4 * i + 1], data[4 * i]);
                return new InkMask(rect.Width, rect.Height, pixels);
            }
        }

        private sealed partial class InkMask
        {
            private readonly int width, height;
            private readonly bool[] pixels;
            internal double Ratio { get; }

            internal InkMask(int width, int height, bool[] pixels)
            {
                this.width = width;
                this.height = height;
                this.pixels = pixels;
                Ratio = pixels.Count(value => value) / (double)pixels.Length;
            }

            internal bool Matches(string shape, double threshold)
            {
                string actual = Signature();
                int intersection = 0, union = 0;
                for (int i = 0; i < shape.Length; i++)
                {
                    bool seen = actual[i] == 'X', expected = shape[i] == 'X';
                    if (seen || expected) union++;
                    if (seen && expected) intersection++;
                }
                return union != 0 && intersection / (double)union >= threshold;
            }

            internal int? ReadDigits() => HudDigits.Read(width, height, pixels);

            internal string Signature()
            {
                var shape = new char[99];
                for (int y = 0; y < 9; y++)
                for (int x = 0; x < 11; x++)
                {
                    int left = x * width / 11, right = Math.Max(left + 1, (x + 1) * width / 11);
                    int top = y * height / 9, bottom = Math.Max(top + 1, (y + 1) * height / 9);
                    int inside = 0;
                    for (int row = top; row < bottom; row++)
                    for (int col = left; col < right; col++)
                        if (pixels[row * width + col]) inside++;
                    shape[y * 11 + x] = inside >= (right - left) * (bottom - top) * .32 ? 'X' : '.';
                }
                return new string(shape);
            }

            internal BitmapSource NumberImage()
            {
                int left = width, right = -1, top = height, bottom = -1;
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (!pixels[y * width + x]) continue;
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
                if (right - left < 2 || bottom - top < 5) return null;
                int h = bottom - top + 1, w = right - left + 1;
                int scale = Math.Max(1, 48 / h);
                const int border = 14;
                int outW = w * scale + border * 2, outH = h * scale + border * 2;
                var output = Enumerable.Repeat((byte)255, outW * outH).ToArray();
                for (int y = border; y < outH - border; y++)
                for (int x = border; x < outW - border; x++)
                    if (pixels[(top + (y - border) / scale) * width + left + (x - border) / scale]) output[y * outW + x] = 0;
                return BitmapSource.Create(outW, outH, 96, 96, PixelFormats.Gray8, null, output, outW);
            }
        }
    }
}
