using System;
using System.IO;
using GuardStudy.Core;

namespace GuardStudy.Desktop
{
    internal static class MultiplayerLedgerChecks
    {
        internal static void Run(string data, Vocabulary vocabulary, Action<string> pass)
        {
            using (var ledger = new StudyEngine(Path.Combine(data, Guid.NewGuid().ToString("N")), vocabulary))
            {
                FrameResult Feed(int round, int? leaks, bool trusted = true, bool allowPractice = false)
                {
                    FrameResult result = null;
                    for (int i = 0; i < 3; i++)
                        result = ledger.Observe(new FrameObservation("joint-test", round, FramePhase.AutoBattle, leaks,
                            CounterTrusted: trusted, PracticeAllowed: allowPractice));
                    return result;
                }

                Feed(2, 0);
                Feed(2, 2);
                var original = ledger.CurrentQuestion;
                var watched = Feed(2, 49, false, true);
                Check(watched.Reading == null && watched.Added == 0 && ledger.Debt == 2 && ledger.CanShowCard
                    && ReferenceEquals(original, ledger.CurrentQuestion), "切到队友后要保留原题和待背量，队友数字不能进入日志读数");
                Check(ledger.Answer(original.CorrectIndex)?.Correct == true && ledger.Debt == 1, "观战可回答之前的待背题");
                Check(Feed(2, 4).Added == 0 && ledger.Debt == 1, "回到自己后高于水位的缺口不能追记");
                Check(Feed(2, 5).Added == 1 && ledger.Debt == 2, "恢复本人连续可见后只增加新的差量");
                Feed(3, 60, false, true);
                Check(ledger.LastRecordedRound("joint-test") == 2 && ledger.Debt == 2, "仅观战不能改写本人水位或最新确认回合");
                Feed(3, 0);
                Check(Feed(3, 1).Added == 1 && ledger.Debt == 3, "新回合本人的首个已确认漏怪计 1");
                ledger.Observe(new FrameObservation("joint-test", 3, FramePhase.Rest, 50, CounterTrusted: false, PracticeAllowed: true));
                Check(!ledger.CanShowCard && ledger.Debt == 3, "休整必须藏卡，即使上帧允许观战练习");
            }
            pass("多人账本：观战可答原题、队友数和未知数不进账、返回本人后从可信基线继续、新回合和休整正确处理");
        }

        private static void Check(bool condition, string error)
        {
            if (!condition) throw new InvalidDataException(error);
        }
    }
}
