# macOS 可行性结论（2026-12-01 检索）

目标曾经是：把 Windows 版的能力原样搬到 macOS 自带拼音上——导入搜狗词库、划词加词。

检索之后这个目标要改。**macOS 自带拼音撑不起「导入专业词库」这件事**，而且硬做会伤到用户的设备和 iCloud 账户。下面是证据和替代路线。

---

## 一、结论

| 想做的事 | 自带拼音能不能做 | 原因 |
|---|---|---|
| 导入上万条专业词库 | **不能** | 文本替换约 1 万条上限，超过会卡死系统，还会同步到 iPhone/iPad |
| 划词加几个词（人名、缩写） | 能，但规模要小 | 走系统文本替换，几千条以内 |
| 程序化批量写入 | **不可靠** | 写 plist / 数据库都会被系统覆盖或不同步 |
| 真正「改进输入体验」 | 要另做一个输入法 | 系统拼音不开放词库，只能走 InputMethodKit 自研或换 Rime |

---

## 二、证据

### 2.1 自带拼音的「用户词典」就是系统文本替换

Apple 官方文档：输入法菜单 →「编辑自定义短语」，填「输入码」与「短语」；数据会在同一 Apple 账户的设备间同步。
支持简体拼音、双拼、繁体拼音、注音、粤语拼音。
（Apple 支持文档 `cim165f83982`，2026-12-01 访问）

批量导入只有一个官方通道：在「系统设置 → 键盘 → 文本替换」里全选拖出 `.plist`，改完再拖回去。
格式是数组，每项 `{phrase, shortcut}`。

### 2.2 容量上限约 1 万条，超过会出事

多个独立来源交叉印证：

| 来源 | 数据 |
|---|---|
| Apple 社区实测（2019） | 1 万条正常；导入 2 万条，只剩最后 1 万条 |
| imewlconverter issue #141（2020） | 导入 4MB / 约 6 万词，系统卡死，用户最终重装系统；用户自己数「9999 是上限」 |
| macOSInputEnhancer（GitHub） | 作者实测 2 万条「电脑卡得完全不能用」，建议第一次只加 2000 条 |
| TidBITS（2026-05） | 1000 条导入就不稳定，100 条通常成功；作者最后放弃 |
| V2EX（2022） | 有人导入 4 万+ 后很卡，删除极难 |

**最严重的不是卡，是删不掉。** 文本替换走 iCloud 同步，灾难会扩散到 iPhone、iPad；
有用户描述删了一遍又被同步回来，只能重装系统。2026 年的实测还发现：
`defaults write` 写进去的值，一打开系统设置就被覆盖回去。

### 2.3 语义不对：文本替换是「宏展开」，不是候选词

定义 `lscs → 炉石传说`，打 `lscs` 会展开；打 `luscs` 不命中，也不会出现在拼音候选里参与排序。
它解决的是「输入码 → 一段固定文字」，不是「拼音 → 候选词」。

所以即使容量够，它也替代不了 Windows 版里 lex 文件的作用。

### 2.4 程序化写入没有稳定通道

| 方案 | 现状 |
|---|---|
| `defaults write NSUserDictionaryReplacementItems` | Sequoia / Tahoe 下会被系统设置界面覆盖，重启也不保留 |
| `~/Library/Dictionaries/CoreDataUbiquitySupport/.../UserDictionary.db` | 老版本路径，新系统已不存在 |
| `~/Library/KeyboardServices/TextReplacements.db` | 可读，适合导出；写入不同步，官方不建议改 |
| 拖 `.plist` 进设置窗口 | 唯一官方通道，需要人工操作，且大文件不稳定 |

`rodionovd/shortcuts` 这类 CLI 工具在 2020 年后基本失效。

### 2.5 自学习词库只能导出，没有写入案例

自带拼音的输入习惯存在 `~/Library/Dictionaries/DynamicPhraseLexicon_zh_Hans.db`（SQLite），
字段 `Surface` / `Reading` / `Syllables` / `Seed`，UTF-16LE。
社区有导出工具（`betasecond/macos-input-method-exporter`），把里面的词导成 Rime / 搜狗格式。
**没有找到任何成功写入的案例**，写入是否被接受、会不会被覆盖，都未经验证。

---

## 三、三条路线

### 路线 A：Rime / 鼠须管（推荐）

- 词典是明文 YAML，放 `~/Library/Rime/`，改完点「重新部署」生效。
- 搜狗 `.scel` 转 `dict.yaml` 有成熟工具（深蓝词库转换等）。
- 没有 1 万条这类上限，用户词典有独立的 `*.userdb`。
- 可以整套复用现有 Core：`ScelFile` 解析、`PinyinEncoder`、`PhraseStore` 投影与去重。
- 代价：用户要装鼠须管并切换输入法；不是「系统自带」。

同一个仓库可以同时产出 Windows 的 lex 和 macOS 的 Rime 词典，共用词库母库与同步。

### 路线 B：自带拼音 + 小规模文本替换

- 只做「划词加词」，上限设在 2000 条左右，明确提示不要再加专业词库。
- 导入通道只能是生成 `.plist` 让用户拖进去，程序不直接改系统文件。
- 适合人名、缩写、邮箱这类零散短语，不适合术语库。
- 风险仍在：iCloud 同步会把内容带到所有设备。

### 路线 C：自研 InputMethodKit 输入法

- macOS 输入法的唯一官方入口，vChewing、Gboard for macOS 都是这么做的。
- 完全掌控词库、候选、热键，能做出和 Windows 版一致的产品形态。
- 代价最大：要开 Sandbox、处理 `IMKInputController` 的 MainActor 约束、
  自己实现候选窗（社区普遍认为 `IMKCandidates` 不好用）、调试只能靠单测和日志。
- 适合长期目标，不适合先做验证。

---

## 四、建议顺序

1. 先用路线 A 验证「搜狗词库 → macOS 可用」这件事成立，复用现有解析与投影代码。
2. 划词加词同时做，但落到 Rime 的用户词典，而不是系统文本替换。
3. 如果确实要「系统自带输入法也能用」，再评估路线 B 的小规模版本。
4. 路线 C 只在明确要做独立产品时启动。

---

## 五、仍需在 mac 上实测的

这些检索回答不了，必须在真机上验证：

- Rime 从改文件到「重新部署」完成的耗时，以及是否需要手动点菜单。
- 大词库（2 万条以上）首次部署的编译时间与内存占用。
- Rime 用户词典与自造词在升级、同步时的行为。
- 自带拼音文本替换在 2000 条时的实际流畅度（如果走路线 B）。

---

## 来源

检索日期 2026-12-01。均为公开网页，按主题归类：

- Apple 支持：`support.apple.com/guide/chinese-input-method/cim165f83982/mac`、`support.apple.com/guide/mac-help/mchl2a7bd795/mac`
- 容量与风险：`github.com/studyzy/imewlconverter/issues/141`、`discussions.apple.com/thread/250386499`、`github.com/AielloChan/macOSInputEnhancer`、`tidbits.com/2026/05/04/macos-text-replacement-export-import-works-great-until-it-doesnt`、`v2ex.com/t/900263`
- 存储位置与写入：`apple.stackexchange.com/questions/316140`、`apple.stackexchange.com/questions/481528`、`apple.stackexchange.com/questions/124048`
- 自学习词库：`github.com/betasecond/macos-input-method-exporter`
- 输入法开发：`developer.apple.com/documentation/inputmethodkit`、`github.com/ShikiSuen/ShikiSuen`（2026 年 macOS 输入法开发规范）、`github.com/lennylxx/gboard`
