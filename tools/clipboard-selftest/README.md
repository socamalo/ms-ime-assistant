# 剪贴板读取自检

`ClipboardText.Read` 是取词的核心路径：`Ctrl+Q` 能不能用，全看它读得对不对。
这个工具把「各种剪贴板内容」逐个造出来、读一遍、比对结果，覆盖到 22 项。

## 跑法

```powershell
$dn="$env:LOCALAPPDATA\Microsoft\dotnet"; $env:DOTNET_ROOT=$dn; $env:PATH="$dn;"+$env:PATH
& "$dn\dotnet.exe" run --project tools\clipboard-selftest\clipboard-selftest.csproj -c Release
```

## 注意

- **它会写剪贴板。** 产品代码（`MsImeDict.App`）只读剪贴板，这是唯一的例外，
  而且只在测试进程里。跑完会把测试前的文本写回去，图片/文件等其他格式恢复不了。
- 「记事本 Ctrl+C」那一项要抢前台焦点。拿不到焦点会跳过（显示 `~`），不算失败。
- 跑之前先关掉别的剪贴板工具，否则「被占用」那一项的结果会受它们影响。

## 覆盖范围

| 类别 | 用例 |
|---|---|
| 文本 | 英文、中文、中英混排、CRLF、LF、emoji（代理对）、首尾空格、2000 字、1 MB |
| 分配块 | 尾部多 64 / 4096 字节垃圾（`GlobalSize` 比字符串长的情况） |
| 空内容 | 空字符串、纯空白、剪贴板为空 |
| 格式 | 只有 `CF_TEXT`（老旧程序）、只有 `CF_DIB`、只有 `CF_HDROP` |
| 上限 | 9 MB 文本被拒绝 |
| 占用 | 另一个进程开着剪贴板 |
| 延迟渲染 | 所有者在别的进程登记 `WM_RENDERFORMAT`（已知读不到，要求快速失败） |
| 真实应用 | 记事本 `Ctrl+C`、复制文件、另一个进程 `Set-Clipboard` 后退出 |

## 已知限制

**延迟渲染（delayed rendering）读不到。** 所有者用 `SetClipboardData(fmt, NULL)`
登记、等 `WM_RENDERFORMAT` 再回填内容时，实测读到的句柄是 NULL
（所有者进程始终没收到渲染请求）。现在的行为是立刻返回「读剪贴板数据失败」，
不会挂住 —— 用户按一次 `Ctrl+C` 重新复制即可得到非延迟的数据。

## 读实现时别踩的坑

`GlobalSize` 返回的是**分配块大小**，不是字符串长度。按 `GlobalSize/2` 读会连
块尾的旧内存一起读进来（实测末尾多出 `eklmOPf…` 这类字符）。必须按字符串自己的
NUL 结尾截断，`ClipboardText.Read` 就是这么做的。
