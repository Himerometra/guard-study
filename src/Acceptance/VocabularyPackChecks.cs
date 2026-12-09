using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using GuardStudy.Core;

namespace GuardStudy.Desktop
{
    internal static class VocabularyPackChecks
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly DateTime FixedNow = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);

        internal static void Run(string root, string data, Action<string> pass)
        {
            Directory.CreateDirectory(data);
            CheckInstalledPacks(root, Path.Combine(data, "installed"), pass);
            CheckMigrationAndRecovery(Path.Combine(data, "migration"), pass);
            CheckReviewedAliases(root, Path.Combine(data, "reviewed-aliases"), pass);
            CheckLargeHistory(Path.Combine(data, "large-history"), pass);
            CheckSeedAndExhaustion(Path.Combine(data, "seed"), pass);
            CheckConflictAndContext(Path.Combine(data, "conflicts"), pass);
            CheckSmallSelection(Path.Combine(data, "small"), pass);
            CheckIndependentImports(root, Path.Combine(data, "imports"), pass);
        }

        private static void CheckInstalledPacks(string root, string data, Action<string> pass)
        {
            var timer = Stopwatch.StartNew();
            Vocabulary vocabulary = Vocabulary.Load(Path.Combine(root, "wordlists"));
            long loadMilliseconds = timer.ElapsedMilliseconds;
            string[] ids = { "cet4", "cet6", "kaoyan", "ielts" };
            Require(vocabulary.Warnings.Count == 0, "正式内置词包不应有加载警告：" + string.Join("；", vocabulary.Warnings));
            foreach (string id in ids)
            {
                WordPack pack = vocabulary.Packs.Single(item => item.Key == id);
                Require(!pack.IsSample && pack.Count > 1000 && pack.LemmaCount > 1000, id + " 应加载真实规模的独立考试词包");
                WordSense[] members = vocabulary.Senses.Where(item => item.PackIds.Contains(id)).ToArray();
                Require(pack.Count == members.Length && pack.LemmaCount == members.Select(item => item.NormalizedEnglish).Distinct().Count(),
                    id + " 的词形/义项统计应与实际加载结果一致");
                var allowedEnglish = new HashSet<string>(members.Select(item => item.English), StringComparer.Ordinal);
                var allowedChinese = new HashSet<string>(members.Select(item => item.Chinese), StringComparer.Ordinal);
                using var engine = new StudyEngine(Path.Combine(data, id), vocabulary, () => FixedNow);
                engine.SetPacks(new[] { id });
                Feed(engine, 0);
                Feed(engine, 24);
                var targets = new HashSet<string>(StringComparer.Ordinal);
                var directions = new HashSet<QuestionDirection>();
                long maximumAnswerMilliseconds = 0;
                for (int index = 0; index < 24; index++)
                {
                    Question question = engine.CurrentQuestion;
                    Require(question != null, id + " 真实词库应能连续出题：" + engine.QuestionAvailabilityMessage);
                    WordSense target = members.SingleOrDefault(item => item.Id == question.SenseId);
                    Require(target != null && targets.Add(target.Id), id + " 应只出所选词库内的新义项且不重复");
                    Require(question.Options.Length == 4 && question.Options.Select(Vocabulary.Normalize).Distinct().Count() == 4,
                        "每题应有四个规范化后互异的选项");
                    bool chineseToEnglish = question.Direction == QuestionDirection.ChineseToEnglish;
                    var allowed = chineseToEnglish ? allowedEnglish : allowedChinese;
                    Require(question.Options.All(allowed.Contains), id + " 的全部选项必须来自所选词库");
                    Require(question.Options[question.CorrectIndex] == (chineseToEnglish ? target.English : target.Chinese),
                        "正确索引应对应目标义项");
                    directions.Add(question.Direction);
                    timer.Restart();
                    engine.Answer(question.CorrectIndex);
                    maximumAnswerMilliseconds = Math.Max(maximumAnswerMilliseconds, timer.ElapsedMilliseconds);
                }
                Require(directions.Count == 2 && engine.Debt == 0 && engine.CurrentQuestion == null,
                    id + " 双向题应覆盖且每次答题只消耗一题");
                pass(id + "：" + pack.LemmaCount + " 词形 / " + pack.Count + " 义项，24 题双向选项均来自所选库；单次答题及持久化最大 " + maximumAnswerMilliseconds + " ms");
            }
            Require(vocabulary.Senses.Any(sense => ids.All(sense.PackIds.Contains)), "正式词包应存在跨四库共享的稳定义项");
            pass("四套正式词包合并加载 " + vocabulary.Senses.Count + " 个义项，用时 " + loadMilliseconds + " ms（本机观测值）");
        }

        private static void CheckMigrationAndRecovery(string data, Action<string> pass)
        {
            TestWord[] words = BasicWords();
            string packs = Path.Combine(data, "wordlists");
            WritePack(packs, "cet4", words);
            WritePack(packs, "cet6", words);
            Vocabulary vocabulary = Vocabulary.Load(packs);
            string legacyId = LegacyHash(words[0]);
            string live = Path.Combine(data, "live");
            Directory.CreateDirectory(live);
            var oldQuestion = new Question(legacyId, "旧版待答题 [n.]", new[] { "河流", "苹果", "医生", "音乐" }, 1,
                QuestionDirection.EnglishToChinese);
            var old = new LegacyState
            {
                Debt = 2, Question = oldQuestion, Packs = new[] { "removed-pack", "cet4" },
                Progress = new Dictionary<string, LearningProgress>
                {
                    { legacyId, new LearningProgress(2, 1, 0, FixedNow.AddMinutes(-10)) },
                    { "unmapped-old-history", new LearningProgress(7, 2, 1, FixedNow.AddDays(1)) }
                }
            };
            WriteJson(Path.Combine(live, "study.json"), old);
            Question pending;
            using (var engine = new StudyEngine(live, vocabulary, () => FixedNow))
            {
                Require(engine.Progress[words[0].Id].Attempts == 2 && !engine.Progress.ContainsKey(legacyId),
                    "旧文字哈希进度应按明确映射迁移到稳定义项编号");
                Require(engine.Progress["unmapped-old-history"].Attempts == 7, "未能确定映射的历史记录必须保留");
                Require(engine.SelectedPacks.SequenceEqual(new[] { "cet4" }) && SameQuestion(oldQuestion, engine.CurrentQuestion),
                    "缺失词库应被过滤，但在途旧题的题干、选项和编号快照不能改变");
                Feed(engine, 0);
                Require(engine.Answer(1)?.Correct == true && engine.Progress[words[0].Id].Attempts == 3 &&
                    !engine.Progress.ContainsKey(legacyId) && engine.Debt == 1, "旧题答后应记入新义项进度且只扣一题");
                pending = engine.CurrentQuestion;
                engine.SetPacks(new[] { "cet6" });
                Require(SameQuestion(pending, engine.CurrentQuestion) && engine.Progress[words[0].Id].Attempts == 3,
                    "跨库切换应共享义项进度并保留已经发出的题");
            }
            Require(File.ReadAllText(Path.Combine(live, "study.json")).Contains("\"SchemaVersion\":2"), "升级状态应写明 schema 版本");
            using (var reopened = new StudyEngine(live, vocabulary, () => FixedNow))
            {
                Require(SameQuestion(pending, reopened.CurrentQuestion) && reopened.SelectedPacks.SequenceEqual(new[] { "cet6" }) &&
                    reopened.Progress[words[0].Id].Attempts == 3, "重启必须恢复旧题答后的进度与当前题快照");
                string replacement = Path.Combine(data, "replacement");
                WritePack(replacement, "another-pack", words);
                reopened.ReplaceVocabulary(Vocabulary.Load(replacement));
                Require(reopened.SelectedPacks.SequenceEqual(new[] { "another-pack" }) && SameQuestion(pending, reopened.CurrentQuestion) &&
                    reopened.Progress[words[0].Id].Attempts == 3 && reopened.Progress.ContainsKey("unmapped-old-history"),
                    "所选词库全部移除时应回退可用词库并完整保留历史和当前题");
            }
            pass("旧版无 schema 记录迁移、未映射历史保留、缺失词库恢复、在途旧题答后归档、跨库共享及重启恢复通过");
        }

        private static void CheckReviewedAliases(string root, string data, Action<string> pass)
        {
            Vocabulary oldVocabulary = Vocabulary.Load(Path.Combine(root, "tests", "fixtures", "legacy-wordlists"));
            Vocabulary current = Vocabulary.Load(Path.Combine(root, "wordlists"));
            TestLegacyAlias[] aliases;
            using (var input = File.OpenRead(Path.Combine(root, "wordlists", "legacy-sense-aliases.json")))
                aliases = (TestLegacyAlias[])new DataContractJsonSerializer(typeof(TestLegacyAlias[])).ReadObject(input);
            Require(aliases.Length == 121, "首版人工审核迁移表应包含 121 条明确义项映射");
            foreach (TestLegacyAlias alias in aliases)
            {
                WordSense original = oldVocabulary.Senses.Single(sense => sense.SourceIds.Contains(alias.SourceId));
                string recomputed = LegacyHash(new TestWord(original.SourceIds[0], original.English, original.Chinese, original.PartOfSpeech));
                Require(recomputed == original.Id && recomputed == alias.LegacyId,
                    "迁移表的旧哈希应由真实原 CSV 的词形、释义、词性重算得到：" + alias.SourceId);
                Require(current.LegacyIdMap.TryGetValue(recomputed, out string target) && target == alias.CanonicalId &&
                    current.Senses.Any(sense => sense.Id == target), "真实迁移表必须全部指向当前加载的规范义项：" + alias.SourceId);
            }
            WordSense mental = oldVocabulary.Senses.Single(sense => sense.SourceIds.Contains("stress-mental"));
            string mentalCanonical = current.LegacyIdMap[mental.Id];
            WordSense mentalTarget = current.Senses.Single(sense => sense.Id == mentalCanonical);
            Require(mentalCanonical.StartsWith("ecdict-", StringComparison.Ordinal) && mentalTarget.English == "stress" && mentalTarget.PartOfSpeech == "n.",
                "精神压力旧义项应明确迁移到新版 stress 名词义项");
            WordSense admit = oldVocabulary.Senses.Single(sense => sense.SourceIds.Contains("acknowledge-admit"));
            string admitCanonical = current.LegacyIdMap[admit.Id];
            Require(admitCanonical.StartsWith("ecdict-", StringComparison.Ordinal) && current.Senses.Single(sense => sense.Id == admitCanonical).English == "acknowledge",
                "承认义的 acknowledge 应迁移到明确审核的目标义项");
            string[] protectedSources = { "stress-mechanics", "strain-deformation", "fatigue-cyclic", "acknowledge-credit" };
            WordSense[] protectedSenses = protectedSources.Select(source => oldVocabulary.Senses.Single(sense => sense.SourceIds.Contains(source))).ToArray();
            foreach (WordSense original in protectedSenses)
            {
                Require((!current.LegacyIdMap.TryGetValue(original.Id, out string target) || target == original.Id) &&
                    current.Senses.Any(sense => sense.Id == original.Id && sense.Chinese == original.Chinese),
                    "应力、应变、循环疲劳和论文致谢须保留独立原义项，不能按英文合并：" + original.English + " / " + original.Chinese);
            }
            Require(protectedSenses[0].Id != mentalCanonical && protectedSenses[3].Id != admitCanonical,
                "stress 专业义与精神压力、acknowledge 致谢与承认不能共用进度编号");

            Directory.CreateDirectory(data);
            var snapshot = new Question(mental.Id, "stress [n.]\n考试临近时感到的紧张负担",
                new[] { "精神压力", "横梁", "透镜", "应变" }, 0, QuestionDirection.EnglishToChinese);
            var old = new LegacyState
            {
                Debt = 1, Question = snapshot, Packs = new[] { "cet4", "structures", "materials", "academic" },
                Progress = new Dictionary<string, LearningProgress>
                {
                    { mental.Id, new LearningProgress(2, 1, 0, FixedNow.AddMinutes(-10)) },
                    { mentalCanonical, new LearningProgress(3, 0, 2, FixedNow.AddDays(3)) },
                    { admit.Id, new LearningProgress(4, 1, 1, FixedNow.AddDays(1)) },
                    { "unmapped-review-regression", new LearningProgress(9, 2, 1, FixedNow.AddDays(2)) }
                }
            };
            foreach (WordSense original in protectedSenses)
                old.Progress.Add(original.Id, new LearningProgress(7, 1, 1, FixedNow.AddDays(2)));
            WriteJson(Path.Combine(data, "study.json"), old);
            using (var engine = new StudyEngine(data, current, () => FixedNow))
            {
                LearningProgress merged = engine.Progress[mentalCanonical];
                Require(merged.Attempts == 5 && merged.Errors == 1 && merged.ConsecutiveCorrect == 0 && merged.DueUtc == FixedNow.AddMinutes(-10) &&
                    !engine.Progress.ContainsKey(mental.Id), "真实别名映射应合并旧/新记录计数，并保留较保守连对数和较早复习时间");
                Require(engine.Progress[admitCanonical].Attempts == 4 && !engine.Progress.ContainsKey(admit.Id) &&
                    protectedSenses.All(sense => engine.Progress[sense.Id].Attempts == 7) &&
                    engine.Progress["unmapped-review-regression"].Attempts == 9,
                    "承认进度应迁移，四种受保护义项及未映射历史应独立完整保留");
                Require(SameQuestion(snapshot, engine.CurrentQuestion), "真实旧在途题的义项编号、题干和选项快照不能在升级时改变");
                Feed(engine, 0);
                Require(engine.Answer(0)?.Correct == true && engine.Progress[mentalCanonical].Attempts == 6 && engine.Debt == 0 &&
                    protectedSenses.All(sense => engine.Progress[sense.Id].Attempts == 7),
                    "真实旧题作答只能归入精神压力对应的新记录，不能污染专业义项");
            }
            using var reopened = new StudyEngine(data, current, () => FixedNow);
            Require(reopened.Progress[mentalCanonical].Attempts == 6 && reopened.Progress[admitCanonical].Attempts == 4 &&
                protectedSenses.All(sense => reopened.Progress[sense.Id].Attempts == 7) &&
                reopened.Progress["unmapped-review-regression"].Attempts == 9 && reopened.Debt == 0,
                "真实别名迁移和旧题作答结果应在重启后保持，不能再次重复合并");
            pass("真实 121 条审核别名全部应用；精神压力/承认迁移，应力/应变/循环疲劳/致谢独立保护，旧新记录合并及在途题重启归档通过");
        }

        private static void CheckLargeHistory(string data, Action<string> pass)
        {
            string packs = Path.Combine(data, "wordlists"), live = Path.Combine(data, "live");
            WritePack(packs, "cet4", BasicWords());
            Vocabulary vocabulary = Vocabulary.Load(packs);
            Directory.CreateDirectory(live);
            var old = new LegacyState { Debt = 1 };
            for (int index = 0; index < 15000; index++)
                old.Progress.Add("archived-sense-" + index, new LearningProgress(2, 0, 2, FixedNow.AddDays(3)));
            WriteJson(Path.Combine(live, "study.json"), old);
            using (var engine = new StudyEngine(live, vocabulary, () => FixedNow))
            {
                Require(engine.Progress.Count == 15000, "大型历史进度升级不能受小型序列化图限制或丢失归档义项");
                Feed(engine, 0);
                Require(engine.CurrentQuestion != null, "存在大量历史记录时仍应能正常出新词");
                engine.Answer(engine.CurrentQuestion.CorrectIndex);
                Require(engine.Progress.Count == 15001 && engine.Debt == 0, "大型历史应支持追加答题并持久化");
            }
            using var reopened = new StudyEngine(live, vocabulary, () => FixedNow);
            Require(reopened.Progress.Count == 15001 && reopened.Debt == 0, "大型历史答题后重启不应丢记录或重复题量");
            pass("15,000 条历史进度迁移、追加答题、原子保存及重启通过");
        }

        private static void CheckSeedAndExhaustion(string data, Action<string> pass)
        {
            string packs = Path.Combine(data, "wordlists");
            WritePack(packs, "cet4", BasicWords());
            Vocabulary vocabulary = Vocabulary.Load(packs);
            string leftPath = Path.Combine(data, "left"), rightPath = Path.Combine(data, "right");
            using (var initial = new StudyEngine(leftPath, vocabulary, () => FixedNow)) { }
            Directory.CreateDirectory(rightPath);
            File.Copy(Path.Combine(leftPath, "study.json"), Path.Combine(rightPath, "study.json"));
            using var left = new StudyEngine(leftPath, vocabulary, () => FixedNow);
            Feed(left, 0); Feed(left, 8);
            using (var initial = new StudyEngine(rightPath, vocabulary, () => FixedNow))
            { Feed(initial, 0); Feed(initial, 8); }
            for (int index = 0; index < BasicWords().Length; index++)
            {
                using var right = new StudyEngine(rightPath, vocabulary, () => FixedNow);
                Feed(right, 8);
                Require(left.CurrentQuestion != null && right.CurrentQuestion != null &&
                    left.CurrentQuestion.SenseId == right.CurrentQuestion.SenseId, "持久化随机种子应让重启前后保持相同的新词顺序");
                left.Answer(left.CurrentQuestion.CorrectIndex);
                right.Answer(right.CurrentQuestion.CorrectIndex);
            }
            Require(left.CurrentQuestion == null && left.Debt == 3 && left.QuestionAvailabilityMessage.Contains("暂无新词或到期复习"),
                "新词用完且复习未到期时应明确说明原因、保留题量而不强行提前复习");
            pass("随机新词顺序跨逐题重启一致；学完且无到期复习时保留题量并显示明确状态");
        }

        private static void CheckConflictAndContext(string data, Action<string> pass)
        {
            string packs = Path.Combine(data, "wordlists");
            var words = BasicWords().Concat(new[]
            {
                new TestWord("poly-bank", "bank", "银行", "n.", "", "n. 银行；河岸", new[] { "银行", "河岸" }),
                new TestWord("poly-shore", "shore", "岸边", "n.", "", "n. 河岸", new[] { "河岸" }),
                new TestWord("masked-memo", "memorandum", "备忘录", "n.", "Read the memorandum carefully.", "备忘录", null, new[] { "zh-en" })
            }).ToArray();
            WritePack(packs, "cet4", words);
            Vocabulary vocabulary = Vocabulary.Load(packs);
            using var engine = new StudyEngine(Path.Combine(data, "live"), vocabulary, () => FixedNow);
            Feed(engine, 0); Feed(engine, words.Length);
            bool sawBank = false, sawShore = false, sawMasked = false;
            for (int index = 0; index < words.Length; index++)
            {
                Question question = engine.CurrentQuestion;
                Require(question != null, "多义冲突夹具应仍有足够无歧义选项");
                if (question.SenseId == "poly-bank")
                {
                    sawBank = true;
                    Require(!question.Options.Contains("岸边") && !question.Options.Contains("shore"), "目标词完整义项中的同义项不能作为干扰项");
                }
                if (question.SenseId == "poly-shore")
                {
                    sawShore = true;
                    Require(!question.Options.Contains("银行") && !question.Options.Contains("bank"), "冲突排除应双向有效，不能只比较短释义");
                }
                if (question.SenseId == "masked-memo")
                {
                    sawMasked = true;
                    Require(question.Direction == QuestionDirection.ChineseToEnglish &&
                        question.Prompt.IndexOf("memorandum", StringComparison.OrdinalIgnoreCase) < 0 && question.Prompt.Contains("____"),
                        "仅允许中选英的词条应遵守方向，且例句中不能直接泄露英文答案");
                }
                engine.Answer(question.CorrectIndex);
            }
            Require(sawBank && sawShore && sawMasked, "冲突与遮蔽验收必须实际覆盖目标词");
            pass("完整多义释义/冲突键双向排除，以及单向词条和英文例句答案遮蔽通过");
        }

        private static void CheckSmallSelection(string data, Action<string> pass)
        {
            string packs = Path.Combine(data, "wordlists");
            WritePack(packs, "cet4", BasicWords().Take(2).ToArray());
            WritePack(packs, "cet6", BasicWords());
            Vocabulary vocabulary = Vocabulary.Load(packs);
            using var engine = new StudyEngine(Path.Combine(data, "live"), vocabulary, () => FixedNow);
            Feed(engine, 0); Feed(engine, 3);
            Require(engine.CurrentQuestion == null && engine.Debt == 3 && engine.QuestionAvailabilityMessage.Contains("不足四个"),
                "只选小词库时不得暗中向未选词库借用干扰项");
            for (int index = 0; index < 50; index++) Feed(engine, 3);
            Require(engine.CurrentQuestion == null && engine.Debt == 3, "无可出题时重复观测不能重复记账或扣题");
            engine.SetPacks(new[] { "cet4", "cet6" });
            Require(engine.CurrentQuestion != null && engine.Debt == 3, "扩大所选范围后应恢复出题并保留原题量");
            pass("小词库不给未选词库出场；反复观测与增选词库均保持题量一致");
        }

        private static void CheckIndependentImports(string root, string data, Action<string> pass)
        {
            Directory.CreateDirectory(data);
            string builtins = Path.Combine(root, "tests", "fixtures", "legacy-wordlists");
            string imports = Path.Combine(data, "installed"), firstFile = Path.Combine(data, "我的词库.csv"), secondFile = Path.Combine(data, "阅读词库.csv");
            TestWord[] words =
            {
                new TestWord("own-gazebo", "gazebo", "凉亭"), new TestWord("own-telescope", "telescope", "望远镜"),
                new TestWord("own-marble", "marble", "大理石"), new TestWord("own-meadow", "meadow", "草地"),
                new TestWord("own-compass", "compass", "指南针")
            };
            WriteCsv(firstFile, words);
            CsvPackImportResult first = Vocabulary.ImportCsvPack(firstFile, imports, builtins);
            Require(!first.Updated && first.Count == 5, "首次独立导入应生成五条有效义项的新词库");
            Vocabulary loaded = Vocabulary.Load(builtins, imports);
            string gazebo = loaded.Senses.Single(sense => sense.English == "gazebo").Id;
            WriteCsv(secondFile, new[] { words[1], new TestWord("own-lantern", "lantern", "灯笼"),
                new TestWord("own-rabbit", "rabbit", "兔子"), new TestWord("own-pebble", "pebble", "鹅卵石") });
            CsvPackImportResult second = Vocabulary.ImportCsvPack(secondFile, imports, builtins);
            loaded = Vocabulary.Load(builtins, imports);
            Require(first.PackId != second.PackId && loaded.Packs.Any(pack => pack.Key == first.PackId) &&
                loaded.Packs.Any(pack => pack.Key == second.PackId), "不同文件名的导入应分别成为可选择词库");
            WordSense telescope = loaded.Senses.Single(sense => sense.English == "telescope");
            Require(telescope.PackIds.Contains(first.PackId) && telescope.PackIds.Contains(second.PackId), "独立导入库中的同义项仍应合并共享编号");
            CsvPackImportResult repeat = Vocabulary.ImportCsvPack(firstFile, imports, builtins);
            Require(repeat.Updated && repeat.PackId == first.PackId && repeat.Count == 5, "同名重复导入应原位更新且不增生词库");
            words[0] = new TestWord("own-gazebo", "gazebo", "花园凉亭");
            WriteCsv(firstFile, words);
            Vocabulary.ImportCsvPack(firstFile, imports, builtins);
            loaded = Vocabulary.Load(builtins, imports);
            Require(loaded.Senses.Single(sense => sense.English == "gazebo").Id == gazebo &&
                loaded.Senses.Single(sense => sense.English == "gazebo").Chinese == "花园凉亭",
                "自定义词库同一源编号的释义措辞更新应保留稳定义项编号");
            string installedFile = Path.Combine(imports, first.PackId, "words.csv");
            byte[] before = File.ReadAllBytes(installedFile);
            File.WriteAllText(firstFile, "id,en,zh,pos,context\ncollision,alpha,甲,n.,\ncollision,beta,乙,n.,\n", Utf8);
            bool rejected = false;
            try { Vocabulary.ImportCsvPack(firstFile, imports, builtins); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected && File.ReadAllBytes(installedFile).SequenceEqual(before), "导入冲突必须拒绝且原已安装词库原子保留");
            Require(Vocabulary.Load(builtins, imports).Warnings.Count == 0, "导入失败后仍应能完整加载其余词库");
            pass("独立 CSV 导入、同名更新、跨库同义项共享、释义更新稳定 ID、无效导入回滚通过");
        }

        private static TestWord[] BasicWords() => new[]
        {
            new TestWord("basic-apple", "apple", "苹果"), new TestWord("basic-river", "river", "河流"),
            new TestWord("basic-doctor", "doctor", "医生"), new TestWord("basic-mountain", "mountain", "山峰"),
            new TestWord("basic-music", "music", "音乐")
        };

        private static void WritePack(string root, string id, TestWord[] words)
        {
            string directory = Path.Combine(root, "packs", id);
            Directory.CreateDirectory(directory);
            WriteJson(Path.Combine(directory, "manifest.json"), new TestManifest { Id = id, Title = id });
            WriteCsv(Path.Combine(directory, "words.csv"), words);
            WriteJson(Path.Combine(directory, "details.json"), words.Select(word => new TestDetail
            { Id = word.Id, FullGloss = word.FullGloss, ConflictKeys = word.ConflictKeys, Directions = word.Directions }).ToArray());
        }

        private static void WriteCsv(string path, IEnumerable<TestWord> words)
        {
            using var writer = new StreamWriter(path, false, Utf8);
            writer.WriteLine("id,en,zh,pos,context");
            foreach (TestWord word in words)
                writer.WriteLine(string.Join(",", new[] { word.Id, word.English, word.Chinese, word.PartOfSpeech, word.Context }
                    .Select(value => "\"" + value.Replace("\"", "\"\"") + "\"")));
        }

        private static void WriteJson<T>(string path, T value)
        {
            using var stream = File.Create(path);
            new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 2000000 }).WriteObject(stream, value);
        }

        private static string LegacyHash(TestWord word)
        {
            using var hash = SHA256.Create();
            return string.Concat(hash.ComputeHash(Utf8.GetBytes(string.Join("\u001f", new[] { word.English, word.Chinese, word.PartOfSpeech }
                .Select(Vocabulary.Normalize)))).Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private static int Feed(StudyEngine engine, int leaks)
        {
            int added = 0;
            for (int index = 0; index < 3; index++)
                added += engine.Observe(new FrameObservation("pack-test", 1, FramePhase.AutoBattle, leaks,
                    RoundStartConfirmed: leaks == 0)).Added;
            return added;
        }

        private static bool SameQuestion(Question expected, Question actual) => expected != null && actual != null &&
            expected.SenseId == actual.SenseId && expected.Prompt == actual.Prompt && expected.CorrectIndex == actual.CorrectIndex &&
            expected.Direction == actual.Direction && expected.Options.SequenceEqual(actual.Options);

        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }

        private sealed class TestWord
        {
            internal TestWord(string id, string english, string chinese, string pos = "n.", string context = "", string fullGloss = "",
                string[]? conflictKeys = null, string[]? directions = null)
            {
                Id = id; English = english; Chinese = chinese; PartOfSpeech = pos; Context = context;
                FullGloss = fullGloss.Length == 0 ? chinese : fullGloss;
                ConflictKeys = conflictKeys ?? new[] { chinese };
                Directions = directions ?? new[] { "en-zh", "zh-en" };
            }
            internal readonly string Id, English, Chinese, PartOfSpeech, Context, FullGloss;
            internal readonly string[] ConflictKeys, Directions;
        }

        [DataContract]
        private sealed class TestLegacyAlias
        {
            [DataMember(Name = "legacyId")] public string LegacyId = "";
            [DataMember(Name = "canonicalId")] public string CanonicalId = "";
            [DataMember(Name = "sourceId")] public string SourceId = "";
        }

        [DataContract]
        private sealed class TestManifest
        {
            [DataMember(Name = "schemaVersion")] public int SchemaVersion = 2;
            [DataMember(Name = "id")] public string Id = "";
            [DataMember(Name = "title")] public string Title = "";
            [DataMember(Name = "category")] public string Category = "custom";
            [DataMember(Name = "version")] public string Version = "test-1";
            [DataMember(Name = "wordsFile")] public string WordsFile = "words.csv";
            [DataMember(Name = "detailsFile")] public string DetailsFile = "details.json";
        }

        [DataContract]
        private sealed class TestDetail
        {
            [DataMember(Name = "id")] public string Id = "";
            [DataMember(Name = "fullGloss")] public string FullGloss = "";
            [DataMember(Name = "conflictKeys")] public string[] ConflictKeys = Array.Empty<string>();
            [DataMember(Name = "directions")] public string[] Directions = Array.Empty<string>();
        }

        [DataContract]
        private sealed class LegacyState
        {
            [DataMember] public int Debt;
            [DataMember] public Question? Question;
            [DataMember] public string[] Packs = new[] { "cet4" };
            [DataMember] public bool ChineseNext = false;
            [DataMember] public Dictionary<string, LearningProgress> Progress = new Dictionary<string, LearningProgress>();
            [DataMember] public Dictionary<string, int> HighestByRound = new Dictionary<string, int>();
            [DataMember] public Dictionary<string, int> LatestRoundByMatch = new Dictionary<string, int>();
            [DataMember] public HashSet<string> CollapsedRounds = new HashSet<string>();
        }
    }
}
