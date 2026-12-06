using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GuardStudy.Core;

public sealed class WordPack
{
    internal WordPack(string key, string title, int count, bool isSample)
    {
        Key = key;
        Title = title;
        Count = count;
        IsSample = isSample;
    }

    public string Key { get; }
    public string Title { get; }
    public int Count { get; }
    public bool IsSample { get; }
}

public sealed class WordSense
{
    internal WordSense(string id, string english, string chinese, string partOfSpeech, string context, string[] packIds, string[] sourceIds)
    {
        Id = id;
        English = english;
        Chinese = chinese;
        PartOfSpeech = partOfSpeech;
        Context = context;
        PackIds = packIds;
        SourceIds = sourceIds;
    }

    public string Id { get; }
    public string English { get; }
    public string Chinese { get; }
    public string PartOfSpeech { get; }
    public string Context { get; }
    public string[] PackIds { get; }
    internal string[] SourceIds { get; }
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

    private Vocabulary(IReadOnlyList<WordPack> packs, IReadOnlyList<WordSense> senses)
    {
        Packs = packs;
        Senses = senses;
    }

    public IReadOnlyList<WordPack> Packs { get; }
    public IReadOnlyList<WordSense> Senses { get; }

    public static Vocabulary Load(string packDirectory, string? importsDirectory = null)
    {
        var packs = new List<WordPack>();
        var rowsByPack = new Dictionary<string, List<WordRow>>(StringComparer.Ordinal);
        foreach (var pack in BuiltInPacks)
        {
            var path = Path.Combine(packDirectory, pack.Key + ".csv");
            if (!File.Exists(path))
                throw new FileNotFoundException("缺少内置词库。", path);
            var rows = ReadRows(path);
            rowsByPack.Add(pack.Key, rows);
            packs.Add(new WordPack(pack.Key, pack.Title, rows.Select(row => row.SenseKey).Distinct().Count(), true));
        }

        var importPath = importsDirectory == null ? null : Path.Combine(importsDirectory, ImportedFile);
        if (importPath != null && File.Exists(importPath))
        {
            var rows = ReadRows(importPath);
            rowsByPack.Add(ImportedKey, rows);
            packs.Add(new WordPack(ImportedKey, "导入词库", rows.Select(row => row.SenseKey).Distinct().Count(), false));
        }

        var allRows = rowsByPack.SelectMany(pair => pair.Value.Select(row => (Pack: pair.Key, Row: row))).ToArray();
        ValidateIds(allRows.Select(pair => pair.Row));
        var senses = allRows.GroupBy(pair => pair.Row.SenseKey, StringComparer.Ordinal).Select(group =>
        {
            WordRow row = group.OrderByDescending(pair => pair.Row.Context.Length != 0).First().Row;
            return new WordSense(Fingerprint(group.Key), row.English, row.Chinese, row.PartOfSpeech, row.Context,
                group.Select(pair => pair.Pack).Distinct(StringComparer.Ordinal).ToArray(),
                group.Select(pair => pair.Row.SourceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }).ToArray();
        return new Vocabulary(packs.AsReadOnly(), Array.AsReadOnly(senses));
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
    }
}
