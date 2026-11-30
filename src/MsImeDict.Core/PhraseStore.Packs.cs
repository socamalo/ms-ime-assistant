using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MsImeDict.Core;

/// <summary>一个词库包的元数据。</summary>
public sealed class PackInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "scel";
    public string SourceFile { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string SourceSha { get; set; } = "";
    public string Note { get; set; } = "";
    public int Words { get; set; }
    public int Records { get; set; }
    public string Skipped { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; } = 10;
    public long AddedAt { get; set; }
}

/// <summary>导入 .scel 时的选项。</summary>
public sealed class ScelImportOptions
{
    /// <summary>最多取多少个词（按搜狗权重从高到低）。</summary>
    public int MaxWords { get; init; } = 10000;

    /// <summary>跳过单字词（会把整个候选表顶掉）。</summary>
    public bool SkipSingleChar { get; init; } = true;

    /// <summary>只写全拼，不写简拼（条数减半）。</summary>
    public bool FullOnly { get; init; }

    public string? Id { get; init; }
    public string? Name { get; init; }
}

/// <summary>导入结果。</summary>
public sealed class ScelImportResult
{
    public PackInfo? Pack { get; set; }
    public int Imported { get; set; }
    public int Skipped { get; set; }
    public Dictionary<string, int> SkippedBy { get; } = new();
    public List<string> Notes { get; } = new();
}

/// <summary>一个词库包里的词（只读视图）。</summary>
public sealed record PackPhrase(string Text, string Code, string Abbr, int Weight);

/// <summary>
/// 词库包管理：packs 表 + pack_phrases 表。
///
/// 包里的词独立存放，不写 phrases 表、不产生同步变更——
/// 一个包就是一个整体，同步与删除都以包为单位。
/// </summary>
public sealed partial class PhraseStore
{
    private void InitPackSchema()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS packs (
  id          TEXT PRIMARY KEY,
  name        TEXT NOT NULL,
  kind        TEXT NOT NULL DEFAULT 'scel',
  source_file TEXT NOT NULL DEFAULT '',
  source_id   TEXT NOT NULL DEFAULT '',
  source_sha  TEXT NOT NULL DEFAULT '',
  note        TEXT NOT NULL DEFAULT '',
  words       INTEGER NOT NULL DEFAULT 0,
  records     INTEGER NOT NULL DEFAULT 0,
  skipped     TEXT NOT NULL DEFAULT '',
  enabled     INTEGER NOT NULL DEFAULT 1,
  priority    INTEGER NOT NULL DEFAULT 10,
  added_at    INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS pack_phrases (
  pack_id  TEXT NOT NULL,
  text     TEXT NOT NULL,
  text_key TEXT NOT NULL,
  code     TEXT NOT NULL,
  abbr     TEXT NOT NULL DEFAULT '',
  weight   INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS idx_pack_phrases_pack ON pack_phrases(pack_id);
CREATE INDEX IF NOT EXISTS idx_pack_phrases_key ON pack_phrases(text_key);
";
        cmd.ExecuteNonQuery();

        // 首次打开就留一份台账，哪怕还没导入任何词库
        if (!File.Exists(Paths.PacksFile)) WriteLedger();
    }

    public List<PackInfo> ListPacks()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = @"SELECT id,name,kind,source_file,source_id,source_sha,note,words,records,skipped,enabled,priority,added_at
                            FROM packs ORDER BY priority, added_at";
        using var r = cmd.ExecuteReader();
        var list = new List<PackInfo>();
        while (r.Read())
            list.Add(new PackInfo
            {
                Id = r.GetString(0),
                Name = r.GetString(1),
                Kind = r.GetString(2),
                SourceFile = r.GetString(3),
                SourceId = r.GetString(4),
                SourceSha = r.GetString(5),
                Note = r.GetString(6),
                Words = r.GetInt32(7),
                Records = r.GetInt32(8),
                Skipped = r.GetString(9),
                Enabled = r.GetInt32(10) != 0,
                Priority = r.GetInt32(11),
                AddedAt = r.GetInt64(12)
            });
        return list;
    }

    public PackInfo? FindPack(string id)
        => ListPacks().FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>导入一个 .scel：解析、过滤、去重、按包写入。</summary>
    public ScelImportResult ImportScel(string path, ScelImportOptions? options = null)
    {
        var opt = options ?? new ScelImportOptions();
        var dict = ScelFile.Parse(path);
        var result = new ScelImportResult();

        var name = string.IsNullOrWhiteSpace(opt.Name)
            ? (string.IsNullOrWhiteSpace(dict.Name) ? Path.GetFileNameWithoutExtension(path) : dict.Name)
            : opt.Name!;

        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

        var id = string.IsNullOrWhiteSpace(opt.Id) ? MakePackId(name, sha) : opt.Id!;
        while (FindPack(id) is not null) id += "-2";

        // 按权重从小到大（越小越常用）取前 N 个
        var picked = dict.Entries
            .OrderBy(e => e.Weight)
            .ThenBy(e => e.Text, StringComparer.Ordinal)
            .Take(opt.MaxWords)
            .ToList();

        var rows = new List<(string Text, string Key, string Code, string Abbr, int Weight)>();
        var usedText = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedCode = new HashSet<string>(StringComparer.Ordinal);

        void Skip(string why)
        {
            result.Skipped++;
            result.SkippedBy[why] = result.SkippedBy.GetValueOrDefault(why) + 1;
        }

        foreach (var e in picked)
        {
            if (string.IsNullOrWhiteSpace(e.Text)) { Skip("空词条"); continue; }
            if (e.Text.Length > Mschxudp.MaxWordLength) { Skip("词面过长"); continue; }
            if (opt.SkipSingleChar && e.Text.Length == 1) { Skip("单字词"); continue; }
            if (!IsAllHan(e.Text)) { Skip("非汉字"); continue; }

            var code = e.Full;
            if (!IsValidCode(code) || code.Length > Mschxudp.MaxCodeLength) { Skip("编码不合法"); continue; }

            var key = NormalizeText(e.Text);
            if (!usedText.Add(key)) { Skip("同词重复"); continue; }
            if (!usedCode.Add(code)) { Skip("同码冲突"); continue; }

            var abbr = opt.FullOnly ? "" : e.Abbr;
            if (abbr.Length > 0 && (!IsValidCode(abbr) || abbr.Length > Mschxudp.MaxCodeLength)) abbr = "";
            if (abbr.Length > 0 && !usedCode.Add(abbr)) abbr = "";

            rows.Add((e.Text.Trim(), key, code, abbr, e.Weight));
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var pack = new PackInfo
        {
            Id = id,
            Name = name,
            Kind = "scel",
            SourceFile = Path.GetFileName(path),
            SourceId = "",
            SourceSha = sha,
            Note = dict.Note,
            Words = rows.Count,
            Records = rows.Sum(x => x.Abbr.Length > 0 ? 2 : 1),
            Skipped = string.Join(",", result.SkippedBy.Select(kv => $"{kv.Key} {kv.Value}")),
            Enabled = true,
            Priority = 10 + ListPacks().Count,
            AddedAt = now
        };

        using var tx = _conn.BeginTransaction();

        using (var cmd = _conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO packs (id,name,kind,source_file,source_id,source_sha,note,words,records,skipped,enabled,priority,added_at)
                                VALUES ($id,$name,$kind,$file,$sid,$sha,$note,$words,$records,$skipped,$enabled,$priority,$at)";
            cmd.Parameters.AddWithValue("$id", pack.Id);
            cmd.Parameters.AddWithValue("$name", pack.Name);
            cmd.Parameters.AddWithValue("$kind", pack.Kind);
            cmd.Parameters.AddWithValue("$file", pack.SourceFile);
            cmd.Parameters.AddWithValue("$sid", pack.SourceId);
            cmd.Parameters.AddWithValue("$sha", pack.SourceSha);
            cmd.Parameters.AddWithValue("$note", pack.Note);
            cmd.Parameters.AddWithValue("$words", pack.Words);
            cmd.Parameters.AddWithValue("$records", pack.Records);
            cmd.Parameters.AddWithValue("$skipped", pack.Skipped);
            cmd.Parameters.AddWithValue("$enabled", pack.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$priority", pack.Priority);
            cmd.Parameters.AddWithValue("$at", pack.AddedAt);
            cmd.ExecuteNonQuery();
        }

        using (var cmd = _conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO pack_phrases (pack_id,text,text_key,code,abbr,weight) VALUES ($p,$t,$k,$c,$a,$w)";
            var p1 = cmd.Parameters.Add("$p", Microsoft.Data.Sqlite.SqliteType.Text);
            var p2 = cmd.Parameters.Add("$t", Microsoft.Data.Sqlite.SqliteType.Text);
            var p3 = cmd.Parameters.Add("$k", Microsoft.Data.Sqlite.SqliteType.Text);
            var p4 = cmd.Parameters.Add("$c", Microsoft.Data.Sqlite.SqliteType.Text);
            var p5 = cmd.Parameters.Add("$a", Microsoft.Data.Sqlite.SqliteType.Text);
            var p6 = cmd.Parameters.Add("$w", Microsoft.Data.Sqlite.SqliteType.Integer);
            foreach (var row in rows)
            {
                p1.Value = pack.Id; p2.Value = row.Text; p3.Value = row.Key;
                p4.Value = row.Code; p5.Value = row.Abbr; p6.Value = row.Weight;
                cmd.ExecuteNonQuery();
            }
        }

        tx.Commit();

        result.Pack = pack;
        result.Imported = rows.Count;
        result.Notes.AddRange(dict.Problems);
        WriteLedger($"ADD     {pack.Id}  {pack.SourceFile}  {pack.Words} 词 / {pack.Records} 条  跳过: {pack.Skipped}");
        return result;
    }

    /// <summary>删除整个包（连同它的词）。</summary>
    public bool RemovePack(string id)
    {
        var pack = FindPack(id);
        if (pack is null) return false;

        using var tx = _conn.BeginTransaction();
        using (var cmd = _conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM pack_phrases WHERE pack_id=$id";
            cmd.Parameters.AddWithValue("$id", pack.Id);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = _conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM packs WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", pack.Id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();

        WriteLedger($"REMOVE  {pack.Id}  {pack.Words} 词 / {pack.Records} 条");
        return true;
    }

    public bool SetPackEnabled(string id, bool enabled)
    {
        var pack = FindPack(id);
        if (pack is null) return false;
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE packs SET enabled=$e WHERE id=$id";
        cmd.Parameters.AddWithValue("$e", enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", pack.Id);
        cmd.ExecuteNonQuery();
        WriteLedger($"{(enabled ? "ENABLE " : "DISABLE")}  {pack.Id}");
        return true;
    }

    public bool SetPackPriority(string id, int priority)
    {
        var pack = FindPack(id);
        if (pack is null) return false;
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE packs SET priority=$p WHERE id=$id";
        cmd.Parameters.AddWithValue("$p", priority);
        cmd.Parameters.AddWithValue("$id", pack.Id);
        cmd.ExecuteNonQuery();
        WriteLedger($"PRIORITY {pack.Id} -> {priority}");
        return true;
    }

    /// <summary>某个包里的词（给界面看、给投影用）。</summary>
    public List<PackPhrase> ListPackPhrases(string packId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT text,code,abbr,weight FROM pack_phrases WHERE pack_id=$id";
        cmd.Parameters.AddWithValue("$id", packId);
        using var r = cmd.ExecuteReader();
        var list = new List<PackPhrase>();
        while (r.Read())
            list.Add(new PackPhrase(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3)));
        return list;
    }

    private List<(string Text, string Key, string Code, string Abbr, int Weight)> PackPhrases(string packId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT text,text_key,code,abbr,weight FROM pack_phrases WHERE pack_id=$id";
        cmd.Parameters.AddWithValue("$id", packId);
        using var r = cmd.ExecuteReader();
        var list = new List<(string, string, string, string, int)>();
        while (r.Read())
            list.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4)));
        return list;
    }

    /// <summary>写 packs.json 并追加一行 packs.log。台账只供人看，不参与逻辑。</summary>
    public void WriteLedger(string? line = null)
    {
        try
        {
            var packs = ListPacks();
            var snapshot = new
            {
                schema = 1,
                updatedAt = DateTimeOffset.UtcNow.ToString("o"),
                packs = packs.Select(p => new
                {
                    p.Id, p.Name, p.Kind, p.Enabled, p.Priority, p.Words, p.Records,
                    p.SourceFile, p.SourceSha, p.Note,
                    addedAt = DateTimeOffset.FromUnixTimeSeconds(p.AddedAt).ToString("o")
                })
            };
            var json = JsonSerializer.Serialize(snapshot, LedgerJson);
            File.WriteAllText(Paths.PacksFile, json, new UTF8Encoding(false));

            if (!string.IsNullOrEmpty(line))
                File.AppendAllText(Paths.PacksLog,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}", Encoding.UTF8);
        }
        catch { /* 台账失败不影响主流程 */ }
    }

    private static readonly JsonSerializerOptions LedgerJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string MakePackId(string name, string sha)
    {
        var sb = new StringBuilder();
        foreach (var ch in name.ToLowerInvariant())
        {
            if (ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9') sb.Append(ch);
            else if (ch == '-' || ch == '_' || ch == ' ' || ch == '　') sb.Append('-');
        }
        var id = sb.ToString().Trim('-');
        // 中文名会被全部过滤掉，退回内容哈希，保证 id 唯一且稳定
        if (id.Length == 0) id = "pack-" + sha[..8];
        return id.Length > 32 ? id[..32] : id;
    }

    private static bool IsAllHan(string s)
        => s.Length > 0 && s.All(c => c >= 0x4E00 && c <= 0x9FFF);
}
