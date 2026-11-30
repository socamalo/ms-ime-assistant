using System.Text;
using MsImeDict.Core;

namespace MsImeDict.Cli;

public static class Program
{
    /// <summary>版本号来自 Directory.Build.props，全仓库唯一来源。</summary>
    public static string Version => AppInfo.Version;

    public static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        if (args.Length == 1 && args[0] is "-v" or "--version" or "version")
        {
            Console.WriteLine($"msimdict {Version}");
            return 0;
        }

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Usage();
            return 0;
        }

        var cmd = args[0];
        var rest = args.Skip(1).ToArray();

        try
        {
            return cmd switch
            {
                "dump" => Dump(),
                "verify" => Verify(),
                "encode" => Encode(rest),
                "list" => ListCmd(),
                "add" => Add(rest),
                "edit" => Edit(rest),
                "remove" => Remove(rest),
                "preview" => Preview(),
                "deploy" => Deploy(),
                "export" => Export(rest),
                "backup" => Backup(),
                "rollback" => Rollback(rest),
                "clean" => Clean(),
                "sync" => Sync(),
                "pack" => Pack(rest),
                _ => Unknown(cmd)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"错误：{ex.Message}");
            return 1;
        }
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"未知命令：{cmd}");
        Usage();
        return 1;
    }

    private static void Usage()
    {
        Console.WriteLine("""
        ms-ime-dict —— 微软拼音个人词库工具

          dump                      列出输入法当前的自定义短语
          verify                    对自定义短语文件做结构体检
          encode <文本>              只看会生成哪些编码
          list                      列出母库词条（一个词一行）
          add <文本> [选项]           加入词库并部署
                 --code <编码>       指定全拼编码（不给就自动生成）
                 --rank <1-9>       指定候选位，默认 1
                 --no-deploy         只入库，不写输入法
          edit <词条> [选项]          改已有词条（候选位/编码/简拼/来源/启停）
                 --rank <1-9>       候选位
                 --code <编码>       全拼编码
                 --abbr <编码>       简拼编码，给空串表示不要简拼
                 --source <来源>     来源标记（selection / clipboard / manual / cli）
                 --enable / --disable  启用或停用
          remove <id>               删除词条并部署
          preview                   预览将要写入的内容
          deploy                    把母库投影写入输入法
          export <路径>              导出 .dat（可手动导入输入法）
          backup                    备份当前自定义短语文件
          rollback [备份路径]        回滚到指定备份（不给就用最近一份）
          clean                     删除自定义短语文件，回到「从没有短语」的状态
          sync                      把变更同步到私有仓库
          version                   显示版本号
        """);
        Console.WriteLine($"版本 {Version}");
    }

    // ---------- 查看 ----------

    private static int Dump()
    {
        var path = Paths.LexFile;
        if (!File.Exists(path))
        {
            Console.WriteLine($"文件不存在：{path}");
            Console.WriteLine("（该文件在第一次添加自定义短语时才会生成）");
            return 0;
        }
        var entries = Mschxudp.Parse(File.ReadAllBytes(path));
        Console.WriteLine($"{path}  共 {entries.Count} 条");
        Console.WriteLine();
        foreach (var e in entries)
            Console.WriteLine($"  候选位{e.Order}  {e.Code,-32} -> {e.Word}");
        return 0;
    }

    private static int Verify()
    {
        var path = Paths.LexFile;
        if (!File.Exists(path))
        {
            Console.WriteLine($"文件不存在：{path}");
            return 0;
        }
        var data = File.ReadAllBytes(path);
        var problems = Mschxudp.Validate(data);
        Console.WriteLine($"文件：{path}");
        Console.WriteLine($"大小：{data.Length} 字节   sha256：{ImeDeployer.Sha256(data)}");
        if (problems.Count == 0)
        {
            Console.WriteLine("体检结果：全部通过");
            return 0;
        }
        Console.WriteLine($"体检结果：{problems.Count} 个问题");
        foreach (var p in problems) Console.WriteLine("  - " + p);
        return 1;
    }

    private static int Encode(string[] rest)
    {
        if (rest.Length == 0) { Console.Error.WriteLine("用法：encode <文本>"); return 1; }
        var text = string.Join(' ', rest);
        var enc = new PinyinEncoder().Encode(text);
        Console.WriteLine($"文本：{text}");
        Console.WriteLine($"全拼：{enc.Full}");
        Console.WriteLine($"简拼：{enc.Abbr}");
        Console.WriteLine($"可用编码：{(enc.CandidateCodes.Count == 0 ? "（无）" : string.Join(", ", enc.CandidateCodes))}");
        foreach (var n in enc.Notes) Console.WriteLine("  ! " + n);
        return 0;
    }

    private static int ListCmd()
    {
        using var store = new PhraseStore();
        var list = store.List();
        Console.WriteLine($"母库：{store.DatabaseFile}  共 {list.Count} 个词");
        Console.WriteLine();
        Console.WriteLine($"  {"词条",-12} {"编码",-24} {"简拼编码",-12} 候选位  状态");
        Console.WriteLine($"  {new string('-', 12)} {new string('-', 24)} {new string('-', 12)} ------  ----");
        foreach (var p in list)
            Console.WriteLine($"  {p.Text,-12} {p.Code,-24} {(p.Abbr.Length == 0 ? "（无）" : p.Abbr),-12} {p.Rank,6}  {(p.Enabled ? "启用" : "停用")}");
        return 0;
    }

    // ---------- 增删 ----------

    private static int Add(string[] rest)
    {
        var opts = ParseOptions(rest, out var positional);
        if (positional.Count == 0) { Console.Error.WriteLine("用法：add <文本> [--code x] [--rank n] [--no-deploy]"); return 1; }
        var text = string.Join(' ', positional);

        using var store = new PhraseStore();

        // 加词前先查一遍：同一个词不重复入库；显式给了 --rank 时顺手修正候选位
        var existing = store.FindByText(text);
        if (existing is not null)
        {
            if (opts.TryGetValue("--rank", out var wanted) && int.TryParse(wanted, out var newRank)
                && newRank != existing.Rank)
            {
                existing.Rank = Math.Clamp(newRank, Mschxudp.MinOrder, Mschxudp.MaxOrder);
                existing.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                existing.Rev++;
                store.ApplyChange(new ChangeRecord
                {
                    Id = existing.Id, Rev = existing.Rev, Op = "upsert", Text = existing.Text,
                    Code = existing.Code, Abbr = existing.Abbr, Rank = existing.Rank,
                    Enabled = existing.Enabled, Source = existing.Source,
                    Ts = existing.UpdatedAt, Dev = DeviceId.Value
                });
                Console.WriteLine($"「{text}」已在词典中，候选位改为 {existing.Rank}");
                return DoDeploy(store);
            }

            var abbr = existing.Abbr.Length == 0 ? "（无）" : existing.Abbr;
            Console.WriteLine($"「{text}」已在词典中：编码 {existing.Code}，简拼 {abbr}");
            return 0;
        }

        var codes = new List<string>();
        if (opts.TryGetValue("--code", out var explicitCode) && !string.IsNullOrWhiteSpace(explicitCode))
        {
            var code = explicitCode.Trim().ToLowerInvariant();
            if (!PhraseStore.IsValidCode(code))
            {
                Console.Error.WriteLine($"编码 '{code}' 不合法：只允许 a-z 和 '，长度 1..32，且不能以 u/v 开头");
                return 1;
            }
            codes.Add(code);
        }
        else
        {
            var enc = new PinyinEncoder().Encode(text);
            codes.AddRange(enc.CandidateCodes);
            foreach (var n in enc.Notes) Console.WriteLine("  ! " + n);
        }

        int rank = 1;
        if (opts.TryGetValue("--rank", out var rankText) && int.TryParse(rankText, out var r)) rank = r;

        if (codes.Count == 0)
        {
            Console.Error.WriteLine("生成不出可用编码，可用 --code 手工指定");
            return 1;
        }

        var phrase = store.Add(text, codes[0], rank, source: "cli");
        var abbrText = phrase.Abbr.Length == 0 ? "（无）" : phrase.Abbr;
        Console.WriteLine($"  已入库 {phrase.Code} -> {text}  简拼 {abbrText}  候选位{phrase.Rank}");

        if (opts.ContainsKey("--no-deploy")) return 0;
        return DoDeploy(store);
    }

    private static int Remove(string[] rest)
    {
        if (rest.Length == 0) { Console.Error.WriteLine("用法：remove <id 或 词条>"); return 1; }

        using var store = new PhraseStore();
        var key = rest[0];

        // 先按 id 找，找不到再按词条找——list 里不再显示 id，用户手里只有词条
        var phrase = store.List(true).FirstOrDefault(p => p.Id == key)
                     ?? store.FindByText(string.Join(' ', rest));

        if (phrase is null) { Console.Error.WriteLine($"找不到词条 {key}"); return 1; }
        if (!store.Remove(phrase.Id)) { Console.Error.WriteLine($"删除失败 {phrase.Id}"); return 1; }

        Console.WriteLine($"已删除「{phrase.Text}」({phrase.Id})");
        return DoDeploy(store);
    }

    /// <summary>
    /// 改已有词条的元数据（候选位、编码、简拼、来源、启用状态）。
    /// 用来修正历史数据，也是一条变更，会同步到其他设备。
    /// </summary>
    private static int Edit(string[] rest)
    {
        var opts = ParseOptions(rest, out var positional);
        if (positional.Count == 0)
        {
            Console.Error.WriteLine("用法：edit <词条> [--rank n] [--code x] [--abbr x] [--source s] [--enable|--disable]");
            return 1;
        }

        var text = string.Join(' ', positional);
        using var store = new PhraseStore();
        var phrase = store.FindByText(text);
        if (phrase is null) { Console.Error.WriteLine($"找不到词条「{text}」"); return 1; }

        var changed = new List<string>();

        if (opts.TryGetValue("--rank", out var rankText) && int.TryParse(rankText, out var rank))
        {
            phrase.Rank = Math.Clamp(rank, Mschxudp.MinOrder, Mschxudp.MaxOrder);
            changed.Add($"候选位 {phrase.Rank}");
        }

        if (opts.TryGetValue("--code", out var codeText) && !string.IsNullOrWhiteSpace(codeText))
        {
            var code = codeText.Trim().ToLowerInvariant();
            if (!PhraseStore.IsValidCode(code))
            {
                Console.Error.WriteLine($"编码 '{code}' 不合法：只允许 a-z 和 '，长度 1..32");
                return 1;
            }
            phrase.Code = code;
            changed.Add($"编码 {code}");
        }

        if (opts.TryGetValue("--abbr", out var abbrText))
        {
            phrase.Abbr = abbrText.Trim().ToLowerInvariant();
            changed.Add($"简拼 {(phrase.Abbr.Length == 0 ? "（无）" : phrase.Abbr)}");
        }

        if (opts.TryGetValue("--source", out var sourceText) && !string.IsNullOrWhiteSpace(sourceText))
        {
            phrase.Source = sourceText.Trim();
            changed.Add($"来源 {phrase.Source}");
        }

        if (opts.ContainsKey("--enable")) { phrase.Enabled = true; changed.Add("启用"); }
        if (opts.ContainsKey("--disable")) { phrase.Enabled = false; changed.Add("停用"); }

        if (changed.Count == 0) { Console.WriteLine("没有要改的内容"); return 0; }

        phrase.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        phrase.Rev++;
        store.ApplyChange(new ChangeRecord
        {
            Id = phrase.Id, Rev = phrase.Rev, Op = "upsert", Text = phrase.Text,
            Code = phrase.Code, Abbr = phrase.Abbr, Rank = phrase.Rank,
            Enabled = phrase.Enabled, Source = phrase.Source,
            Ts = phrase.UpdatedAt, Dev = DeviceId.Value
        });

        Console.WriteLine($"「{text}」已更新：" + string.Join("，", changed));
        return DoDeploy(store);
    }

    // ---------- 部署 ----------

    private static int Preview()
    {
        using var store = new PhraseStore();
        var deployer = new ImeDeployer();
        var (entries, result) = deployer.Preview(store.Project());
        if (!result.Ok)
        {
            Console.Error.WriteLine(result.Message);
            foreach (var p in result.Problems) Console.Error.WriteLine("  - " + p);
            return 1;
        }
        Console.WriteLine($"将要写入 {entries.Count} 条（母库 {result.KeptCount} 条 + 原有 {entries.Count - result.KeptCount} 条）");
        foreach (var e in entries)
            Console.WriteLine($"  候选位{e.Order}  {e.Code,-32} -> {e.Word}");
        return 0;
    }

    private static int Deploy() => DoDeploy(new PhraseStore());

    private static int DoDeploy(PhraseStore store)
    {
        var deployer = new ImeDeployer();
        var result = deployer.Deploy(store.Project());
        Console.WriteLine(result.Message);
        foreach (var p in result.Problems) Console.Error.WriteLine("  - " + p);
        if (result.BackupPath is not null) Console.WriteLine($"备份：{result.BackupPath}");
        return result.Ok ? 0 : 1;
    }

    // ---------- 导出 / 备份 / 回滚 ----------

    private static int Export(string[] rest)
    {
        if (rest.Length == 0) { Console.Error.WriteLine("用法：export <路径.dat>"); return 1; }
        using var store = new PhraseStore();
        var entries = store.Project();
        var bytes = Mschxudp.Serialize(entries);
        File.WriteAllBytes(rest[0], bytes);
        Console.WriteLine($"已导出 {entries.Count} 条 -> {rest[0]}  ({bytes.Length} 字节)");
        Console.WriteLine("导入方式：设置 -> 时间和语言 -> 语言 -> 中文 -> 微软拼音选项 -> 词库和自学习 -> 添加或编辑自定义短语 -> 导入");
        return 0;
    }

    private static int Backup()
    {
        var path = Paths.LexFile;
        if (!File.Exists(path)) { Console.WriteLine("没有可备份的文件（自定义短语库尚不存在）"); return 0; }
        Directory.CreateDirectory(Paths.BackupDir);
        var dst = Path.Combine(Paths.BackupDir, $"ChsPinyinEUDPv1.lex.{DateTime.Now:yyyyMMdd-HHmmss}.bak");
        File.Copy(path, dst, overwrite: true);
        Console.WriteLine($"已备份 -> {dst}");
        return 0;
    }

    private static int Rollback(string[] rest)
    {
        var deployer = new ImeDeployer();
        string? backup = rest.FirstOrDefault();
        if (backup is null || !File.Exists(backup))
        {
            if (!Directory.Exists(Paths.BackupDir)) { Console.Error.WriteLine("没有可用备份"); return 1; }
            backup = Directory.EnumerateFiles(Paths.BackupDir, "ChsPinyinEUDPv1.lex.*.bak")
                               .OrderByDescending(f => f).FirstOrDefault();
        }
        if (backup is null || !File.Exists(backup)) { Console.Error.WriteLine("没有可用备份"); return 1; }
        if (!deployer.Rollback(backup)) { Console.Error.WriteLine("回滚失败"); return 1; }
        Console.WriteLine($"已回滚到 {backup}");
        return 0;
    }

    private static int Clean()
    {
        var deployer = new ImeDeployer();
        if (deployer.RemoveCompletely())
        {
            Console.WriteLine("已删除自定义短语文件，输入法回到「从没有自定义短语」的状态");
            return 0;
        }
        Console.WriteLine("没有可删除的自定义短语文件");
        return 0;
    }

    // ---------- 词库包 ----------

    private static int Pack(string[] args)
    {
        var sub = args.Length > 0 ? args[0] : "list";
        var rest = args.Skip(1).ToArray();
        var noDeploy = Has(rest, "--no-deploy");

        using var store = new PhraseStore();

        switch (sub)
        {
            case "list":
            {
                var packs = store.ListPacks();
                if (packs.Count == 0)
                {
                    Console.WriteLine("还没有导入任何词库包。用 `msimdict pack import <文件.scel>` 导入。");
                    return 0;
                }
                Console.WriteLine($"{"ID",-16} {"名称",-28} {"词数",6} {"条数",7} {"优先级",4} 状态");
                foreach (var p in packs)
                    Console.WriteLine($"{p.Id,-16} {Trim(p.Name, 28),-28} {p.Words,6} {p.Records,7} {p.Priority,4} " +
                        (p.Enabled ? "启用" : "停用"));
                return 0;
            }

            case "import":
            {
                if (rest.Length == 0) { Console.Error.WriteLine("用法：pack import <文件.scel> [--max N] [--full-only] [--allow-single] [--id ID] [--name 名称]"); return 1; }
                var path = rest[0];
                if (!File.Exists(path)) { Console.Error.WriteLine("文件不存在: " + path); return 1; }

                var opt = new ScelImportOptions
                {
                    MaxWords = ArgInt(rest, "--max") ?? 10000,
                    FullOnly = Has(rest, "--full-only"),
                    SkipSingleChar = !Has(rest, "--allow-single"),
                    Id = Arg(rest, "--id"),
                    Name = Arg(rest, "--name")
                };

                var result = store.ImportScel(path, opt);
                var pack = result.Pack!;
                Console.WriteLine($"已导入「{pack.Name}」({pack.Id})：{pack.Words} 词 / {pack.Records} 条");
                if (result.Skipped > 0)
                    Console.WriteLine("  跳过：" + string.Join("，", result.SkippedBy.Select(kv => $"{kv.Key} {kv.Value}")));
                foreach (var note in result.Notes) Console.WriteLine("  提示：" + note);

                if (noDeploy) return 0;
                var deploy = new ImeDeployer().Deploy(store.Project());
                Console.WriteLine(deploy.Ok
                    ? $"  已写入输入法 {deploy.EntryCount} 条，约 25 秒后生效"
                    : "  写入失败：" + deploy.Message);
                return deploy.Ok ? 0 : 1;
            }

            case "remove":
            {
                if (rest.Length == 0) { Console.Error.WriteLine("用法：pack remove <id>"); return 1; }
                if (!store.RemovePack(rest[0])) { Console.Error.WriteLine("找不到词库包 " + rest[0]); return 1; }
                if (noDeploy) { Console.WriteLine("已删除（未写入输入法）"); return 0; }
                var deploy = new ImeDeployer().Deploy(store.Project());
                Console.WriteLine(deploy.Ok
                    ? $"已删除，输入法现在 {deploy.EntryCount} 条，约 25 秒后生效"
                    : "写入失败：" + deploy.Message);
                return deploy.Ok ? 0 : 1;
            }

            case "enable":
            case "disable":
            {
                if (rest.Length == 0) { Console.Error.WriteLine($"用法：pack {sub} <id>"); return 1; }
                if (!store.SetPackEnabled(rest[0], sub == "enable")) { Console.Error.WriteLine("找不到词库包 " + rest[0]); return 1; }
                if (noDeploy) { Console.WriteLine("已" + sub + "（未写入输入法）"); return 0; }
                var deploy = new ImeDeployer().Deploy(store.Project());
                Console.WriteLine(deploy.Ok ? $"已{sub}，输入法现在 {deploy.EntryCount} 条" : "写入失败：" + deploy.Message);
                return deploy.Ok ? 0 : 1;
            }

            case "priority":
            {
                if (rest.Length < 2) { Console.Error.WriteLine("用法：pack priority <id> <数字>"); return 1; }
                if (!int.TryParse(rest[1], out var pr)) { Console.Error.WriteLine("优先级必须是数字"); return 1; }
                if (!store.SetPackPriority(rest[0], pr)) { Console.Error.WriteLine("找不到词库包 " + rest[0]); return 1; }
                Console.WriteLine("已更新优先级");
                return 0;
            }

            default:
                Console.Error.WriteLine("用法：pack list | import <scel> | remove <id> | enable <id> | disable <id> | priority <id> <n>");
                return 1;
        }
    }

    private static bool Has(string[] args, string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);

    private static string? Arg(string[] args, string flag)
    {
        var i = Array.FindIndex(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int? ArgInt(string[] args, string flag)
        => int.TryParse(Arg(args, flag), out var v) ? v : null;

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    private static int Sync()
    {
        var settings = ConfigFile.LoadSync();
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.RemoteUrl))
        {
            Console.Error.WriteLine("同步未配置。在 settings.json 里把 SyncEnabled 设为 true，并填 RemoteUrl。");
            Console.Error.WriteLine("settings 路径：" + Paths.SettingsFile);
            return 1;
        }

        using var store = new PhraseStore();
        var agent = new SyncAgent(store);
        var result = agent.Sync(settings);
        Console.WriteLine(result.Message);
        foreach (var step in result.Steps) Console.WriteLine("  - " + step);
        if (result.Pushed > 0 || result.Pulled > 0)
            Console.WriteLine($"  上传 {result.Pushed} 个变更文件，下载 {result.Pulled} 个");

        // 拉回来的词条要重新投影进输入法
        if (result.Ok && result.Pulled > 0)
        {
            var deploy = new ImeDeployer().Deploy(store.Project());
            Console.WriteLine(deploy.Ok
                ? $"  已把 {deploy.EntryCount} 条写入输入法"
                : $"  写入输入法失败：{deploy.Message}");
            foreach (var p in deploy.Problems) Console.WriteLine("    - " + p);
            if (!deploy.Ok) return 1;
        }

        return result.Ok ? 0 : 1;
    }

    // ---------- 参数解析 ----------

    private static Dictionary<string, string> ParseOptions(string[] args, out List<string> positional)
    {
        var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        positional = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    opts[args[i]] = args[i + 1];
                    i++;
                }
                else opts[args[i]] = "true";
            }
            else positional.Add(args[i]);
        }
        return opts;
    }
}
