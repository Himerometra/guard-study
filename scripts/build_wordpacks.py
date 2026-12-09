#!/usr/bin/env python3
"""Build the bundled exam packs from a pinned ECDICT snapshot (Python 3.9+).

The normal build is entirely offline and uses the checked, bundled source subset.
Use --source ecdict.csv to verify/rebuild from the full upstream CSV, or --download
to fetch that exact pinned file. No runtime service, API key, or third-party Python
package is needed. --check compares a fresh in-memory build with committed files.
"""

from __future__ import annotations

import argparse
import collections
import csv
import gzip
import hashlib
import io
import json
import pathlib
import re
import sys
import unicodedata
import urllib.request


ROOT = pathlib.Path(__file__).resolve().parents[1]
DEFAULT_OUTPUT = ROOT / "wordlists" / "packs"
SOURCES = DEFAULT_OUTPUT / "_sources"
PACKS = {
    "cet4": ("cet4", "大学英语四级", "四级词汇 · ECDICT 整理版"),
    "cet6": ("cet6", "大学英语六级", "六级词汇 · ECDICT 整理版"),
    "kaoyan": ("ky", "考研英语", "考研英语词汇 · ECDICT 整理版"),
    "ielts": ("ielts", "雅思备考", "雅思备考词汇 · ECDICT 整理版"),
}
CSV_FIELDS = ["id", "en", "zh", "pos", "context"]
POS_MAP = {
    "n": "n.", "pl": "n.", "v": "v.", "vt": "v.", "vi": "v.",
    "a": "adj.", "adj": "adj.", "ad": "adv.", "adv": "adv.",
    "prep": "prep.", "pron": "pron.", "conj": "conj.",
    "interj": "interj.", "int": "interj.", "num": "num.",
    "aux": "aux.", "art": "art.", "abbr": "abbr.", "pref": "pref.",
}
POS_PATTERN = re.compile(
    r"^((?:(?:interj|abbr|prep|pron|conj|pref|adj|adv|aux|art|int|num|vt|vi|pl|ad|n|v|a)"
    r"\.(?:\s*(?:&|/|,|and)\s*)?)+)\s*(.*)$", re.IGNORECASE)
POS_TOKEN = re.compile(r"([a-z]+)\.", re.IGNORECASE)
CJK = re.compile(r"[\u3400-\u9fff]")
SUPPLEMENT = re.compile(r"^\[[^\]]+\]")
PARENTHESES = re.compile(r"\([^()]*\)|（[^（）]*）|\[[^\[\]]*\]|【[^【】]*】")
VERSION = "1.0.0"
MAX_SHORT_GLOSS = 36


def json_bytes(value: object) -> bytes:
    return (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def sha256(value: bytes) -> str:
    return hashlib.sha256(value).hexdigest()


def normalize(value: str) -> str:
    return re.sub(r"\s+", " ", unicodedata.normalize("NFKC", value).strip()).lower()


def canonical_id(lemma: str, pos: str) -> str:
    return "ecdict-" + sha256((normalize(lemma) + "\x1f" + pos).encode("utf-8"))[:40]


def conflict_key(value: str) -> str:
    # Must stay compatible with Vocabulary.NormalizeConflictKey in the desktop app.
    value = PARENTHESES.sub("", unicodedata.normalize("NFKC", value))
    return "".join(ch.lower() for ch in value if ch.isalnum())


def gloss_parts(value: str) -> list[str]:
    """Split gloss alternatives, retaining punctuation inside parentheses."""
    parts, current, depth = [], [], 0
    for char in value:
        if char in "([（【":
            depth += 1
        elif char in ")]）】":
            depth = max(0, depth - 1)
        if depth == 0 and char in ",，;；、":
            text = "".join(current).strip(" .。:：")
            if text:
                parts.append(text)
            current = []
        else:
            current.append(char)
    text = "".join(current).strip(" .。:：")
    if text:
        parts.append(text)
    return parts


def safe_gloss(value: str, lemma: str) -> str:
    """Keep Chinese quiz text; do not put the English answer in its own prompt."""
    value = re.sub(r"\s+", " ", value).strip()
    # Foreign-language parenthetic expansions are not needed for a Chinese prompt.
    value = PARENTHESES.sub(lambda match: "" if re.search(r"[A-Za-z]", match[0]) else match[0], value)
    value = re.sub(r"\[[^\]]+\]", "", value).strip()
    if re.search(r"(?<![A-Za-z])" + re.escape(lemma) + r"(?![A-Za-z])", value, re.I):
        return ""
    if not CJK.search(value) or len(value) > 100 or any(ord(c) < 32 for c in value):
        return ""
    return value


def short_gloss(parts: list[str]) -> str:
    selected: list[str] = []
    for part in parts:
        if len(part) > MAX_SHORT_GLOSS:
            continue
        proposed = "；".join(selected + [part])
        if len(proposed) <= MAX_SHORT_GLOSS:
            selected.append(part)
        if len(selected) >= 3:
            break
    # A complete original meaning is preferable to truncating a long definition.
    return "；".join(selected) or (parts[0] if parts and len(parts[0]) <= 100 else "")


def parse_entry(row: dict[str, str]) -> tuple[list[dict], dict]:
    lemma = row["word"].strip()
    full_gloss = row["translation"].replace("\\n", "\n").replace("\r\n", "\n").strip()
    senses: dict[str, list[str]] = collections.OrderedDict()
    ignored_lines = []
    all_tokens: list[str] = []
    for line in full_gloss.splitlines():
        line = line.strip()
        if not line:
            continue
        if SUPPLEMENT.match(line):
            ignored_lines.append({"text": line, "reason": "specialist_supplement_preserved_in_details"})
            continue
        match = POS_PATTERN.match(line)
        if match:
            positions = list(dict.fromkeys(POS_MAP[token.lower()] for token in POS_TOKEN.findall(match[1])))
            gloss = match[2]
        elif " " in lemma:
            positions, gloss = ["phr."], line
        else:
            ignored_lines.append({"text": line, "reason": "unparsed_pos_or_morphology_only"})
            continue
        parts = list(dict.fromkeys(part for token in gloss_parts(gloss) if (part := safe_gloss(token, lemma))))
        if not parts:
            ignored_lines.append({"text": line, "reason": "no_safe_chinese_quiz_gloss"})
            continue
        all_tokens.extend(parts)
        for pos in positions:
            senses.setdefault(pos, []).extend(parts)

    all_conflicts = sorted({conflict_key(token) for token in all_tokens if conflict_key(token)})
    entries = []
    for pos, raw_parts in senses.items():
        unique_parts = list(dict.fromkeys(raw_parts))
        chinese = short_gloss(unique_parts)
        if not chinese:
            continue
        freq = [int(row[field]) for field in ("frq", "bnc") if row.get(field, "").isdigit() and int(row[field]) > 0]
        entries.append({
            "id": canonical_id(lemma, pos), "en": lemma, "zh": chinese,
            "pos": pos, "context": "",
            "detail": {
                "id": canonical_id(lemma, pos), "fullGloss": full_gloss,
                "frequencyRank": freq[0] if freq else 0,
                "conflictKeys": all_conflicts,
                "directions": ["en-zh", "zh-en"], "legacyIds": [],
                "phonetic": row.get("phonetic", ""),
            },
        })
    return entries, {"word": lemma, "ignoredLines": ignored_lines, "senseCount": len(entries), "tags": row["tag"].split()}


def read_source(args: argparse.Namespace, lock: dict) -> list[dict[str, str]]:
    full_source = next(item for item in lock["files"] if item["file"] == "ecdict.csv")
    if args.download:
        request = urllib.request.Request(full_source["url"], headers={"User-Agent": "guard-study-wordpacks/1.0"})
        with urllib.request.urlopen(request, timeout=60) as response:
            data = response.read()
        if sha256(data) != full_source["sha256"]:
            raise ValueError("Downloaded full source checksum differs from the pinned source.lock.json")
    elif args.source:
        data = pathlib.Path(args.source).read_bytes()
        if sha256(data) != full_source["sha256"]:
            raise ValueError("Full input CSV checksum differs from the pinned source.lock.json")
    else:
        compressed = (SOURCES / lock["subset"]["file"]).read_bytes()
        if sha256(compressed) != lock["subset"]["sha256"]:
            raise ValueError("Bundled subset gzip checksum differs from source.lock.json")
        data = gzip.decompress(compressed)
        if sha256(data) != lock["subset"]["uncompressedSha256"]:
            raise ValueError("Bundled subset CSV checksum differs from source.lock.json")
    required_tags = {config[0] for config in PACKS.values()}
    rows = [row for row in csv.DictReader(io.StringIO(data.decode("utf-8-sig"), newline=""))
            if set(row.get("tag", "").split()) & required_tags]
    if len(rows) != lock["sourceRowsSelected"]:
        raise ValueError("Source subset row count differs from the pinned source.lock.json")
    if len({normalize(row["word"]) for row in rows}) != len(rows):
        raise ValueError("Source contains duplicate normalized headwords; explicit resolution is required")
    return rows


def csv_bytes(rows: list[dict[str, str]], fields: list[str] = CSV_FIELDS) -> bytes:
    stream = io.StringIO(newline="")
    writer = csv.DictWriter(stream, fieldnames=fields, lineterminator="\n", extrasaction="ignore")
    writer.writeheader()
    writer.writerows(rows)
    return stream.getvalue().encode("utf-8")


def build_artifacts(rows: list[dict], lock: dict) -> tuple[dict[str, bytes], dict]:
    outputs: dict[str, bytes] = {}
    parsed = [(row, *parse_entry(row)) for row in rows]
    all_ids = [entry["id"] for _, entries, _ in parsed for entry in entries]
    if len(all_ids) != len(set(all_ids)):
        raise ValueError("Canonical sense IDs collided")
    full_source = next(item for item in lock["files"] if item["file"] == "ecdict.csv")
    word_sets: dict[str, set] = {}
    sense_sets: dict[str, set] = {}
    pack_reports: dict[str, dict] = {}
    excluded = []
    for pack_id, (tag, title, description) in PACKS.items():
        raw_rows = [(row, entries, audit) for row, entries, audit in parsed if tag in row["tag"].split()]
        entries = [entry for _, items, _ in raw_rows for entry in items]
        entries.sort(key=lambda item: (normalize(item["en"]), item["pos"]))
        word_sets[pack_id] = {normalize(entry["en"]) for entry in entries}
        sense_sets[pack_id] = {entry["id"] for entry in entries}
        omitted = [audit["word"] for _, items, audit in raw_rows if not items]
        counts = {"records": len(entries), "lemmas": len(word_sets[pack_id]),
                  "senses": len(entries), "excluded": len(omitted)}
        manifest = {
            "schemaVersion": 2, "id": pack_id, "title": title, "category": "exam",
            "description": description + "；第三方考试标签整理，非当年官方完整大纲。",
            "version": VERSION, "isSample": False,
            "wordsFile": "words.csv", "detailsFile": "details.json",
            "source": {
                "name": "ECDICT", "url": lock["repository"], "revision": lock["commit"],
                "sha256": full_source["sha256"], "subsetRule": "exact whitespace-delimited tag = " + tag,
                "license": "MIT",
            },
            "counts": counts,
        }
        if pack_id == "ielts":
            manifest["description"] = "雅思备考词汇 · ECDICT 第三方选编，非 IELTS 官方固定词表。"
        outputs[f"{pack_id}/manifest.json"] = json_bytes(manifest)
        outputs[f"{pack_id}/words.csv"] = csv_bytes(entries)
        outputs[f"{pack_id}/details.json"] = json_bytes([entry["detail"] for entry in entries])
        ignored = [line for _, _, audit in raw_rows for line in audit["ignoredLines"]]
        pack_reports[pack_id] = {
            "title": title, "sourceTag": tag, "sourceRecords": len(raw_rows), **counts,
            "sourcePhrases": sum(" " in row["word"] for row, _, _ in raw_rows),
            "excludedWords": omitted,
            "ignoredGlossLines": len(ignored),
            "ignoredGlossReasons": dict(collections.Counter(line["reason"] for line in ignored)),
            "files": {name.split("/")[-1]: {"sha256": sha256(content), "bytes": len(content)}
                      for name, content in outputs.items() if name.startswith(pack_id + "/")},
        }
        excluded.extend({"pack": pack_id, "word": row["word"], "reason": "no_reliable_general_pos_sense",
                         "originalTranslation": row["translation"].replace("\\n", " | ")}
                        for row, entries, _ in raw_rows if not entries)
    union_words = set().union(*word_sets.values())
    union_senses = set().union(*sense_sets.values())
    report = {
        "schemaVersion": 1, "generatorVersion": VERSION,
        "sourceRevision": lock["commit"], "fullSourceSha256": full_source["sha256"],
        "sourceRows": lock["sourceRowCount"], "sourceSubsetRows": len(rows),
        "availableUniqueLemmas": len(union_words), "availableUniqueSenses": len(union_senses),
        "excludedUniqueLemmas": len(rows) - len(union_words),
        "packReports": pack_reports,
        "lemmaOverlap": {a: {b: len(word_sets[a] & word_sets[b]) for b in PACKS} for a in PACKS},
        "senseOverlap": {a: {b: len(sense_sets[a] & sense_sets[b]) for b in PACKS} for a in PACKS},
        "identityPolicy": "ecdict- + first 40 hex SHA256(NFKC(trim/collapse-space/lower(lemma)) + U+001F + normalized POS); independent of pack and gloss",
        "meaningPolicy": "One general study sense per lemma + POS; merge vt/vi as v., a. as adj.; preserve all original gloss lines in details; retain first up to three complete Chinese alternatives fitting 36 characters, falling back to one untruncated meaning <=100 characters.",
        "meaningChangePolicy": "Spelling/format/wording edits retain ID. A materially different main meaning requires a new explicit sense ID and migration decision; do not silently replace the tested meaning under an existing ID.",
        "limitations": [
            "These counts are ECDICT tag-based selections, not completeness claims about an official current-year exam syllabus.",
            "Lemmas are normalized source headwords, not automatically lemmatized word families; inflected forms can remain separate headwords.",
            "Full glosses retain source errors and specialist supplements; machine conversion is not a complete human lexicographic review.",
            "Conflict keys suppress exact normalized Chinese meaning overlaps, but cannot prove the absence of every semantic synonym.",
            "Contexts are intentionally empty: no fabricated example sentences or English-answer clues are introduced.",
            "Frequency uses positive frq first, then bnc; it is a source corpus rank, not an exam frequency or difficulty level.",
        ],
    }
    outputs["DATA_REPORT.json"] = json_bytes(report)
    outputs["EXCLUDED_ENTRIES.csv"] = csv_bytes(excluded, ["pack", "word", "reason", "originalTranslation"])
    lines = ["# 内置考试词包数据报告", "", f"版本：{VERSION}；ECDICT 固定提交 `{lock['commit']}`。", "",
             "词数为 ECDICT 标签整理结果，不能据此宣称覆盖某年度官方全部大纲；雅思包为备考选编。", "",
             "| 词包 | 原始词形 | 可学词形 | 学习义项 | 排除词形 |", "|---|---:|---:|---:|---:|"]
    for info in pack_reports.values():
        lines.append(f"| {info['title']} | {info['sourceRecords']} | {info['lemmas']} | {info['senses']} | {info['excluded']} |")
    lines += ["", f"四包合并去重后共 {len(union_words)} 个可学词形、{len(union_senses)} 个学习义项。",
              "", "## 构建与复现", "", "从项目根目录运行：", "", "```text",
              "python scripts/build_wordpacks.py", "python scripts/build_wordpacks.py --check",
              "python scripts/build_wordpacks.py --source /path/to/ecdict.csv", "```", "",
              "默认离线读取 `_sources/ecdict-exam-subset.csv.gz`，验证压缩与解压后 SHA-256。",
              "`--source` 校验完整原始 CSV 的 SHA-256 后重新提取。`--download` 下载锁定提交对应的原始 CSV 并校验，运行时程序不需要此步骤。", "",
              "## 处理规则", "",
              "- 每个源词形和规范化词性保留一个主学习义项。vt./vi. 合并为 v.，a. 统一为 adj.；逗号隔开的同义释义不会拆成大量独立题目。",
              "- 短释义取不超过 36 字的最多三个完整候选释义；原始完整释义保存在 details.json 的 fullGloss 中。",
              "- [医]、[计]、[法] 等补充行不单独出题，答后详情仍保留。缺少可靠通用词性义项的词记录在 EXCLUDED_ENTRIES.csv。",
              "- context 留空，既不编造语境，也不把英文答案放进中文题干。",
              "- conflictKeys 包含原词全部可解析通用释义的规范化中文短语，供选择题排除多答案候选；它不能替代人工词义审核。",
              "- 原文件中的少量单词可能只有专业义或旧译；本轮不自行猜测改写这些源数据。",
              "- 词形计数按规范化原始 headword 计，未强行合并派生词、复数与不规则词形。", "",
              "## 稳定身份与升级", "",
              "词条 ID 为 `ecdict-` 加 `SHA256(规范词形 + U+001F + 规范词性)` 的前 40 位，不含词包名或中文释义。",
              "同一义项在不同词包共享 ID 和学习记录。拼写或释义措辞修订保留 ID；主考察义项实质变化时，应显式分配新 sense ID，并单独审核进度迁移，不得用原 ID 悄悄替换考察义项。", "",
              "## 来源与许可", "",
              "来源仓库：https://github.com/skywind3000/ECDICT 。完整源、子集校验和见 `_sources/source.lock.json`。",
              "上游 MIT 许可证原文位于 `_sources/ECDICT-LICENSE.txt`；来源历史原文位于 `_sources/ECDICT-README.md`。",
              "上游说明数据由多份历史词表、开源词典及其他资料积累而来；本项目保留其来源与许可证，不另行宣称已逐条验证历史第三方资料的全部权利。", "",
              "原有七个示例 CSV 不在本构建脚本的写入范围内。", "",
              "## 词包间词形重叠", "", "|  | 四级 | 六级 | 考研 | 雅思 |", "|---|---:|---:|---:|---:|"]
    for a in PACKS:
        lines.append("| " + PACKS[a][1] + " | " + " | ".join(str(report["lemmaOverlap"][a][b]) for b in PACKS) + " |")
    outputs["DATA_REPORT.md"] = ("\n".join(lines) + "\n").encode("utf-8")
    return outputs, report


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--source", help="Full pinned ecdict.csv to verify and extract")
    source.add_argument("--download", action="store_true", help="Download the full pinned upstream CSV and verify it")
    parser.add_argument("--output", type=pathlib.Path, default=DEFAULT_OUTPUT, help="Generated pack directory")
    parser.add_argument("--check", action="store_true", help="Compare regenerated artifacts without changing files")
    args = parser.parse_args()
    lock = json.loads((SOURCES / "source.lock.json").read_text(encoding="utf-8"))
    rows = read_source(args, lock)
    outputs, report = build_artifacts(rows, lock)
    differences = []
    for relative, content in outputs.items():
        path = args.output / relative
        if args.check:
            if not path.is_file() or path.read_bytes() != content:
                differences.append(relative)
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
    if differences:
        print("Generated artifacts differ: " + ", ".join(differences), file=sys.stderr)
        return 1
    for pack_id, info in report["packReports"].items():
        print(f"{pack_id}: source={info['sourceRecords']} lemmas={info['lemmas']} senses={info['senses']} excluded={info['excluded']}")
    print(f"Unique: {report['availableUniqueLemmas']} lemmas; {report['availableUniqueSenses']} senses")
    print("Deterministic artifact check passed." if args.check else "Generated all four exam packs.")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError, KeyError, csv.Error) as exc:
        print("Wordpack build failed: " + str(exc), file=sys.stderr)
        raise SystemExit(2)
