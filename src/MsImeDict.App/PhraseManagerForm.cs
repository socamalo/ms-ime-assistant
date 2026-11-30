using System.Drawing;
using System.Windows.Forms;
using MsImeDict.Core;

namespace MsImeDict.App;

/// <summary>
/// 词库管理界面。
///
/// 左边是词库包（自定义 + 导入的 .scel），右边是包里的词。
/// 导入、删除、启用/停用都在这里做——不依赖微软输入法自己的设置页。
/// </summary>
public sealed class PhraseManagerForm : Form
{
    private readonly PhraseStore _store;
    private readonly ListView _packs;
    private readonly ListView _list;
    private readonly Label _status;
    private readonly TextBox _search;
    private readonly Button _toggle;
    private readonly Button _remove;

    public PhraseManagerForm(PhraseStore store)
    {
        _store = store;

        Text = "词库管理";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(940, 520);
        MinimumSize = new Size(760, 420);
        Font = new Font("Microsoft YaHei UI", 9f);

        // ---- 左：词库包 ----
        _packs = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false
        };
        _packs.Columns.Add("词库", 150);
        _packs.Columns.Add("词数", 50, HorizontalAlignment.Right);
        _packs.Columns.Add("状态", 46);
        _packs.SelectedIndexChanged += (_, _) => ReloadPhrases();

        var packButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 76,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(6, 4, 6, 4),
            WrapContents = true
        };
        packButtons.Controls.Add(MakeButton("导入词库…", 110, (_, _) => ImportPack()));
        _remove = MakeButton("删除", 64, (_, _) => RemovePack());
        _toggle = MakeButton("停用", 64, (_, _) => TogglePack());
        packButtons.Controls.Add(_remove);
        packButtons.Controls.Add(_toggle);

        var left = new Panel { Dock = DockStyle.Left, Width = 300 };
        left.Controls.Add(_packs);
        left.Controls.Add(packButtons);

        // ---- 右：词条 ----
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = true
        };
        _list.Columns.Add("词条", 210);
        _list.Columns.Add("编码", 170);
        _list.Columns.Add("简拼编码", 100);
        _list.Columns.Add("候选位", 60, HorizontalAlignment.Center);
        _list.Columns.Add("来源", 130);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(8, 6, 8, 0)
        };
        toolbar.Controls.Add(MakeButton("新增词条", 96, (_, _) => AddPhrase()));
        toolbar.Controls.Add(MakeButton("删除所选", 96, (_, _) => DeleteSelected()));
        toolbar.Controls.Add(MakeButton("刷新", 72, (_, _) => { ReloadPacks(); ReloadPhrases(); }));

        _search = new TextBox
        {
            Width = 170,
            Margin = new Padding(10, 2, 4, 0),
            PlaceholderText = "搜索词条或编码"
        };
        _search.TextChanged += (_, _) => ReloadPhrases();
        toolbar.Controls.Add(_search);

        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_list);
        right.Controls.Add(toolbar);

        _status = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
            ForeColor = Color.DimGray
        };

        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(_status);

        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) DeleteSelected();
        };

        ReloadPacks();
    }

    private static Button MakeButton(string text, int width, EventHandler onClick)
    {
        var b = new Button { Text = text, Width = width, Height = 28, FlatStyle = FlatStyle.System, Margin = new Padding(0, 0, 6, 6) };
        b.Click += onClick;
        return b;
    }

    private PackInfo? SelectedPack => _packs.SelectedItems.Count > 0
        ? _packs.SelectedItems[0].Tag as PackInfo
        : null;

    private void ReloadPacks()
    {
        var selectedId = SelectedPack?.Id;

        _packs.BeginUpdate();
        _packs.Items.Clear();

        // 「自定义」不是一个导入的包，是母库里自己加的词，永远排第一
        var custom = new PackInfo
        {
            Id = "custom",
            Name = "自定义",
            Kind = "custom",
            Words = _store.List().Count,
            Records = _store.Project().Count,
            Enabled = true,
            Priority = 0
        };
        var customItem = new ListViewItem(custom.Name) { Tag = custom };
        customItem.SubItems.Add(custom.Words.ToString());
        customItem.SubItems.Add("启用");
        customItem.ForeColor = Color.FromArgb(30, 60, 110);
        _packs.Items.Add(customItem);

        foreach (var p in _store.ListPacks())
        {
            var item = new ListViewItem(p.Name) { Tag = p };
            item.SubItems.Add(p.Words.ToString());
            item.SubItems.Add(p.Enabled ? "启用" : "停用");
            _packs.Items.Add(item);
        }
        _packs.EndUpdate();

        var target = _packs.Items.Cast<ListViewItem>()
            .FirstOrDefault(i => ((PackInfo)i.Tag!).Id == (selectedId ?? "custom"))
            ?? _packs.Items[0];
        target.Selected = true;

        ReloadPhrases();
    }

    private void ReloadPhrases()
    {
        var pack = SelectedPack;
        _list.BeginUpdate();
        _list.Items.Clear();

        if (pack is null || pack.Kind != "scel")
        {
            _search.Enabled = true;
            var phrases = _store.Search(_search.Text ?? string.Empty);
            foreach (var p in phrases)
            {
                var item = new ListViewItem(p.Text) { Tag = p };
                item.SubItems.Add(p.Code);
                item.SubItems.Add(p.Abbr.Length == 0 ? "（无）" : p.Abbr);
                item.SubItems.Add(p.Rank.ToString());
                item.SubItems.Add(DateTimeOffset.FromUnixTimeSeconds(p.CreatedAt).ToLocalTime().ToString("MM-dd HH:mm"));
                _list.Items.Add(item);
            }
            _status.Text = $"自定义词库：{phrases.Count} 个词（一个词一行，部署时展开成全拼 + 简拼两条）　·　{Paths.LexFile}";
            _remove.Enabled = false;
            _toggle.Enabled = false;
        }
        else
        {
            _search.Enabled = false;
            foreach (var e in _store.ListPackPhrases(pack.Id).OrderBy(x => x.Weight).Take(5000))
            {
                var item = new ListViewItem(e.Text);
                item.SubItems.Add(e.Code);
                item.SubItems.Add(e.Abbr.Length == 0 ? "（无）" : e.Abbr);
                item.SubItems.Add("1");
                item.SubItems.Add(pack.SourceFile);
                _list.Items.Add(item);
            }
            _status.Text = $"「{pack.Name}」：{pack.Words} 词 / {pack.Records} 条　·　来源 {pack.SourceFile}　·　" +
                           $"{(pack.Enabled ? "已启用" : "已停用")}　·　约 25 秒后生效";
            _remove.Enabled = true;
            _toggle.Enabled = true;
            _toggle.Text = pack.Enabled ? "停用" : "启用";
        }

        _list.EndUpdate();
    }

    private void ImportPack()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "导入词库",
            Filter = "搜狗细胞词库 (*.scel)|*.scel|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        ScelDictionary dict;
        try
        {
            dict = ScelFile.Parse(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "这个文件读不了：\n\n" + ex.Message, "导入失败",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var words = dict.Entries.Count;
        var estimate = Math.Min(words, 10000) * 2;

        var confirm = MessageBox.Show(this,
            $"「{dict.Name}」\n\n词条 {words} 个\n预计写入约 {estimate} 条（全拼 + 简拼）\n\n" +
            "导入后会立即合并进输入法，约 25 秒生效。继续吗？",
            "导入词库", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (confirm != DialogResult.OK) return;

        try
        {
            var result = _store.ImportScel(dlg.FileName, new ScelImportOptions { MaxWords = 10000 });
            var deploy = new ImeDeployer().Deploy(_store.Project());

            ReloadPacks();
            var msg = $"已导入「{result.Pack!.Name}」：{result.Pack.Words} 词 / {result.Pack.Records} 条";
            if (result.Skipped > 0)
                msg += "\n跳过：" + string.Join("，", result.SkippedBy.Select(kv => $"{kv.Key} {kv.Value}"));
            msg += deploy.Ok
                ? $"\n\n输入法现在共 {deploy.EntryCount} 条，约 25 秒后生效。"
                : "\n\n写入输入法失败：" + deploy.Message;

            MessageBox.Show(this, msg, "导入完成",
                MessageBoxButtons.OK, deploy.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导入出错了：\n\n" + ex.Message, "导入失败",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RemovePack()
    {
        var pack = SelectedPack;
        if (pack is null || pack.Kind != "scel") return;

        var confirm = MessageBox.Show(this,
            $"删除「{pack.Name}」？\n\n{pack.Words} 个词 / {pack.Records} 条将从输入法移除。\n" +
            "这个操作不能撤销，需要重新导入这个文件才能恢复。",
            "删除词库", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        if (confirm != DialogResult.OK) return;

        if (!_store.RemovePack(pack.Id))
        {
            MessageBox.Show(this, "删除失败：找不到这个词库。", "删除词库", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var deploy = new ImeDeployer().Deploy(_store.Project());
        ReloadPacks();
        MessageBox.Show(this,
            deploy.Ok ? $"已删除。输入法现在 {deploy.EntryCount} 条，约 25 秒后生效。" : "写入输入法失败：" + deploy.Message,
            "删除词库", MessageBoxButtons.OK, deploy.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
    }

    private void TogglePack()
    {
        var pack = SelectedPack;
        if (pack is null || pack.Kind != "scel") return;

        _store.SetPackEnabled(pack.Id, !pack.Enabled);
        var deploy = new ImeDeployer().Deploy(_store.Project());
        ReloadPacks();
        MessageBox.Show(this,
            deploy.Ok ? $"已{(pack.Enabled ? "停用" : "启用")}。输入法现在 {deploy.EntryCount} 条，约 25 秒后生效。" : "写入输入法失败：" + deploy.Message,
            "词库状态", MessageBoxButtons.OK, deploy.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
    }

    private void AddPhrase()
    {
        var pack = SelectedPack;
        if (pack is not null && pack.Kind == "scel")
        {
            MessageBox.Show(this, "导入的词库是只读的。要加词，请选中「自定义」词库。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var input = new TextInputDialog("新增词条", "词条内容：");
        if (input.ShowDialog(this) != DialogResult.OK) return;

        var text = input.Value.Trim();
        if (text.Length == 0) return;

        if (_store.FindByText(text) is not null)
        {
            MessageBox.Show(this, $"「{text}」已在词库中。词库一个词只有一行。", "已存在",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var encoded = new PinyinEncoder().Encode(text);
        if (encoded.CandidateCodes.Count == 0)
        {
            MessageBox.Show(this, "这个内容无法生成可用编码。", "无法加入",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var code = encoded.CandidateCodes[0];
        var phrase = _store.Add(text, code, 1, source: "manual");

        var result = new ImeDeployer().Deploy(_store.Project());
        ReloadPhrases();
        if (!result.Ok)
            MessageBox.Show(this, result.Message, "写入失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        else
            _status.Text = $"已加入「{text}」：全拼 {code}，简拼 {(phrase.Abbr.Length == 0 ? "（无）" : phrase.Abbr)}";
    }

    private void DeleteSelected()
    {
        var pack = SelectedPack;
        if (pack is not null && pack.Kind == "scel")
        {
            MessageBox.Show(this, "导入词库里的词不能单独删除。要用「删除」整包移除，或先停用。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_list.SelectedItems.Count == 0) return;
        var names = _list.SelectedItems.Cast<ListViewItem>()
            .Select(i => ((Phrase)i.Tag!).Text).Distinct().Take(5).ToList();
        var confirm = MessageBox.Show(this,
            $"确定删除这 {_list.SelectedItems.Count} 条？\n\n{string.Join("\n", names)}",
            "删除词条", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (confirm != DialogResult.OK) return;

        foreach (ListViewItem item in _list.SelectedItems)
        {
            if (item.Tag is Phrase phrase) _store.Remove(phrase.Id);
        }

        var result = new ImeDeployer().Deploy(_store.Project());
        ReloadPhrases();
        if (!result.Ok)
            MessageBox.Show(this, result.Message, "写入失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

/// <summary>单行输入对话框。</summary>
public sealed class TextInputDialog : Form
{
    private readonly TextBox _box;
    public string Value => _box.Text;

    public TextInputDialog(string title, string label)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(420, 130);
        Font = new Font("Microsoft YaHei UI", 9f);

        var lbl = new Label { Text = label, Dock = DockStyle.Top, Height = 24, Padding = new Padding(8, 6, 0, 0) };
        _box = new TextBox { Dock = DockStyle.Top, Margin = new Padding(8) };

        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Width = 84, Height = 28 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Width = 84, Height = 28 };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 40,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 6, 8, 0)
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        Controls.Add(buttons);
        Controls.Add(_box);
        Controls.Add(lbl);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
