using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GuardStudy.Core;

public sealed class WordPack
{
    internal WordPack(string key, string title, int count, bool isSample, string category = "research",
        string version = "1.0", string description = "", string sourceSummary = "", int lemmaCount = 0)
    {
        Key = key;
        Title = title;
        Count = count;
        IsSample = isSample;
        Category = category;
        Version = version;
        Description = description;
        SourceSummary = sourceSummary;
        LemmaCount = lemmaCount;
    }

    public string Key { get; }
    public string Title { get; }
    public int Count { get; }
    public bool IsSample { get; }
    public string Category { get; }
    public string Version { get; }
    public string Description { get; }
    public string SourceSummary { get; }
    public int LemmaCount { get; }
}

public sealed class WordSense
{
    internal WordSense(string id, string english, string chinese, string partOfSpeech, string context, string[] packIds, string[] sourceIds,
        string fullGloss = "", int frequencyRank = 0, string[]? conflictKeys = null,
        bool allowsEnglishToChinese = true, bool allowsChineseToEnglish = true)
    {
        Id = id;
        English = english;
        Chinese = chinese;
        PartOfSpeech = partOfSpeech;
        Context = context;
        PackIds = packIds;
        SourceIds = sourceIds;
        FullGloss = string.IsNullOrWhiteSpace(fullGloss) ? chinese : fullGloss;
        FrequencyRank = frequencyRank;
        NormalizedEnglish = Vocabulary.Normalize(english);
        NormalizedChinese = Vocabulary.Normalize(chinese);
        ConflictKeys = (conflictKeys ?? Array.Empty<string>()).Select(Vocabulary.NormalizeConflictKey)
            .Where(key => key.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        AllowsEnglishToChinese = allowsEnglishToChinese;
        AllowsChineseToEnglish = allowsChineseToEnglish;
    }

    public string Id { get; }
    public string English { get; }
    public string Chinese { get; }
    public string PartOfSpeech { get; }
    public string Context { get; }
    public string[] PackIds { get; }
    internal string[] SourceIds { get; }
    public string NormalizedEnglish { get; }
    public string NormalizedChinese { get; }
    public string FullGloss { get; }
    public int FrequencyRank { get; }
    public string[] ConflictKeys { get; }
    public bool AllowsEnglishToChinese { get; }
    public bool AllowsChineseToEnglish { get; }
}

public sealed class CsvPackImportResult
{
    internal CsvPackImportResult(string id, string title, int records, int count, bool updated)
    { PackId = id; Title = title; Records = records; Count = count; Updated = updated; }
    public string PackId { get; }
    public string Title { get; }
    public int Records { get; }
    public int Count { get; }
    public bool Updated { get; }
}

public sealed class Vocabulary
{
    private const string ImportedKey = "imported";
    private const string ImportedFile = "imported.csv";
    private static readonly string[] Header = { "id", "en", "zh", "pos", "context" };
    private static readonly (string Key, string Title)[] BuiltInPacks =
    {
        ("cet4", "四级"), ("cet6", "六级"), ("ielts", "雅思"), ("academic", "通用论文英语"),
        ("structures", "结构"), ("materials", "材料"), ("fem", "有限元")
    };

    private Vocabulary(IReadOnlyList<WordPack> packs, IReadOnlyList<WordSense> senses,
        IDictionary<string, string>? legacyIds = null, IList<string>? warnings = null)
    {
        Packs = packs;
        Senses = senses;
        LegacyIdMap = new ReadOnlyDictionary<string, string>(legacyIds ?? new Dictionary<string, string>());
        Warnings = new ReadOnlyCollection<string>(warnings ?? new List<string>());
    }

    public IReadOnlyList<WordPack> Packs { get; }
    public IReadOnlyList<WordSense> Senses { get; }
    public IReadOnlyDictionary<string, string> LegacyIdMap { get; }
    public IReadOnlyList<string> Warnings { get; }

    public static Vocabulary Load(string packDirectory, string? importsDirectory = null)
    {
        var warnings = new List<string>();
        var definitions = new Dictionary<string, LoadedPack>(StringComparer.Ordinal);
        foreach (string directory in PackDirectories(Path.Combine(packDirectory, "packs")))
            TryLoadPack(directory, definitions, warnings, false);
        foreach (var pack in BuiltInPacks)
        {
            if (definitions.ContainsKey(pack.Key)) continue;
            var path = Path.Combine(packDirectory, pack.Key + ".csv");
            if (!File.Exists(path))
                continue;
            try
            {
                var rows = ReadRows(path);
                ValidateIds(rows);
                definitions.Add(pack.Key, new LoadedPack(new PackManifest
                {
                    Id = pack.Key, Title = pack.Title, IsSample = true, Version = "legacy-1",
                    Category = pack.Key == "cet4" || pack.Key == "cet6" || pack.Key == "ielts" ? "exam" : "research",
                    Description = "项目自编样例词库", Source = new PackSource { Name = "卫戍补课自编", License = "CC0-1.0" }
                }, rows));
            }
            catch (Exception error) when (error is IOException || error is ArgumentException || error is SerializationException)
            { warnings.Add(pack.Title + "：" + error.Message); }
        }
        var importPath = importsDirectory == null ? null : Path.Combine(importsDirectory, ImportedFile);
        if (importPath != null && File.Exists(importPath))
        {
            try
            {
                var rows = ReadRows(importPath);
                ValidateIds(rows);
                definitions.Add(ImportedKey, new LoadedPack(new PackManifest
                { Id = ImportedKey, Title = "历史导入词库", Category = "custom", Version = "legacy-1", Description = "旧版本合并导入的词库" }, rows));
            }
            catch (Exception error) when (error is IOException || error is ArgumentException)
            { warnings.Add("历史导入词库：" + error.Message); }
        }
        if (importsDirectory != null)
            foreach (string directory in PackDirectories(importsDirectory))
                TryLoadPack(directory, definitions, warnings, true);
        if (definitions.Count == 0)
            throw new InvalidDataException("没有可用词库。请重新安装词库文件。" + string.Join("；", warnings));

        var allRows = definitions.SelectMany(pair => pair.Value.Rows.Select(row => (Pack: pair.Key, Row: row))).ToArray();
        var explicitAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        string aliasPath = Path.Combine(packDirectory, "legacy-sense-aliases.json");
        if (File.Exists(aliasPath))
        {
            try
            {
                var targets = allRows.Where(item => item.Row.CanonicalId != null).GroupBy(item => item.Row.CanonicalId)
                    .ToDictionary(group => group.Key, group => group.First().Row, StringComparer.Ordinal);
                foreach (LegacyAlias alias in ReadJson<LegacyAlias[]>(aliasPath))
                {
                    if (!Regex.IsMatch(alias.LegacyId ?? "", "^[a-f0-9]{64}$") || string.IsNullOrWhiteSpace(alias.CanonicalId))
                        throw new InvalidDataException("旧义项映射包含无效编号。");
                    if (!targets.ContainsKey(alias.CanonicalId)) continue;
                    if (explicitAliases.TryGetValue(alias.LegacyId, out string previous) && previous != alias.CanonicalId)
                        throw new InvalidDataException("旧义项映射包含重复且冲突的编号。");
                    explicitAliases[alias.LegacyId] = alias.CanonicalId;
                }
                foreach (var item in allRows.Where(item => item.Row.CanonicalId == null))
                {
                    if (!explicitAliases.TryGetValue(Fingerprint(item.Row.SenseKey), out string canonical)) continue;
                    WordRow target = targets[canonical];
                    if (Normalize(item.Row.English) != Normalize(target.English) ||
                        Normalize(item.Row.PartOfSpeech) != Normalize(target.PartOfSpeech))
                        throw new InvalidDataException("旧义项映射的词形或词性不一致。");
                    item.Row.CanonicalId = canonical;
                }
            }
            catch (Exception error) when (error is IOException || error is SerializationException || error is ArgumentException)
            {
                explicitAliases.Clear();
                foreach (var item in allRows.Where(item => item.Row.Detail == null &&
                    definitions[item.Pack].Manifest.SchemaVersion != 2)) item.Row.CanonicalId = null;
                warnings.Add("旧义项映射未应用：" + error.Message);
            }
        }
        var legacyIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var senses = allRows.GroupBy(pair => pair.Row.SenseKey, StringComparer.Ordinal).Select(group =>
        {
            WordRow row = group.OrderBy(pair => pair.Row.CanonicalId == null ? 2 :
                pair.Row.CanonicalId.StartsWith("ecdict-", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(pair => pair.Row.CanonicalId, StringComparer.Ordinal)
                .ThenByDescending(pair => pair.Row.Context.Length != 0).First().Row;
            string id = row.CanonicalId ?? Fingerprint(group.Key);
            foreach (var item in group)
            {
                legacyIds[Fingerprint(item.Row.SenseKey)] = id;
                if (item.Row.CanonicalId != null) legacyIds[item.Row.CanonicalId] = id;
                foreach (string alias in item.Row.Detail?.LegacyIds ?? Array.Empty<string>()) legacyIds[alias] = id;
            }
            WordDetail? detail = row.Detail;
            return new WordSense(id, row.English, row.Chinese, row.PartOfSpeech,
                group.Select(pair => pair.Row.Context).FirstOrDefault(value => value.Length != 0) ?? "",
                group.Select(pair => pair.Pack).Distinct(StringComparer.Ordinal).ToArray(),
                group.Select(pair => pair.Row.SourceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                detail?.FullGloss ?? "", detail?.FrequencyRank ?? 0,
                group.SelectMany(pair => pair.Row.Detail?.ConflictKeys ?? Array.Empty<string>()).ToArray(),
                detail?.Directions == null || detail.Directions.Contains("en-zh"),
                detail?.Directions == null || detail.Directions.Contains("zh-en"));
        }).ToArray();

        // A stable ID may occur in several pack revisions. Never allow it to
        // identify different headwords or parts of speech.
        senses = senses.GroupBy(sense => sense.Id, StringComparer.Ordinal).Select(group =>
        {
            WordSense first = group.First();
            if (group.Any(sense => sense.NormalizedEnglish != first.NormalizedEnglish ||
                Normalize(sense.PartOfSpeech) != Normalize(first.PartOfSpeech)))
                throw new InvalidDataException("词库义项编号冲突：" + first.Id);
            return group.Count() == 1 ? first : new WordSense(first.Id, first.English, first.Chinese,
                first.PartOfSpeech, first.Context, group.SelectMany(sense => sense.PackIds).Distinct().ToArray(),
                group.SelectMany(sense => sense.SourceIds).Distinct().ToArray(), first.FullGloss,
                first.FrequencyRank, group.SelectMany(sense => sense.ConflictKeys).Distinct().ToArray(),
                first.AllowsEnglishToChinese, first.AllowsChineseToEnglish);
        }).ToArray();
        var packs = definitions.Select(pair =>
        {
            PackManifest definition = pair.Value.Manifest;
            var members = senses.Where(sense => sense.PackIds.Contains(pair.Key)).ToArray();
            return new WordPack(pair.Key, definition.Title, members.Length, definition.IsSample,
                definition.Category ?? "custom", definition.Version ?? "1.0", definition.Description ?? "",
                SourceDescription(definition.Source), members.Select(sense => sense.NormalizedEnglish).Distinct().Count());
        }).OrderBy(pack => PackOrder(pack.Key)).ThenBy(pack => pack.Title, StringComparer.Ordinal).ToList();

        // Only exact definitions and explicitly reviewed aliases may migrate.
        // Unmatched historical records remain in study.json.
        foreach (var alias in explicitAliases) legacyIds[alias.Key] = alias.Value;
        return new Vocabulary(packs.AsReadOnly(), Array.AsReadOnly(senses), legacyIds, warnings);
    }

    private static int PackOrder(string key)
    {
        string[] order = { "cet4", "cet6", "kaoyan", "ielts", "academic", "structures", "materials", "fem" };
        int found = Array.IndexOf(order, key);
        return found < 0 ? 100 : found;
    }

    private static IEnumerable<string> PackDirectories(string directory) => Directory.Exists(directory)
        ? Directory.GetDirectories(directory).Where(path => !Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal)
            && !Path.GetFileName(path).StartsWith("_", StringComparison.Ordinal)
            && File.Exists(Path.Combine(path, "manifest.json"))).OrderBy(path => path, StringComparer.Ordinal)
        : Enumerable.Empty<string>();

    private static void TryLoadPack(string directory, IDictionary<string, LoadedPack> packs, IList<string> warnings, bool imported)
    {
        try
        {
            PackManifest manifest = ReadJson<PackManifest>(Path.Combine(directory, "manifest.json"));
            if (manifest.SchemaVersion != 2 || !Regex.IsMatch(manifest.Id ?? "", @"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,95}$") ||
                string.IsNullOrWhiteSpace(manifest.Title) || manifest.Title.Length > 100)
                throw new InvalidDataException("词库说明文件的版本、编号或名称无效。");
            if (packs.ContainsKey(manifest.Id)) throw new InvalidDataException("重复词库编号：" + manifest.Id);
            if (imported && !manifest.Id.StartsWith("user-", StringComparison.Ordinal))
                throw new InvalidDataException("自定义词库编号须以 user- 开头。");
            var rows = ReadRows(PackFile(directory, manifest.WordsFile));
            ValidateIds(rows);
            var details = new Dictionary<string, WordDetail>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(manifest.DetailsFile))
            {
                foreach (WordDetail detail in ReadJson<WordDetail[]>(PackFile(directory, manifest.DetailsFile)))
                {
                    if (string.IsNullOrWhiteSpace(detail.Id) || details.ContainsKey(detail.Id))
                        throw new InvalidDataException("详情存在空编号或重复编号。");
                    if ((detail.FullGloss?.Length ?? 0) > 20000) throw new InvalidDataException("完整释义过长。");
                    details.Add(detail.Id, detail);
                }
            }
            foreach (WordRow row in rows)
            {
                row.CanonicalId = row.SourceId;
                if (details.TryGetValue(row.SourceId, out WordDetail detail)) row.Detail = detail;
            }
            var known = packs.Values.SelectMany(pack => pack.Rows).Where(row => row.CanonicalId != null)
                .GroupBy(row => row.CanonicalId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            foreach (WordRow row in rows)
                if (known.TryGetValue(row.CanonicalId, out WordRow previous) &&
                    (Normalize(previous.English) != Normalize(row.English) || Normalize(previous.PartOfSpeech) != Normalize(row.PartOfSpeech)))
                    throw new InvalidDataException("义项编号与已安装词库的另一词形或词性冲突：" + row.CanonicalId);
            packs.Add(manifest.Id, new LoadedPack(manifest, rows));
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
            error is SerializationException || error is ArgumentException || error is InvalidOperationException)
        { warnings.Add(Path.GetFileName(directory) + "：" + error.Message); }
    }

    private static string PackFile(string directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.Contains("/") || name.Contains("\\") || name == "." || name == "..")
            throw new InvalidDataException("词库文件名必须位于词库目录内。");
        return Path.Combine(directory, name);
    }

    private static T ReadJson<T>(string path)
    {
        if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("词库说明或详情超过 32 MB。");
        using var file = File.OpenRead(path);
        var serializer = new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 2000000 });
        object value = serializer.ReadObject(file);
        if (value == null) throw new InvalidDataException("词库 JSON 内容为空。");
        return (T)value;
    }

    private static void WriteJson<T>(string path, T value)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        var serializer = new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 2000000 });
        serializer.WriteObject(file, value);
        file.Flush(true);
    }

    private static string SourceDescription(PackSource? source) => source == null ? "用户导入" :
        string.Join(" · ", new[] { source.Name, source.License, source.Revision == null ? null : source.Revision.Substring(0, Math.Min(12, source.Revision.Length)) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));

    /// <summary>Import a CSV as one independent, atomically replaced word pack.</summary>
    public static CsvPackImportResult ImportCsvPack(string csvPath, string importsDirectory, string? packDirectory = null)
    {
        var submitted = ReadRows(csvPath);
        ValidateIds(submitted);
        if (submitted.Count == 0) throw new InvalidDataException("导入文件没有有效词条。");
        string title = Path.GetFileNameWithoutExtension(csvPath);
        if (title.Length > 80) title = title.Substring(0, 80);
        string key = "user-" + Fingerprint(Normalize(title)).Substring(0, 24);
        string destination = Path.Combine(importsDirectory, key);
        bool updated = Directory.Exists(destination);
        var previousMap = new Dictionary<string, ImportIdentity>(StringComparer.OrdinalIgnoreCase);
        string mapPath = Path.Combine(destination, "source-ids.json");
        if (File.Exists(mapPath))
            foreach (var item in ReadJson<ImportIdentity[]>(mapPath)) previousMap[item.SourceId] = item;
        Vocabulary? existing = packDirectory == null ? null : Load(packDirectory, importsDirectory);
        var existingSenses = existing?.Senses.GroupBy(sense => SenseKey(sense.English, sense.Chinese, sense.PartOfSpeech))
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var identities = new List<ImportIdentity>();
        var rows = new List<WordRow>();
        foreach (WordRow source in submitted)
        {
            string id;
            if (previousMap.TryGetValue(source.SourceId, out ImportIdentity prior) &&
                Normalize(prior.English) == Normalize(source.English) && Normalize(prior.PartOfSpeech) == Normalize(source.PartOfSpeech))
            {
                id = prior.CanonicalId;
                // A user revision must not replace a definition owned by a built-in pack.
                if (!id.StartsWith("custom-", StringComparison.Ordinal) && !existingSenses.ContainsKey(source.SenseKey))
                    id = "custom-" + Fingerprint(key + "\u001f" + source.SourceId).Substring(0, 48);
            }
            else if (!existingSenses.TryGetValue(source.SenseKey, out id))
                id = "custom-" + Fingerprint(source.SenseKey).Substring(0, 48);
            identities.Add(new ImportIdentity { SourceId = source.SourceId, CanonicalId = id, English = source.English, PartOfSpeech = source.PartOfSpeech });
            string[] fields = (string[])source.Fields.Clone(); fields[0] = id;
            rows.Add(new WordRow(fields));
        }
        rows = rows.GroupBy(row => row.SenseKey, StringComparer.Ordinal).Select(group => group.First()).ToList();
        ValidateIds(rows);
        Directory.CreateDirectory(importsDirectory);
        string staged = Path.Combine(importsDirectory, ".staging-" + Guid.NewGuid().ToString("N"));
        string backup = Path.Combine(importsDirectory, ".previous-" + key + "-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staged);
            WriteRows(Path.Combine(staged, "words.csv"), rows);
            WriteJson(Path.Combine(staged, "source-ids.json"), identities.ToArray());
            WriteJson(Path.Combine(staged, "manifest.json"), new PackManifest
            {
                SchemaVersion = 2, Id = key, Title = title, Category = "custom", Version = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
                Description = "CSV 独立导入 · 同名文件再次导入会更新此词库", WordsFile = "words.csv",
                Source = new PackSource { Name = Path.GetFileName(csvPath), License = "用户提供" }
            });
            var check = new Dictionary<string, LoadedPack>(); var issues = new List<string>();
            TryLoadPack(staged, check, issues, true);
            if (issues.Count != 0 || check.Count != 1) throw new InvalidDataException(string.Join("；", issues));
            if (updated) Directory.Move(destination, backup);
            try { Directory.Move(staged, destination); }
            catch { if (updated && !Directory.Exists(destination)) Directory.Move(backup, destination); throw; }
            if (Directory.Exists(backup))
            {
                // Keep one previous package for recovery, outside automatic discovery.
                string previous = Path.Combine(importsDirectory, ".backup-" + key);
                try { if (Directory.Exists(previous)) Directory.Delete(previous, true); Directory.Move(backup, previous); }
                catch (IOException) { /* uniquely named backup remains available */ }
            }
        }
        finally { if (Directory.Exists(staged)) Directory.Delete(staged, true); }
        return new CsvPackImportResult(key, title, submitted.Count, rows.Count, updated);
    }

    private static void WriteRows(string path, IEnumerable<WordRow> rows)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(file, new UTF8Encoding(true));
        writer.WriteLine(string.Join(",", Header));
        foreach (WordRow row in rows) writer.WriteLine(string.Join(",", row.Fields.Select(QuoteCsv)));
        writer.Flush(); file.Flush(true);
    }

    public static int ImportCsv(string csvPath, string importsDirectory, string? packDirectory = null)
    {
        var submitted = ReadRows(csvPath);
        var importPath = Path.Combine(importsDirectory, ImportedFile);
        var imported = File.Exists(importPath) ? ReadRows(importPath) : new List<WordRow>();
        var combined = imported.Concat(submitted).ToArray();
        var allRows = packDirectory == null ? combined.AsEnumerable() : combined.Concat(BuiltInPacks.SelectMany(pack =>
            ReadRows(Path.Combine(packDirectory, pack.Key + ".csv"))));
        ValidateIds(allRows);
        var distinct = combined.GroupBy(row => row.SenseKey, StringComparer.Ordinal).Select(group => group.First()).ToArray();
        int added = distinct.Length - imported.Select(row => row.SenseKey).Distinct().Count();
        if (added < 1)
            return 0;

        Directory.CreateDirectory(importsDirectory);
        string temporary = importPath + ".new";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(true)))
            {
                writer.WriteLine(string.Join(",", Header));
                foreach (var row in distinct)
                    writer.WriteLine(string.Join(",", row.Fields.Select(QuoteCsv)));
                writer.Flush();
                file.Flush(true);
            }
            if (File.Exists(importPath))
                File.Replace(temporary, importPath, null);
            else
                File.Move(temporary, importPath);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
        return added;
    }

    internal static string Normalize(string value) => Regex.Replace(value.Normalize(NormalizationForm.FormKC).Trim(), @"\s+", " ")
        .ToLowerInvariant();

    internal static string NormalizeConflictKey(string value) => Regex.Replace(
        Regex.Replace(Normalize(value), @"[（(][^）)]*[）)]", ""), @"[\p{P}\p{Z}\s]+", "");

    private static string SenseKey(string en, string zh, string pos) => string.Join("\u001f", new[] { en, zh, pos }.Select(Normalize));

    private static string Fingerprint(string value)
    {
        using var hash = SHA256.Create();
        return string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(octet => octet.ToString("x2", CultureInfo.InvariantCulture)));
    }

    private static void ValidateIds(IEnumerable<WordRow> rows)
    {
        var sensesById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (WordRow row in rows)
        {
            if (sensesById.TryGetValue(row.SourceId, out string existing) && existing != row.SenseKey)
                throw new InvalidDataException("同一个词条 ID 对应不同义项：" + row.SourceId);
            sensesById[row.SourceId] = row.SenseKey;
        }
    }

    private static List<WordRow> ReadRows(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024)
            throw new InvalidDataException("CSV 大小超过 16 MB。");
        string source = File.ReadAllText(path, new UTF8Encoding(false, true));
        using var records = ParseCsv(source).GetEnumerator();
        if (!records.MoveNext() || !records.Current.Select(field => field.Trim()).SequenceEqual(Header, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("CSV 表头应为 id,en,zh,pos,context。");

        var rows = new List<WordRow>();
        int recordNumber = 1;
        while (records.MoveNext())
        {
            recordNumber++;
            string[] fields = records.Current.Select(field => field.Trim()).ToArray();
            if (fields.Length == 1 && fields[0].Length == 0)
                continue;
            if (fields.Length != Header.Length || fields.Take(4).Any(string.IsNullOrWhiteSpace) ||
                fields[0].Length > 120 || fields[1].Length > 100 || fields[2].Length > 100 ||
                fields[3].Length > 24 || fields[4].Length > 160 || fields.Any(field => field.Any(c => char.IsControl(c) && c != '\t' && c != '\r' && c != '\n')))
                throw new InvalidDataException("CSV 第 " + recordNumber + " 条记录缺少必要字段或超出长度限制。");
            if (fields.Take(4).Any(field => field.Contains('\n') || field.Contains('\r') || field.Contains('\t')))
                throw new InvalidDataException("CSV 第 " + recordNumber + " 条记录的 ID、词形、释义和词性须为单行。");
            fields[4] = Regex.Replace(fields[4], @"\s+", " ");
            rows.Add(new WordRow(fields));
        }
        return rows;
    }

    private static string QuoteCsv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private static IEnumerable<string[]> ParseCsv(string csv)
    {
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        bool closedQuote = false;
        for (int index = 0; index < csv.Length; index++)
        {
            char value = csv[index];
            if (quoted)
            {
                if (value == '"')
                {
                    if (index + 1 < csv.Length && csv[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        quoted = false;
                        closedQuote = true;
                    }
                }
                else
                    field.Append(value);
                continue;
            }

            if (value == ',' || value == '\n' || value == '\r')
            {
                row.Add(field.ToString());
                field.Clear();
                closedQuote = false;
                if (value == ',')
                    continue;
                if (value == '\r' && index + 1 < csv.Length && csv[index + 1] == '\n')
                    index++;
                yield return row.ToArray();
                row.Clear();
            }
            else if (value == '"' && field.Length == 0 && !closedQuote)
                quoted = true;
            else if (closedQuote || value == '"')
                throw new InvalidDataException("CSV 包含格式错误的引号。");
            else
                field.Append(value);
        }
        if (quoted)
            throw new InvalidDataException("CSV 中的引号没有闭合。");
        if (row.Count > 0 || field.Length > 0 || closedQuote)
        {
            row.Add(field.ToString());
            yield return row.ToArray();
        }
    }

    private sealed class WordRow
    {
        public WordRow(string[] fields)
        {
            Fields = fields;
            SenseKey = string.Join("\u001f", fields.Skip(1).Take(3).Select(Normalize));
        }

        public string[] Fields { get; }
        public string SourceId => Fields[0];
        public string English => Fields[1];
        public string Chinese => Fields[2];
        public string PartOfSpeech => Fields[3];
        public string Context => Fields[4];
        public string SenseKey { get; }
        public string? CanonicalId { get; set; }
        public WordDetail? Detail { get; set; }
    }

    private sealed class LoadedPack
    {
        public LoadedPack(PackManifest manifest, List<WordRow> rows) { Manifest = manifest; Rows = rows; }
        public PackManifest Manifest { get; }
        public List<WordRow> Rows { get; }
    }

    [DataContract]
    private sealed class PackManifest
    {
        [DataMember(Name = "schemaVersion")] public int SchemaVersion { get; set; }
        [DataMember(Name = "id")] public string Id { get; set; } = "";
        [DataMember(Name = "title")] public string Title { get; set; } = "";
        [DataMember(Name = "category")] public string Category { get; set; } = "custom";
        [DataMember(Name = "description")] public string Description { get; set; } = "";
        [DataMember(Name = "version")] public string Version { get; set; } = "1.0";
        [DataMember(Name = "isSample")] public bool IsSample { get; set; }
        [DataMember(Name = "wordsFile")] public string WordsFile { get; set; } = "words.csv";
        [DataMember(Name = "detailsFile", EmitDefaultValue = false)] public string? DetailsFile { get; set; }
        [DataMember(Name = "source", EmitDefaultValue = false)] public PackSource? Source { get; set; }
    }

    [DataContract]
    private sealed class PackSource
    {
        [DataMember(Name = "name")] public string Name { get; set; } = "";
        [DataMember(Name = "url", EmitDefaultValue = false)] public string? Url { get; set; }
        [DataMember(Name = "revision", EmitDefaultValue = false)] public string? Revision { get; set; }
        [DataMember(Name = "license", EmitDefaultValue = false)] public string? License { get; set; }
    }

    [DataContract]
    private sealed class WordDetail
    {
        [DataMember(Name = "id")] public string Id { get; set; } = "";
        [DataMember(Name = "fullGloss")] public string FullGloss { get; set; } = "";
        [DataMember(Name = "frequencyRank")] public int FrequencyRank { get; set; }
        [DataMember(Name = "conflictKeys")] public string[]? ConflictKeys { get; set; }
        [DataMember(Name = "directions")] public string[]? Directions { get; set; }
        [DataMember(Name = "legacyIds")] public string[]? LegacyIds { get; set; }
    }

    [DataContract]
    private sealed class ImportIdentity
    {
        [DataMember(Name = "sourceId")] public string SourceId { get; set; } = "";
        [DataMember(Name = "canonicalId")] public string CanonicalId { get; set; } = "";
        [DataMember(Name = "en")] public string English { get; set; } = "";
        [DataMember(Name = "pos")] public string PartOfSpeech { get; set; } = "";
    }

    [DataContract]
    private sealed class LegacyAlias
    {
        [DataMember(Name = "legacyId")] public string LegacyId { get; set; } = "";
        [DataMember(Name = "canonicalId")] public string CanonicalId { get; set; } = "";
    }
}
