using System.Text;

namespace MsImeDict.Core;

/// <summary>搜狗词库里的一个词条：词面 + 音节序列 + 权重序号（越小越常用）。</summary>
public sealed class ScelEntry
{
    public string Text { get; init; } = "";
    public string[] Syllables { get; init; } = Array.Empty<string>();
    public int Weight { get; init; }

    /// <summary>全拼编码（音节直接拼接，不带撇号）。</summary>
    public string Full => string.Concat(Syllables);

    /// <summary>首字母简拼；单字词为空。</summary>
    public string Abbr => Text.Length <= 1
        ? ""
        : string.Concat(Syllables.Select(s => s.Length > 0 ? s[..1] : ""));
}

/// <summary>解析好的搜狗细胞词库（.scel）。</summary>
public sealed class ScelDictionary
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string Note { get; init; } = "";
    public string Signature { get; init; } = "";
    public uint GroupsHeader { get; init; }
    public uint WordsHeader { get; init; }
    public List<ScelEntry> Entries { get; init; } = new();
    public List<string> Problems { get; init; } = new();
}

/// <summary>
/// 搜狗细胞词库解析。
///
/// 实测结构（2026-11-30，10 个样本全部精确读到文件尾）：
///   0x0000  8 字节签名：新版 40 15 00 00 44 43 53 01（DCS），老版 40 0F 00 00 C4 6C 2C 00
///   0x0120  u32 组数（同拼音的词算一组）
///   0x0124  u32 展开后的词数
///   0x0130  词库名（UTF-16LE，定长区到 0x338）
///   0x0338  类型/地点（到 0x540）
///   0x0540  备注（到 0xD40）
///   0x0D40  示例词（到 0x1540）
///   0x1540  u32 拼音表条数（413），随后每条 (idx u16, len u16, 拼音 UTF-16LE)
///   0x2628  词条区：u16 同音词数、u16 拼音索引字节数、索引数组，
///           然后每个词：u16 词长、词面、u16 扩展长度、扩展（前 2 字节是权重）
/// </summary>
public static class ScelFile
{
    private const int HeaderGroups = 0x120;
    private const int HeaderWords = 0x124;
    private const int NameStart = 0x130;
    private const int TypeStart = 0x338;
    private const int NoteStart = 0x540;
    private const int SampleStart = 0xD40;
    private const int PinyinTableStart = 0x1540;
    private const int WordSection = 0x2628;

    public static bool LooksLikeScel(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var head = new byte[8];
            if (fs.Read(head, 0, 8) < 8) return false;
            return IsKnownSignature(head);
        }
        catch { return false; }
    }

    public static ScelDictionary Parse(string path)
    {
        var b = File.ReadAllBytes(path);
        return Parse(b);
    }

    public static ScelDictionary Parse(byte[] b)
    {
        if (b.Length < WordSection) throw new FormatException("文件太小，不是搜狗词库");

        var signature = IdentifySignature(b);
        if (signature is null) throw new FormatException("签名不是搜狗词库（前 8 字节不匹配）");

        var problems = new List<string>();
        var groups = ReadU32(b, HeaderGroups);
        var wordsHeader = ReadU32(b, HeaderWords);

        if (b.Length < PinyinTableStart + 4) throw new FormatException("缺少拼音表");

        var pyCount = (int)ReadU32(b, PinyinTableStart);
        if (pyCount <= 0 || pyCount > 2000) throw new FormatException($"拼音表条数异常：{pyCount}");

        var table = new string[pyCount];
        var pos = PinyinTableStart + 4;
        for (var i = 0; i < pyCount; i++)
        {
            if (pos + 4 > b.Length) throw new FormatException("拼音表越界");
            var idx = ReadU16(b, pos);
            var len = ReadU16(b, pos + 2);
            if (idx >= pyCount || len == 0 || len > 200 || pos + 4 + len > b.Length)
                throw new FormatException($"拼音表第 {i} 项异常");
            table[idx] = Encoding.Unicode.GetString(b, pos + 4, len);
            pos += 4 + len;
        }

        if (pos != WordSection)
            problems.Add($"拼音表结束于 0x{pos:x}，与预期 0x{WordSection:x} 不符");

        var entries = new List<ScelEntry>((int)Math.Min(wordsHeader, 200000));
        pos = WordSection;
        var parsedGroups = 0;

        for (var g = 0; g < groups; g++)
        {
            if (pos + 4 > b.Length) { problems.Add($"第 {g} 组越界"); break; }

            var same = ReadU16(b, pos);
            var pyLen = ReadU16(b, pos + 2);
            if (same == 0 || pyLen == 0 || (pyLen & 1) != 0 || pyLen > 256)
            {
                problems.Add($"第 {g} 组头部异常（same={same}, pyLen={pyLen}）");
                break;
            }

            var q = pos + 4;
            var syllables = new string[pyLen / 2];
            var bad = false;
            for (var i = 0; i < syllables.Length; i++)
            {
                if (q + 2 > b.Length) { bad = true; break; }
                var id = ReadU16(b, q);
                if (id >= pyCount) { problems.Add($"拼音索引越界：{id}"); bad = true; break; }
                syllables[i] = table[id];
                q += 2;
            }
            if (bad) break;

            for (var k = 0; k < same; k++)
            {
                if (q + 2 > b.Length) { bad = true; break; }
                var wLen = ReadU16(b, q);
                if (wLen == 0 || wLen > 512 || (wLen & 1) != 0 || q + 2 + wLen + 2 > b.Length) { bad = true; break; }

                var text = Encoding.Unicode.GetString(b, q + 2, wLen);
                var extLen = ReadU16(b, q + 2 + wLen);
                var weight = extLen >= 2 ? ReadU16(b, q + 4 + wLen) : 0;
                entries.Add(new ScelEntry { Text = text, Syllables = syllables, Weight = weight });
                q += 2 + wLen + 2 + extLen;
            }
            if (bad) { problems.Add($"第 {g} 组词条越界"); break; }

            pos = q;
            parsedGroups++;
        }

        if (pos != b.Length && problems.Count == 0)
            problems.Add($"词条区结束于 0x{pos:x}，文件长 0x{b.Length:x}");

        return new ScelDictionary
        {
            Name = ReadText(b, NameStart, TypeStart - NameStart),
            Type = ReadText(b, TypeStart, NoteStart - TypeStart),
            Note = ReadText(b, NoteStart, SampleStart - NoteStart),
            Signature = signature,
            GroupsHeader = groups,
            WordsHeader = wordsHeader,
            Entries = entries,
            Problems = problems
        };
    }

    private static bool IsKnownSignature(byte[] head)
    {
        if (head[0] != 0x40) return false;
        // 老版 40 0F 00 00 C4 6C 2C 00
        if (head[1] == 0x0F) return true;
        // 新版 40 15 00 00 44 43 53 01
        return head[1] == 0x15 && head[4] == 0x44 && head[5] == 0x43 && head[6] == 0x53;
    }

    private static string? IdentifySignature(byte[] b)
    {
        if (b.Length < 8 || !IsKnownSignature(b[..8])) return null;
        return b[1] == 0x0F ? "old" : "dcs";
    }

    private static string ReadText(byte[] b, int start, int len)
    {
        if (start + len > b.Length) return "";
        var s = Encoding.Unicode.GetString(b, start, len);
        var zero = s.IndexOf('\0');
        return (zero >= 0 ? s[..zero] : s).Trim();
    }

    private static ushort ReadU16(byte[] b, int o) => BitConverter.ToUInt16(b, o);
    private static uint ReadU32(byte[] b, int o) => BitConverter.ToUInt32(b, o);
}
