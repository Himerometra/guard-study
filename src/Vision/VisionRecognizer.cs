using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Media.Imaging;

namespace GuardStudy.Vision
{
    public sealed class VisionReading
    {
        public string Phase { get; }
        public int? Round { get; }
        public int? Leak { get; }
        public bool StartMarker { get; }
        public bool RoundStart { get; }
        public bool SelfMarker { get; }
        public bool MatchSetup { get; }
        public int FirstRound { get; }
        public bool PracticeAllowed { get; }
        public string Reason { get; }
        internal VisionReading(string phase, int? round, int? leak, bool startMarker, bool roundStart, bool selfMarker, string reason,
            bool matchSetup = false, int firstRound = 1, bool practiceAllowed = false)
        {
            Phase = phase; Round = round; Leak = leak; StartMarker = startMarker;
            RoundStart = roundStart; SelfMarker = selfMarker; Reason = reason; MatchSetup = matchSetup; FirstRound = firstRound;
            PracticeAllowed = practiceAllowed;
        }
    }

    public sealed class VisionRecognizer
    {
        private readonly VisionProfile profile;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private int? openingRound;
        private long openingAt;

        public VisionRecognizer(VisionProfile profile) => this.profile = profile;

        public void Reset() { openingRound = null; openingAt = 0; }

        public VisionReading Read(BitmapSource image)
        {
            if (!profile.IsUsable)
                return new VisionReading("Unknown", null, null, false, false, false, profile.LoadIssue ?? "校准未齐，实时计账暂停");
            if (image == null || !profile.AspectMatches(image))
                return new VisionReading("Unknown", null, null, false, false, false, "画面不可用或宽高比已改变");

            var frame = new FramePixels(image);
            var signatures = new Dictionary<NormalizedRegion, byte[]>();
            var scores = new Dictionary<CalibrationRole, double>();
            foreach (var marker in profile.Markers)
            {
                if (!signatures.TryGetValue(marker.Region, out var sample))
                    signatures[marker.Region] = sample = frame.Signature(marker.Region);
                double distance = FramePixels.MarkerDistance(marker.Fingerprint, sample);
                if (!scores.TryGetValue(marker.Role, out var previous) || distance < previous) scores[marker.Role] = distance;
            }
            double Score(CalibrationRole role) => scores.TryGetValue(role, out var distance) ? distance : 1.0;
            bool Match(CalibrationRole role) => Score(role) <= 0.105;

            bool start = Match(CalibrationRole.MatchStart);
            bool opening = Match(CalibrationRole.RoundStart);
            string veto = Match(CalibrationRole.Results) ? "Results" :
                Match(CalibrationRole.Setup) ? "Setup" : Match(CalibrationRole.Rest) ? "Rest" : null;
            var round = ReadNumber(frame, profile.Round);
            if (opening && round.HasValue && veto != "Results")
            { openingRound = round; openingAt = timer.ElapsedMilliseconds; }
            if (veto != null)
                return new VisionReading(veto, round, null, start, false, false,
                    "非作战标记已匹配" + (start ? " · 本局开局标记已匹配" : ""));
            if (!Match(CalibrationRole.Battle))
                return new VisionReading("Unknown", round, null, start, false, false,
                    $"作战标记未匹配（差异 {Score(CalibrationRole.Battle):F2}）");

            bool own = Match(CalibrationRole.Self) && !Match(CalibrationRole.OtherPlayer);
            if (!own)
                return new VisionReading("Unknown", round, null, start, false, false,
                    Match(CalibrationRole.OtherPlayer) ? "队友或观战标记匹配" :
                    $"本人顶栏标记未匹配（差异 {Score(CalibrationRole.Self):F2}）");
            bool recentOpening = round.HasValue && round == openingRound && timer.ElapsedMilliseconds - openingAt <= 2500;
            int? leak = ReadNumber(frame, profile.Leak);
            string explanation = !round.HasValue ? "作战画面匹配，回合数字待确认" :
                !leak.HasValue ? "作战和本人标记匹配，漏怪读数待确认" :
                recentOpening ? "作战、本人标记及回合开场信号匹配" : "作战和本人标记匹配";
            return new VisionReading("Battle", round, leak, start, recentOpening, true, explanation);
        }

        private static int? ReadNumber(FramePixels frame, NumberRegion location)
        {
            var fingerprint = frame.Signature(location.Region);
            var templateMatches = location.Samples.GroupBy(sample => sample.Value)
                .Select(group => new NumberDistance(group.Key, group.Min(sample => FramePixels.SignatureDistance(sample.Fingerprint, fingerprint))))
                .OrderBy(match => match.Distance).ToList();
            int? direct = Choose(templateMatches, 0.038, 0.029);

            var visibleGlyphs = frame.Glyphs(location.Region, location.Ink);
            if (visibleGlyphs.Count == 0 || visibleGlyphs.Count > 3) return direct;
            var trained = location.Samples.Where(sample => sample.Value.ToString().Length == sample.Glyphs.Count)
                .SelectMany(sample => sample.Value.ToString().Select((digit, i) => new { Digit = digit - '0', Shape = sample.Glyphs[i] }))
                .GroupBy(glyph => glyph.Digit).ToList();
            int combined = 0;
            foreach (byte[] glyph in visibleGlyphs)
            {
                var matches = trained.Select(group => new NumberDistance(group.Key, group.Min(sample => GlyphDistance(sample.Shape, glyph))))
                    .OrderBy(match => match.Distance).ToList();
                int? digit = Choose(matches, trained.Count < 8 ? 0.15 : 0.225, 0.10);
                if (!digit.HasValue) return direct;
                combined = combined * 10 + digit.Value;
            }
            if (direct.HasValue && direct != combined) return null;
            return combined;
        }

        private static int? Choose(List<NumberDistance> ordered, double limit, double minSeparation)
        {
            if (ordered.Count < 2 || ordered[0].Distance > limit ||
                ordered[1].Distance - ordered[0].Distance < minSeparation) return null;
            return ordered[0].Value;
        }

        private static double GlyphDistance(byte[] left, byte[] right)
        {
            int intersection = 0, union = 0;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != 0 || right[i] != 0) union++;
                if (left[i] != 0 && right[i] != 0) intersection++;
            }
            return union == 0 ? 1.0 : 1.0 - intersection / (double)union;
        }

        private sealed class NumberDistance
        {
            public readonly int Value;
            public readonly double Distance;
            public NumberDistance(int value, double distance) { Value = value; Distance = distance; }
        }
    }
}
