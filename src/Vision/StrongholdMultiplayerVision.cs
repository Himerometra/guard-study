using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace GuardStudy.Vision
{
    internal sealed partial class StrongholdAutoVision
    {
        private static readonly NormalizedRegion spectatorRibbon = Region(.365, .775, .270, .170);
        private static readonly NormalizedRegion spectatorText = Region(.365, .78, .270, .155);
        private static readonly NormalizedRegion playerRoster = Region(0, .178, .0887, .487);
        private static readonly NormalizedRegion sharedLabel = Region(.345, .098, .310, .105);
        private static readonly Regex AccountTag = new Regex(@"[#＃]\s*[0-9０-９]{4}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private const string UltimateOwn = "..........." + "..........." + "......X...." + "..XXXXXXX.." + "..XXXXXXX.."
            + "..XXXXXXX.." + "..X.XXXXX.." + "..........." + "...........";
        private const string UltimateWatch = "..........." + "..........." + "......X...." + "..XXXXXXX.." + "..XXXXXXX.."
            + "..XXXXXXX.." + "....X.X.X.." + "..........." + "...........";
        private int? stableOwnSeat;
        private int confidentOwnViewFrames;

        private static bool IsUltimateMode(InkMask ink) => ink.Ratio >= .12 && ink.Ratio <= .33 &&
            (ink.Matches(UltimateOwn, .74) || ink.Matches(UltimateWatch, .74));

        private bool HasSpectatorView(BitmapSource source, HudFrame frame)
        {
            // Default Regulation UI uses an eye/name/back ribbon while the camera follows another player.
            // Lack of readable text in a detected ribbon is still a reason to distrust the center counter.
            var ribbonInk = frame.Mask(spectatorRibbon, RibbonTeal);
            bool ribbon = ribbonInk.HasHorizontalRibbon();
            bool eye = frame.Mask(playerRoster, EyeCyan).HasRosterEye();
            if (ribbon || eye) return true;
            string ribbonText = confidentOwnViewFrames < 2 ? Text(ocr.Read(source, frame.Map(spectatorText))) : "";
            return Has(ribbonText, "观战", "觀戰", "正在观看", "正在觀看", "返回自身", "返回我的") || AccountTag.IsMatch(ribbonText);
        }

        private MultiplayerReading ReadMultiplayer(BitmapSource source, HudFrame frame, int round, int? centerLeak, bool watching)
        {
            // During allied defense / boss fights the top number can be another player's remainder or a shared pressure metric.
            if (watching || Has(Text(ocr.Read(source, frame.Map(sharedLabel))), "层数叠加已禁用", "層數疊加已禁用", "联防阶段", "联合防卫", "最终攻势"))
            {
                ResetOwnCameraProof();
                return new MultiplayerReading(true, null, null, false, "观战／联防 · 本人累计冲线数未单独显示，继续已有待背题");
            }

            var marked = frame.Mask(playerRoster, SelfOutline).OwnRosterRows();
            int? seat = marked.Count == 1 ? (int?)marked[0] : null;
            if (!seat.HasValue)
            {
                ResetOwnCameraProof();
                return new MultiplayerReading(true, null, null, false, "多人 · 未唯一确认左栏本人标记，继续已有待背题");
            }
            if (seat != stableOwnSeat)
            {
                stableOwnSeat = seat;
                confidentOwnViewFrames = 0;
            }
            confidentOwnViewFrames = Math.Min(2, confidentOwnViewFrames + 1);
            if (confidentOwnViewFrames < 2)
                return new MultiplayerReading(true, null, seat, false, "多人 · 等待本人视角稳定");

            // The green own outline does not move to the spectated row. The view is usable only with
            // the default regular battle layout and the confirmed absence of the separate watch ribbon.
            var own = new PlayerSlotEvidence(seat.Value, selfMarked: true, viewed: true);
            return MultiplayerOwnership.Resolve(new[] { own }, null, true, round, centerLeak);
        }

        private void ResetOwnCameraProof()
        {
            stableOwnSeat = null;
            confidentOwnViewFrames = 0;
        }

        private static bool RibbonTeal(int r, int g, int b) => g >= 98 && g >= r + 42 && b >= r + 25 && g > b - 18;
        private static bool SelfOutline(int r, int g, int b) => g >= 132 && g >= r + 43 && g >= b + 16;
        private static bool EyeCyan(int r, int g, int b) => g >= 150 && b >= 117 && g - r >= 65 && b - r >= 57 && Math.Abs(g - b) <= 47;

        private sealed partial class InkMask
        {
            internal bool HasHorizontalRibbon()
            {
                // The spectator bar is a long filled color block, unlike an isolated cyan tile/effect.
                int minRun = (int)Math.Ceiling(width * .46);
                int matchingRows = 0;
                int requiredRows = Math.Max(3, (int)Math.Ceiling(height * .05));
                for (int y = 0; y < height; y++)
                {
                    int left = width, right = -1, hits = 0;
                    for (int x = 0; x < width; x++)
                    {
                        if (!pixels[y * width + x]) continue;
                        left = Math.Min(left, x); right = x; hits++;
                    }
                    int span = right - left + 1;
                    bool bar = span >= minRun && left < width * .32 && right > width * .68 && hits >= span * .70;
                    matchingRows = bar ? matchingRows + 1 : 0;
                    if (matchingRows >= requiredRows) return true;
                }
                return false;
            }

            internal IReadOnlyList<int> OwnRosterRows()
            {
                var found = new List<int>();
                // Default PC portrait stack, measured in screen-height units. The owner marker is
                // a green left edge, two short corner strokes and a separate green left pointer.
                for (int seat = 0; seat < 4; seat++)
                {
                    int top = RosterRowTop(seat);
                    int bottom = Math.Min(height - 1, top + (int)Math.Round(.228 * height));
                    int middle = (top + bottom) / 2;
                    int cornerSearch = Math.Max(2, (int)Math.Round(height * .031));
                    int left = VerticalEdge(top + cornerSearch, bottom - cornerSearch, .10, .25);
                    if (left < 0) continue;
                    int cornerRight = Math.Min(width - 1, left + (int)Math.Round(width * .215));
                    if (HasHorizontalEdge(left, cornerRight, Math.Max(0, top - cornerSearch), top + cornerSearch) &&
                        HasHorizontalEdge(left, cornerRight, bottom - cornerSearch, Math.Min(height - 1, bottom + cornerSearch)) &&
                        HasLeftPointer(left, middle))
                        found.Add(seat);
                }
                return found;
            }

            internal bool HasRosterEye()
            {
                int left = (int)Math.Round(width * .203), right = Math.Min(width - 1, (int)Math.Round(width * .465));
                int minLine = Math.Max(3, (int)Math.Round(width * .11));
                int minRows = Math.Max(2, (int)Math.Round(height * .011));
                for (int seat = 0; seat < 4; seat++)
                {
                    int top = RosterRowTop(seat) + (int)Math.Round(height * .006);
                    int bottom = Math.Min(height - 1, top + (int)Math.Round(height * .073));
                    int qualifyingRows = 0;
                    for (int y = top; y <= bottom; y++)
                    {
                        int run = 0, longest = 0;
                        for (int x = left; x <= right; x++)
                        {
                            run = pixels[y * width + x] ? run + 1 : 0;
                            longest = Math.Max(longest, run);
                        }
                        if (longest >= minLine && ++qualifyingRows >= minRows) return true;
                    }
                }
                return false;
            }

            private int RosterRowTop(int seat) => (int)Math.Round(height * (.031 + .232 * seat));

            private bool HasLeftPointer(int left, int middle)
            {
                int x1 = Math.Max(0, left - Math.Max(3, (int)Math.Round(width * .106)));
                int x2 = left - Math.Max(1, (int)Math.Round(width * .027));
                int band = Math.Max(1, (int)Math.Round(height * .027));
                int hits = 0, examined = 0;
                for (int y = Math.Max(0, middle - band); y <= Math.Min(height - 1, middle + band); y++)
                for (int x = x1; x <= x2; x++)
                {
                    examined++;
                    if (pixels[y * width + x]) hits++;
                }
                return examined > 0 && hits >= Math.Max(3, examined * .095);
            }

            private int VerticalEdge(int top, int bottom, double from, double to)
            {
                int best = -1, bestHits = (int)Math.Ceiling((bottom - top + 1) * .61) - 1;
                for (int x = (int)(width * from); x < (int)(width * to); x++)
                {
                    int hits = 0;
                    for (int y = top; y <= bottom; y++) if (pixels[y * width + x]) hits++;
                    if (hits > bestHits) { best = x; bestHits = hits; }
                }
                return best;
            }

            private bool HasHorizontalEdge(int left, int right, int top, int bottom)
            {
                for (int y = top; y <= bottom; y++)
                {
                    int hits = 0;
                    for (int x = left; x <= right; x++) if (pixels[y * width + x]) hits++;
                    if (hits >= (right - left + 1) * .48) return true;
                }
                return false;
            }
        }
    }
}
