using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GuardStudy.Core;

namespace GuardStudy.Desktop
{
    internal static class CoreChecks
    {
        internal static void Run(string root, string data, Action<string> pass)
        {
            string packs = Path.Combine(root, "wordlists");
            string run = Directory.CreateDirectory(Path.Combine(data, "core", Guid.NewGuid().ToString("N"))).FullName;
            string samplePacks = Path.Combine(root, "tests", "fixtures", "legacy-wordlists");
            if (!Directory.Exists(samplePacks))
                throw new DirectoryNotFoundException("缺少固定样例验收夹具：" + samplePacks);
            Vocabulary vocabulary = Vocabulary.Load(samplePacks);
            CheckLeakReplay(vocabulary, Path.Combine(run, "replay"), pass);
            string continuity = Path.Combine(run, "continuity");
            CheckContinuity(vocabulary, continuity, pass);
            CheckGapAfterRestart(vocabulary, continuity, pass);
            CheckDurableState(vocabulary, Path.Combine(run, "durable"), pass);
            CheckVocabulary(samplePacks, run, pass);
            VocabularyPackChecks.Run(root, Path.Combine(run, "packs"), pass);
        }

        private static void CheckLeakReplay(Vocabulary vocabulary, string data, Action<string> pass)
        {
            using var engine = new StudyEngine(data, vocabulary);
            var first = Frame(1, 0, opening: true);
            Require(engine.Observe(first).Added == 0 && !engine.IsConfirmedBattle && !engine.CanShowCard,
                "单帧自动作战标志不足以显示浮窗");
            Require(Feed(engine, first, 2) == 0 && engine.IsConfirmedBattle && !engine.CanShowCard,
                "开场零债须等待第一笔漏怪");

            Require(Feed(engine, Frame(1, 2), 2) == 0 && engine.Debt == 0, "两帧数字仍不得记账");
            Require(Feed(engine, Frame(1, 2), 1) == 2 && engine.CanShowCard, "第三帧确认后应增加两道题");
            Question original = engine.CurrentQuestion;
            Require(Feed(engine, Frame(1, 5)) == 3 && Feed(engine, Frame(1, 5)) == 0 && engine.Debt == 5,
                "0→2→5→5 应只加五题");
            Require(SameQuestion(original, engine.CurrentQuestion), "再次漏怪不能替换当前题");
            pass("同回合 0→2→5→5 只加 5，首笔确认后派题，后续增量保留原题");

            Require(Feed(engine, Frame(1, 29), 1) == 0 && engine.LastFrame.PendingConfirmation,
                "孤立高值须进入待确认");
            Require(Feed(engine, Frame(1, 5)) == 0 && Feed(engine, Frame(1, 0)) == 0 && Feed(engine, Frame(1, 5)) == 0 &&
                engine.Debt == 5 && engine.LastFrame.ConfirmedHighest == 5, "单帧高值和同回合归零不能增加债务");
            pass("孤立 OCR 高值不入账，同回合 5→0→5 保留最高读数");

            Require(Feed(engine, Frame(1, 5, foreground: false), 1) == 0 && !engine.CanShowCard &&
                SameQuestion(original, engine.CurrentQuestion), "后台第一帧即隐藏并保留题目");
            Require(engine.Answer(original.CorrectIndex) == null && engine.Progress.Count == 0,
                "失焦不能消耗题目或修改进度");
            Require(Feed(engine, Frame(1, 5)) == 0 && engine.CanShowCard && SameQuestion(original, engine.CurrentQuestion),
                "恢复前台应继续原题及原选项顺序");

            engine.Collapse();
            Require(engine.IsCollapsed && !engine.CanShowCard, "手动收起后应隐藏");
            Require(Feed(engine, Frame(1, 5)) == 0 && !engine.CanShowCard, "同回合的后续帧不应重新弹出");
            engine.Resume();
            Require(engine.CanShowCard && SameQuestion(original, engine.CurrentQuestion), "手动恢复应继续原题");
            engine.Collapse();
            foreach (FramePhase phase in new[] { FramePhase.Rest, FramePhase.Setup, FramePhase.Settlement, FramePhase.Unknown })
            {
                Require(Feed(engine, Frame(1, null, phase), 1) == 0 && !engine.CanShowCard &&
                    SameQuestion(original, engine.CurrentQuestion), $"{phase} 阶段应隐藏并保留题目");
            }
            pass("失焦、休整、编队、结算、不明状态立即隐藏；恢复不换题，收起和恢复有效");

            Require(Feed(engine, Frame(2, 0, opening: true)) == 0 && engine.Debt == 5 && engine.CanShowCard &&
                SameQuestion(original, engine.CurrentQuestion), "新回合零读数只重置基线和收起状态");
            Require(Feed(engine, Frame(2, 1)) == 1 && engine.Debt == 6 && engine.LastFrame.ConfirmedHighest == 1,
                "新回合 0→1 应只加一题");
            Require(Feed(engine, Frame(1, 9)) == 0 && engine.Debt == 6, "迟到的旧回合帧不得计账");
            Require(Feed(engine, Frame(3, null)) == 0 && Feed(engine, Frame(2, 8)) == 0 && engine.Debt == 6,
                "数字不可读时已确认的新回合仍须拒绝旧回合读数");
            pass("下一回合 0→1 只加 1，待背数和原题跨回合保留，旧回合帧被忽略");
        }

        private static void CheckContinuity(Vocabulary vocabulary, string data, Action<string> pass)
        {
            using var engine = new StudyEngine(data, vocabulary);
            Require(Feed(engine, new FrameObservation("game-a", null, FramePhase.AutoBattle, 90)) == 0 &&
                engine.LastFrame.PendingConfirmation && !engine.CanShowCard, "回合身份不明时应该待确认");
            Require(Feed(engine, Frame(1, 90, trusted: false)) == 0 && engine.LastFrame.PendingConfirmation && !engine.CanShowCard,
                "队友或本人位置不明的数字不能入账");
            Require(Feed(engine, Frame(1, 5)) == 0 && engine.LastFrame.PendingConfirmation && engine.LastFrame.ConfirmedHighest == 5,
                "首次中途接入的既有数字只作基线");
            Require(Feed(engine, Frame(1, 6)) == 1 && engine.Debt == 1, "接入后连续观测到的增量仍应入账");
            Require(Feed(engine, Frame(1, 18), 2) == 0 && Feed(engine, Frame(1, null, FramePhase.Rest), 1) == 0 &&
                engine.LastFrame.PendingConfirmation && !engine.CanShowCard, "收尾不足三帧应提示读数待确认");
            Require(Feed(engine, Frame(1, null, foreground: false), 1) == 0, "失去连续观测后应暂停计账");
            Require(Feed(engine, Frame(1, 0)) == 0 && engine.LastFrame.PendingConfirmation && engine.LastFrame.ConfirmedHighest == 6,
                "重连后的低读数不能重新接通计账或覆盖持久化最高值");
            Require(Feed(engine, Frame(1, 9)) == 0 && engine.LastFrame.PendingConfirmation && engine.LastFrame.ConfirmedHighest == 9,
                "重连发现的缺口只能作为新观测基线");
            Require(Feed(engine, Frame(1, 10)) == 1 && engine.Debt == 2 && engine.LastFrame.PendingConfirmation,
                "重连后只记连续增量，此前缺口仍保持待确认");

            Require(Feed(engine, new FrameObservation("game-b", 1, FramePhase.AutoBattle, 0, RoundStartConfirmed: true)) == 0 &&
                Feed(engine, new FrameObservation("game-b", 1, FramePhase.AutoBattle, 1)) == 1 && engine.Debt == 3,
                "不同局的同回合数字应独立计账");
            string diagnostics = File.ReadAllText(Path.Combine(data, "recognition.tsv"));
            Require(diagnostics.Contains("待确认") && diagnostics.Contains("增量"), "诊断日志应说明待确认及入账原因");
            pass("本人归属不明、回合不明、首次中途接入、短尾帧、重连缺口均不补账，诊断有原因");
        }

        private static void CheckGapAfterRestart(Vocabulary vocabulary, string data, Action<string> pass)
        {
            using var reopened = new StudyEngine(data, vocabulary);
            Require(Feed(reopened, Frame(1, 10)) == 0 && reopened.Debt == 3 && reopened.LastFrame.PendingConfirmation,
                "重启后同回合的未确认缺口应保留，且不能再次记账");
            pass("重启后本回合漏数缺口仍显示待确认，既有读数不重复计账");
        }

        private static void CheckDurableState(Vocabulary vocabulary, string data, Action<string> pass)
        {
            Question pending;
            string answeredSense;
            using (var engine = new StudyEngine(data, vocabulary))
            {
                Feed(engine, Frame(1, 0, opening: true));
                Require(Feed(engine, Frame(1, 2)) == 2, "持久化测试的初始债务应为两题");
                Question before = engine.CurrentQuestion;
                string blockedWrite = Path.Combine(data, "study.json.new");
                Directory.CreateDirectory(blockedWrite);
                try
                {
                    ExpectWriteFailure(() => Feed(engine, Frame(1, 5)));
                    ExpectWriteFailure(() => engine.Answer(before.CorrectIndex));
                    Require(engine.Debt == 2 && engine.Progress.Count == 0 && SameQuestion(before, engine.CurrentQuestion),
                        "写盘失败不能提交计账或答题进度");
                }
                finally { Directory.Delete(blockedWrite); }

                Require(Feed(engine, Frame(1, 5), 1) == 3 && engine.Debt == 5, "恢复写盘后同一笔增量只提交一次");
                AnswerResult answer = engine.Answer((before.CorrectIndex + 1) % before.Options.Length);
                Require(answer != null && !answer.Correct && answer.CorrectAnswer == before.Options[before.CorrectIndex] &&
                    engine.Debt == 4 && engine.Progress[before.SenseId].Errors == 1, "答错应显示正确答案并且只扣一题");
                answeredSense = before.SenseId;
                pending = engine.CurrentQuestion;
                engine.SetPacks(new[] { "cet6", "academic" });
                Require(engine.Debt == 4 && SameQuestion(pending, engine.CurrentQuestion), "多选换库不增加题数或换掉未答题");
            }

            using (var reopened = new StudyEngine(data, vocabulary))
            {
                Require(reopened.Debt == 4 && reopened.Progress[answeredSense].Attempts == 1 &&
                    reopened.SelectedPacks.SequenceEqual(new[] { "cet6", "academic" }) && SameQuestion(pending, reopened.CurrentQuestion),
                    "重启需恢复漏怪债、进度、词库和待答题顺序");
                Require(Feed(reopened, Frame(1, 5)) == 0 && reopened.Debt == 4 && reopened.LastFrame.ConfirmedHighest == 5,
                    "重启后的同局同回合相同读数不能重复计账");
                Require(Feed(reopened, Frame(1, 6)) == 1 && reopened.Debt == 5, "重启后新的连续增量只加一题");
            }
            pass("本地写入失败时计账和答题均保持原状态，恢复后单次提交；重启恢复进度与最高读数");
        }

        private static void CheckVocabulary(string packs, string run, Action<string> pass)
        {
            string imports = Path.Combine(run, "import");
            string source = Path.Combine(run, "sample-import.csv");
            string csv = "id,en,zh,pos,context\r\n" +
                "import-approach-method,APPROACH,处理问题的方法,n.,处理问题时的一种路子\r\n" +
                "test-memoir,memoir,回忆录,n.,\"记录作者个人经历,可含\"\"引语\"\"\r\n第二行\"\r\n" +
                "test-lens,lens,透镜,n.,通过折射汇聚或发散光线的光学元件\r\n" +
                "test-volcano,volcano,火山,n.,喷发岩浆的地质构造\r\n" +
                "test-copper,copper,铜,n.,一种红色金属\r\n";
            File.WriteAllText(source, csv, new UTF8Encoding(true));
            Require(Vocabulary.ImportCsv(source, imports, packs) == 5 && Vocabulary.ImportCsv(source, imports, packs) == 0,
                "导入带 BOM、引号和换行的 CSV 应成功，重复导入须去重");
            Vocabulary vocabulary = Vocabulary.Load(packs, imports);
            int[] counts = { 44, 44, 44, 40, 32, 32, 32 };
            Require(vocabulary.Packs.Where(pack => pack.IsSample).Select(pack => pack.Count).SequenceEqual(counts) &&
                vocabulary.Senses.Count == 261, "七套样例与导入合并后的去重计数不符");
            Require(vocabulary.Senses.Single(sense => sense.English == "memoir").Context.Contains("经历,可含\"引语\" 第二行"),
                "CSV 引号、逗号、跨行语境应保留有效内容");
            WordSense approach = vocabulary.Senses.Single(sense => sense.Chinese == "处理问题的方法");
            WordSense movement = vocabulary.Senses.Single(sense => sense.English == "approach" && sense.PartOfSpeech == "v.");
            Require(approach.PackIds.Length == 5 && approach.Id != movement.Id && !movement.PackIds.Contains("imported"),
                "同词同义应跨库合并，动词义项独立");

            File.WriteAllText(source, "id,en,zh,pos,context\n" +
                "approach-method,approach,错误义项,n.,冲突示例\n", new UTF8Encoding(false));
            bool conflictRejected = false;
            try { Vocabulary.ImportCsv(source, imports, packs); }
            catch (InvalidDataException) { conflictRejected = true; }
            Require(conflictRejected && Vocabulary.Load(packs, imports).Senses.Count == 261,
                "冲突义项 ID 必须拒绝且保留旧导入库");
            pass("样例 268 行去重为 257 义项；带引号 CSV 可导入，重复和冲突 ID 均受控");

            DateTime now = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);
            using var engine = new StudyEngine(Path.Combine(run, "learning"), vocabulary, () => now);
            engine.SetPacks(new[] { "imported" });
            Feed(engine, Frame(1, 0, opening: true));
            Require(Feed(engine, Frame(1, 5)) == 5, "导入词库的五道练习需由五个漏怪派发");
            var directions = new HashSet<QuestionDirection>();
            for (int remaining = 5; remaining > 0; remaining--)
            {
                Question question = engine.CurrentQuestion;
                Require(question != null && question.Options.Length == 4 && question.Options.Distinct().Count() == 4,
                    "每题须给出四个互异选项");
                WordSense sense = vocabulary.Senses.Single(item => item.Id == question.SenseId);
                string answer = question.Direction == QuestionDirection.EnglishToChinese ? sense.Chinese : sense.English;
                Require(sense.PackIds.Contains("imported") && question.Options[question.CorrectIndex] == answer,
                    "正确选项须与选中词库的本义项一致");
                directions.Add(question.Direction);
                bool shared = sense.Id == approach.Id;
                if (shared)
                    Require(question.Prompt.Contains(sense.Context) && question.Prompt.Contains(sense.PartOfSpeech) &&
                        !question.Options.Contains(movement.Chinese), "同形词题干须有语境和词性，不使用另一义项作歧义选项");
                int index = shared ? (question.CorrectIndex + 1) % question.Options.Length : question.CorrectIndex;
                Require(engine.Answer(index)?.Correct == !shared && engine.Debt == remaining - 1, "每次答题只消费一笔题债");
            }
            Require(directions.Count == 2 && engine.Debt == 0 && engine.CurrentQuestion == null &&
                engine.Progress[approach.Id].DueUtc == now.AddMinutes(10) && !engine.Progress.ContainsKey(movement.Id),
                "双向出题都须出现，错题安排复习且不同义项互不污染");

            engine.SetPacks(new[] { "cet6", "academic" });
            Require(engine.Progress[approach.Id].Attempts == 1 && engine.Debt == 0, "换库不能丢进度或凭空产生题债");
            now = now.AddMinutes(11);
            Require(Feed(engine, Frame(1, 6)) == 1 && engine.CurrentQuestion?.SenseId == approach.Id,
                "同义项换库后仍应优先复习到期词，其余名额由新词补齐");
            pass("英选中、中选英均通过，四选项互异；答错扣 1 并给正确答案，换库后同义项到期优先复习");
        }

        private static FrameObservation Frame(int round, int? value, FramePhase phase = FramePhase.AutoBattle,
            bool foreground = true, bool trusted = true, bool opening = false) =>
            new FrameObservation("game-a", round, phase, value, foreground, trusted, opening);

        private static int Feed(StudyEngine engine, FrameObservation frame, int frames = 3)
        {
            int total = 0;
            for (int index = 0; index < frames; index++)
                total += engine.Observe(frame).Added;
            return total;
        }

        private static bool SameQuestion(Question expected, Question actual) =>
            expected != null && actual != null && expected.SenseId == actual.SenseId && expected.Prompt == actual.Prompt &&
            expected.CorrectIndex == actual.CorrectIndex && expected.Direction == actual.Direction && expected.Options.SequenceEqual(actual.Options);

        private static void ExpectWriteFailure(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("写入被目录挡住时应报告 I/O 错误");
        }

        private static void Require(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }
    }
}
