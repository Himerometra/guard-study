using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace GuardStudy.Core;

public enum FramePhase { Unknown, Rest, AutoBattle, Settlement, Setup }
public enum QuestionDirection { EnglishToChinese, ChineseToEnglish }

public sealed class FrameObservation
{
    public FrameObservation(string? MatchId, int? Round, FramePhase Phase, int? Leaks,
        bool Foreground = true, bool CounterTrusted = true, bool RoundStartConfirmed = false, bool PracticeAllowed = false)
    {
        this.MatchId = MatchId;
        this.Round = Round;
        this.Phase = Phase;
        this.Leaks = Leaks;
        this.Foreground = Foreground;
        this.CounterTrusted = CounterTrusted;
        this.RoundStartConfirmed = RoundStartConfirmed;
        this.PracticeAllowed = PracticeAllowed;
    }

    public string? MatchId { get; }
    public int? Round { get; }
    public FramePhase Phase { get; }
    public int? Leaks { get; }
    public bool Foreground { get; }
    public bool CounterTrusted { get; }
    public bool RoundStartConfirmed { get; }
    public bool PracticeAllowed { get; }
}

public sealed class FrameResult
{
    internal FrameResult(FrameObservation frame, int added, int? confirmedHighest, string reason, bool pendingConfirmation)
    {
        Phase = frame.Phase;
        MatchId = frame.MatchId;
        Round = frame.Round;
        Reading = frame.CounterTrusted ? frame.Leaks : null;
        Added = added;
        ConfirmedHighest = confirmedHighest;
        Reason = reason;
        PendingConfirmation = pendingConfirmation;
    }

    public FramePhase Phase { get; }
    public string? MatchId { get; }
    public int? Round { get; }
    public int? Reading { get; }
    public int Added { get; }
    public int? ConfirmedHighest { get; }
    public string Reason { get; }
    public bool PendingConfirmation { get; }
}

[DataContract]
public sealed class Question
{
    internal Question(string senseId, string prompt, string[] options, int correctIndex, QuestionDirection direction)
    {
        SenseId = senseId;
        Prompt = prompt;
        Options = options;
        CorrectIndex = correctIndex;
        Direction = direction;
    }

    [DataMember] public string SenseId { get; private set; }
    [DataMember] public string Prompt { get; private set; }
    [DataMember] public string[] Options { get; private set; }
    [DataMember] public int CorrectIndex { get; private set; }
    [DataMember] public QuestionDirection Direction { get; private set; }
}

public sealed class AnswerResult
{
    internal AnswerResult(Question question, bool correct)
    {
        Question = question;
        Correct = correct;
    }

    public Question Question { get; }
    public bool Correct { get; }
    public string CorrectAnswer => Question.Options[Question.CorrectIndex];
}

[DataContract]
public sealed class LearningProgress
{
    internal LearningProgress(int attempts, int errors, int consecutiveCorrect, DateTime dueUtc)
    {
        Attempts = attempts;
        Errors = errors;
        ConsecutiveCorrect = consecutiveCorrect;
        DueUtc = dueUtc;
    }

    [DataMember] public int Attempts { get; private set; }
    [DataMember] public int Errors { get; private set; }
    [DataMember] public int ConsecutiveCorrect { get; private set; }
    [DataMember] public DateTime DueUtc { get; private set; }
}

public sealed class StudyEngine : IDisposable
{
    private const int BattleConfirmationFrames = 2;
    private const int ReadingConfirmationFrames = 3;
    private static readonly int[] ReviewDays = { 1, 3, 7, 14, 30 };
    private static readonly string[][] RelatedSampleIds =
    {
        new[] { "boundary-condition", "dirichlet-condition", "neumann-condition" },
        new[] { "adaptivity-mesh", "mesh-refinement" },
        new[] { "element-matrix", "global-stiffness-matrix", "mass-matrix" },
        new[] { "heat-treatment", "annealing-heat", "quenching-cool", "tempering-reheat" },
        new[] { "baseline-reference", "benchmark-reference", "indicator-measure" },
        new[] { "restrict-limit", "curb-restrain", "mitigate-lessen", "reduce-less", "prevent-stop" },
        new[] { "confirm-verify", "validate-test" },
        new[] { "approach-method", "methodology-framework" },
        new[] { "assess-evaluate", "estimate-quantity", "indicator-measure" },
        new[] { "exclude-omit", "eliminate-remove" },
        new[] { "enhance-strengthen", "reinforce-strengthen", "improve-better" },
        new[] { "feasible-practicable", "viable-survive" },
        new[] { "congestion-crowd", "overcrowded-crowded" },
        new[] { "corrosion-degradation", "oxidation-reaction" },
        new[] { "elastic-modulus", "bulk-modulus", "stiffness-resistance", "flexural-rigidity", "section-modulus" }
    };
    private static readonly Encoding LogEncoding = new UTF8Encoding(false);
    private readonly string _statePath;
    private readonly string _logPath;
    private readonly FileStream _lease;
    private readonly DataContractJsonSerializer _serializer = new DataContractJsonSerializer(typeof(StudyState));
    private readonly Func<DateTime> _utcNow;
    private readonly Random _random = new Random();
    private StudyState _state;
    private Vocabulary _vocabulary;
    private string? _activeRound;
    private string? _lastConfirmedRound;
    private int _battleFrames;
    private int? _candidate;
    private int _candidateFrames;
    private bool _openingObserved;
    private bool _continuous;
    private string? _lastLogLine;
    private bool _disposed;

    public StudyEngine(string dataDirectory, Vocabulary vocabulary, Func<DateTime>? utcNow = null)
    {
        Directory.CreateDirectory(dataDirectory);
        _statePath = Path.Combine(dataDirectory, "study.json");
        _logPath = Path.Combine(dataDirectory, "recognition.tsv");
        _vocabulary = vocabulary;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _lease = new FileStream(Path.Combine(dataDirectory, "study.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            _state = LoadState();
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    public int Debt => _state.Debt;
    public int? LastRecordedRound(string matchId) => _state.LatestRoundByMatch.TryGetValue(matchId, out var round) ? round : (int?)null;
    public Question? CurrentQuestion => _state.Question;
    public IReadOnlyList<string> SelectedPacks => Array.AsReadOnly(_state.Packs);
    public IReadOnlyDictionary<string, LearningProgress> Progress => new ReadOnlyDictionary<string, LearningProgress>(_state.Progress);
    public bool IsConfirmedBattle => _battleFrames >= BattleConfirmationFrames;
    public bool IsCollapsed => (_activeRound ?? _lastConfirmedRound) is string round && _state.CollapsedRounds.Contains(round);
    public bool CanShowCard => IsConfirmedBattle && !IsCollapsed && CurrentQuestion != null;
    public FrameResult LastFrame { get; private set; } = new FrameResult(
        new FrameObservation(null, null, FramePhase.Unknown, null, false, false), 0, null, "等待输入", true);
    public string? DiagnosticWriteError { get; private set; }

    public FrameResult Observe(FrameObservation frame)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(StudyEngine));

        string? match = frame.MatchId;
        string? roundKey = string.IsNullOrWhiteSpace(match) || match!.Length > 120 || frame.Round is null or < 1 or > 999
            ? null : match.Length.ToString(CultureInfo.InvariantCulture) + ":" + match + ":" + frame.Round.Value.ToString(CultureInfo.InvariantCulture);
        int? highest = roundKey != null && _state.HighestByRound.TryGetValue(roundKey, out int previous) ? previous : (int?)null;
        string? previousRoundKey = _activeRound;
        bool incomplete = previousRoundKey != null && _candidateFrames > 0 && _candidateFrames < ReadingConfirmationFrames
            && _candidate.HasValue && _candidate.Value > HighestFor(previousRoundKey).GetValueOrDefault();

        if (!frame.Foreground || frame.Phase != FramePhase.AutoBattle || roundKey == null || (!frame.CounterTrusted && !frame.PracticeAllowed) ||
            (_state.LatestRoundByMatch.TryGetValue(match!, out int latest) && frame.Round!.Value < latest))
        {
            bool unresolved = !frame.Foreground || frame.Phase == FramePhase.Unknown ||
                (frame.Phase == FramePhase.AutoBattle && (roundKey == null || !frame.CounterTrusted));
            string reason = !frame.Foreground ? "目标窗口失焦、最小化或断开，暂停并保存当前题"
                : frame.Phase != FramePhase.AutoBattle ? "未确认进入自动作战，隐藏卡片"
                : roundKey == null ? "待确认本局与回合"
                : !frame.CounterTrusted ? "待确认本人位置或观察对象"
                : "回合早于本局已确认回合，忽略读数";
            if (incomplete)
                reason += "；上一候选读数未达到确认帧数";
            ResetRoundSignal();
            if (incomplete)
                PreserveGap(previousRoundKey!);
            return Publish(frame, 0, highest, reason, unresolved || incomplete);
        }

        bool incompletePreviousRound = _activeRound != null && _activeRound != roundKey && incomplete;
        if (_activeRound != roundKey)
        {
            ResetRoundSignal();
            _activeRound = roundKey;
        }
        if (incompletePreviousRound)
            PreserveGap(previousRoundKey!);
        _battleFrames = Math.Min(ReadingConfirmationFrames, _battleFrames + 1);
        if (IsConfirmedBattle)
            _lastConfirmedRound = roundKey;

        if (!frame.CounterTrusted)
        {
            if (incomplete && !incompletePreviousRound)
                PreserveGap(previousRoundKey!);
            _continuous = false;
            ResetReadingSignal();
            if (IsConfirmedBattle)
                EnsureQuestion();
            return Publish(frame, 0, highest, "作战已确认，可继续待背题；本人漏怪读数待确认", true);
        }

        int added = 0;
        bool persistReading = false;
        bool gapRecorded = _state.UnresolvedGapRounds.Contains(roundKey);
        bool confirmNewRound = _battleFrames == ReadingConfirmationFrames &&
            (!_state.LatestRoundByMatch.TryGetValue(match!, out int latestRound) || frame.Round!.Value > latestRound);
        bool pending;
        string status;
        if (frame.Leaks is null or < 0 or > 9999)
        {
            ResetReadingSignal();
            status = "本人漏怪数字待确认";
            pending = true;
        }
        else
        {
            int reading = frame.Leaks.Value;
            if (_candidate != reading)
            {
                _candidate = reading;
                _candidateFrames = 0;
                _openingObserved = false;
            }
            _candidateFrames = Math.Min(ReadingConfirmationFrames, _candidateFrames + 1);
            _openingObserved |= frame.RoundStartConfirmed && reading == 0;

            if (_candidateFrames < ReadingConfirmationFrames)
            {
                status = "等待本人漏怪读数连续三帧一致";
                pending = true;
            }
            else if (!_continuous && reading < highest.GetValueOrDefault())
            {
                status = "续接时读数低于已确认最高值，等待可信读数";
                pending = true;
            }
            else if (!_continuous)
            {
                int missing = Math.Max(0, reading - (highest ?? 0));
                gapRecorded |= missing > 0;
                highest = Math.Max(highest ?? 0, reading);
                persistReading = true;
                status = missing > 0 ? "中途接入或监测中断，当前读数只作基线"
                    : _openingObserved ? "已确认新回合开场和零读数"
                    : "已确认当前回合读数基线";
                pending = false;
            }
            else if (reading > highest.GetValueOrDefault())
            {
                added = reading - highest.GetValueOrDefault();
                highest = reading;
                persistReading = true;
                status = "本人读数连续三帧高于本回合最高值，记入增量";
                pending = false;
            }
            else
            {
                status = reading < highest.GetValueOrDefault() ? "读到较低值，保留本回合最高值"
                    : "本回合最高读数未增加";
                pending = false;
            }
        }

        if (persistReading || confirmNewRound)
        {
            int roundToPersist = frame.Round!.Value;
            Mutate(next =>
            {
                next.LatestRoundByMatch[match!] = roundToPersist;
                if (persistReading)
                    next.HighestByRound[roundKey] = highest!.Value;
                if (gapRecorded)
                    next.UnresolvedGapRounds.Add(roundKey);
                next.Debt = checked(next.Debt + added);
                FillQuestion(next);
            });
            _continuous |= persistReading;
        }
        else if (IsConfirmedBattle)
            EnsureQuestion();

        if (incompletePreviousRound)
            status += "；上一回合收尾读数待确认";
        if (gapRecorded)
            status += "；本回合此前漏怪缺口待确认";
        return Publish(frame, added, highest, status, pending || incompletePreviousRound || gapRecorded);
    }

    public void Collapse()
    {
        string? round = _activeRound;
        if (IsConfirmedBattle && round != null && !_state.CollapsedRounds.Contains(round))
            Mutate(next => next.CollapsedRounds.Add(round));
    }

    public void Resume()
    {
        string? round = _activeRound ?? _lastConfirmedRound;
        if (round != null && _state.CollapsedRounds.Contains(round))
            Mutate(next => next.CollapsedRounds.Remove(round));
    }

    public void SetPacks(IEnumerable<string> packs)
    {
        string[] chosen = packs.Distinct(StringComparer.Ordinal).ToArray();
        if (chosen.Length == 0 || chosen.Any(key => !_vocabulary.Packs.Any(pack => pack.Key == key)))
            throw new ArgumentException("请选择至少一个已安装的词库。", nameof(packs));
        if (_state.Packs.SequenceEqual(chosen))
            return;
        Mutate(next =>
        {
            next.Packs = chosen;
            if (IsConfirmedBattle)
                FillQuestion(next);
        });
    }

    public void ReplaceVocabulary(Vocabulary vocabulary)
    {
        _vocabulary = vocabulary;
        if (IsConfirmedBattle)
            EnsureQuestion();
    }

    public AnswerResult? Answer(int optionIndex)
    {
        Question? question = CurrentQuestion;
        if (!CanShowCard || question == null || optionIndex < 0 || optionIndex >= question.Options.Length)
            return null;
        bool correct = optionIndex == question.CorrectIndex;
        Mutate(next =>
        {
            next.Progress.TryGetValue(question.SenseId, out LearningProgress old);
            int streak = correct ? (old?.ConsecutiveCorrect ?? 0) + 1 : 0;
            DateTime now = _utcNow();
            DateTime due = correct ? now.AddDays(ReviewDays[Math.Min(streak, ReviewDays.Length) - 1]) : now.AddMinutes(10);
            next.Progress[question.SenseId] = new LearningProgress((old?.Attempts ?? 0) + 1,
                (old?.Errors ?? 0) + (correct ? 0 : 1), streak, due);
            next.Debt--;
            next.Question = null;
            FillQuestion(next);
        });
        return new AnswerResult(question, correct);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lease.Dispose();
    }

    private int? HighestFor(string round) => _state.HighestByRound.TryGetValue(round, out int value) ? value : (int?)null;

    private void PreserveGap(string round)
    {
        if (!_state.UnresolvedGapRounds.Contains(round))
            Mutate(next => next.UnresolvedGapRounds.Add(round));
    }

    private void ResetRoundSignal()
    {
        _activeRound = null;
        _battleFrames = 0;
        _continuous = false;
        ResetReadingSignal();
    }

    private void ResetReadingSignal()
    {
        _candidate = null;
        _candidateFrames = 0;
        _openingObserved = false;
    }

    private void EnsureQuestion()
    {
        if (_state.Question != null || _state.Debt == 0)
            return;
        Question? question = BuildQuestion(_state);
        if (question != null)
            Mutate(next =>
            {
                next.Question = question;
                next.ChineseNext = !next.ChineseNext;
            });
    }

    private void FillQuestion(StudyState state)
    {
        if (state.Question != null || state.Debt == 0)
            return;
        state.Question = BuildQuestion(state);
        if (state.Question != null)
            state.ChineseNext = !state.ChineseNext;
    }

    private Question? BuildQuestion(StudyState state)
    {
        var selected = new HashSet<string>(state.Packs, StringComparer.Ordinal);
        WordSense[] eligible = _vocabulary.Senses.Where(sense => sense.PackIds.Any(selected.Contains)).ToArray();
        DateTime now = _utcNow();
        var due = eligible.Where(sense => state.Progress.TryGetValue(sense.Id, out LearningProgress value) && value.DueUtc <= now)
            .OrderBy(sense => state.Progress[sense.Id].DueUtc);
        var unseen = eligible.Where(sense => !state.Progress.ContainsKey(sense.Id));
        foreach (WordSense target in due.Concat(unseen))
        {
            var distractors = new List<WordSense>();
            var alternatives = _vocabulary.Senses.OrderBy(_ => _random.Next());
            foreach (WordSense candidate in alternatives)
            {
                if (Related(target, candidate) || distractors.Any(other => Related(other, candidate)))
                    continue;
                distractors.Add(candidate);
                if (distractors.Count == 3)
                    break;
            }
            if (distractors.Count != 3)
                continue;

            string[] options = distractors.Select(sense => state.ChineseNext ? sense.English : sense.Chinese).ToArray();
            var choices = options.Concat(new[] { state.ChineseNext ? target.English : target.Chinese }).OrderBy(_ => _random.Next()).ToArray();
            int correct = Array.IndexOf(choices, state.ChineseNext ? target.English : target.Chinese);
            bool ambiguousEnglish = _vocabulary.Senses.Any(sense => sense.Id != target.Id &&
                Vocabulary.Normalize(sense.English) == Vocabulary.Normalize(target.English));
            string prompt = (state.ChineseNext ? target.Chinese : target.English) + "  [" + target.PartOfSpeech + "]";
            if ((state.ChineseNext || ambiguousEnglish) && target.Context.Length != 0)
                prompt += "\n" + target.Context;
            return new Question(target.Id, prompt, choices, correct,
                state.ChineseNext ? QuestionDirection.ChineseToEnglish : QuestionDirection.EnglishToChinese);
        }
        return null;
    }

    private static bool Related(WordSense left, WordSense right)
    {
        string leftEnglish = " " + Vocabulary.Normalize(left.English) + " ";
        string rightEnglish = " " + Vocabulary.Normalize(right.English) + " ";
        if (left.Id == right.Id || leftEnglish.Contains(rightEnglish) || rightEnglish.Contains(leftEnglish))
            return true;
        if (RelatedSampleIds.Any(group => group.Intersect(left.SourceIds, StringComparer.Ordinal).Any() &&
            group.Intersect(right.SourceIds, StringComparer.Ordinal).Any()))
            return true;
        string a = Vocabulary.Normalize(left.Chinese);
        string b = Vocabulary.Normalize(right.Chinese);
        if (a.Contains(b) || b.Contains(a))
            return true;
        char[] separators = { '、', '，', '；', ',', ';', '/', '／', '（', '）', '(', ')' };
        return a.Split(separators, StringSplitOptions.RemoveEmptyEntries).Select(term => term.Trim())
            .Intersect(b.Split(separators, StringSplitOptions.RemoveEmptyEntries).Select(term => term.Trim()), StringComparer.Ordinal).Any();
    }

    private FrameResult Publish(FrameObservation frame, int added, int? highest, string reason, bool pending)
    {
        LastFrame = new FrameResult(frame, added, highest, reason, pending);
        string line = string.Join("\t", frame.Foreground ? "前台" : "后台", frame.Phase.ToString(),
            (frame.MatchId ?? "-").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' '),
            frame.Round?.ToString(CultureInfo.InvariantCulture) ?? "-", frame.Leaks?.ToString(CultureInfo.InvariantCulture) ?? "-",
            highest?.ToString(CultureInfo.InvariantCulture) ?? "-", added.ToString(CultureInfo.InvariantCulture), pending ? "待确认" : "已确认", reason);
        if (line == _lastLogLine)
            return LastFrame;
        try
        {
            if (File.Exists(_logPath) && new FileInfo(_logPath).Length >= 1024 * 1024)
            {
                string older = _logPath + ".1";
                File.Delete(older);
                File.Move(_logPath, older);
            }
            File.AppendAllText(_logPath, _utcNow().ToString("O", CultureInfo.InvariantCulture) + "\t" + line + Environment.NewLine, LogEncoding);
            _lastLogLine = line;
            DiagnosticWriteError = null;
        }
        catch (IOException error) { DiagnosticWriteError = error.Message; }
        catch (UnauthorizedAccessException error) { DiagnosticWriteError = error.Message; }
        return LastFrame;
    }

    private StudyState LoadState()
    {
        if (!File.Exists(_statePath))
        {
            if (File.Exists(_statePath + ".bak"))
                throw new InvalidDataException("学习状态主文件缺失。为保留漏怪去重记录，请先检查学习数据目录。");
            return new StudyState();
        }

        using var file = File.OpenRead(_statePath);
        if (_serializer.ReadObject(file) is not StudyState state || state.Debt < 0 || state.Packs == null ||
            state.Packs.Length == 0 || state.Progress == null || state.LatestRoundByMatch == null ||
            state.HighestByRound == null || state.CollapsedRounds == null || (state.Question != null &&
            (state.Debt == 0 || state.Question.Options?.Length != 4 || state.Question.CorrectIndex is < 0 or > 3)))
            throw new InvalidDataException("学习状态缺失或损坏。为保留漏怪去重记录，请先检查学习数据目录。");
        state.UnresolvedGapRounds ??= new HashSet<string>(StringComparer.Ordinal);
        return state;
    }

    private void Mutate(Action<StudyState> change)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(StudyEngine));
        StudyState next = _state.Copy();
        change(next);
        string temporary = _statePath + ".new";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                _serializer.WriteObject(file, next);
                file.Flush(true);
            }
            if (File.Exists(_statePath))
                File.Replace(temporary, _statePath, _statePath + ".bak");
            else
                File.Move(temporary, _statePath);
            _state = next;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    [DataContract]
    private sealed class StudyState
    {
        [DataMember] public int Debt { get; set; }
        [DataMember] public Question? Question { get; set; }
        [DataMember] public string[] Packs { get; set; } = new[] { "cet4" };
        [DataMember] public bool ChineseNext { get; set; }
        [DataMember] public Dictionary<string, LearningProgress> Progress { get; set; } = new Dictionary<string, LearningProgress>(StringComparer.Ordinal);
        [DataMember] public Dictionary<string, int> HighestByRound { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        [DataMember] public Dictionary<string, int> LatestRoundByMatch { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        [DataMember] public HashSet<string> CollapsedRounds { get; set; } = new HashSet<string>(StringComparer.Ordinal);
        [DataMember] public HashSet<string> UnresolvedGapRounds { get; set; } = new HashSet<string>(StringComparer.Ordinal);

        public StudyState Copy() => new StudyState
        {
            Debt = Debt,
            Question = Question,
            Packs = Packs,
            ChineseNext = ChineseNext,
            Progress = new Dictionary<string, LearningProgress>(Progress, StringComparer.Ordinal),
            HighestByRound = new Dictionary<string, int>(HighestByRound, StringComparer.Ordinal),
            LatestRoundByMatch = new Dictionary<string, int>(LatestRoundByMatch, StringComparer.Ordinal),
            CollapsedRounds = new HashSet<string>(CollapsedRounds, StringComparer.Ordinal),
            UnresolvedGapRounds = new HashSet<string>(UnresolvedGapRounds, StringComparer.Ordinal)
        };
    }
}
