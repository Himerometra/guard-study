using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GuardStudy.Core;

namespace GuardStudy.Desktop
{
    internal sealed class ReplayStep
    {
        internal FrameObservation Frame { get; }
        internal int Frames { get; }
        internal string Label { get; }

        internal ReplayStep(FrameObservation frame, int frames, string label)
        {
            Frame = frame;
            Frames = frames;
            Label = label;
        }

        internal static IReadOnlyList<ReplayStep> Load(string path)
        {
            return File.ReadLines(path).Where(line => line.Length != 0 && !line.StartsWith("#", StringComparison.Ordinal))
                .Select((line, index) => Parse(line, index + 1)).ToArray();
        }

        private static ReplayStep Parse(string line, int index)
        {
            var cells = line.Split('\t');
            if (cells.Length != 9 || !Enum.TryParse(cells[2], false, out FramePhase phase) || !Enum.IsDefined(typeof(FramePhase), phase))
                throw new FormatException($"第 {index} 条回放记录格式错误。");
            int? round = ParseOptional(cells[1]);
            int? leak = ParseOptional(cells[3]);
            int frames = int.Parse(cells[7], CultureInfo.InvariantCulture);
            if (frames < 1 || frames > 100) throw new FormatException("单步帧数必须在 1 到 100 之间。");
            return new ReplayStep(new FrameObservation(cells[0] == "-" ? null : "replay:" + cells[0], round, phase,
                leak, ParseBit(cells[4]), ParseBit(cells[5]), ParseBit(cells[6])), frames, cells[8]);
        }

        private static bool ParseBit(string value)
        {
            if (value == "1") return true;
            if (value == "0") return false;
            throw new FormatException("回放标记只能是 0 或 1。");
        }

        private static int? ParseOptional(string value) => value == "-" ? (int?)null : int.Parse(value, CultureInfo.InvariantCulture);
    }
}
