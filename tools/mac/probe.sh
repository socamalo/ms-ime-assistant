#!/bin/bash
# macOS 输入法词库只读探针
#
# 只做三件事：列出候选文件、记录大小与修改时间、导出文本替换内容。
# 不创建、不修改、不删除任何输入法文件。输出到 stdout，可重定向成报告。
#
#   bash tools/mac/probe.sh > mac-report.md
#
# 把报告带回 Windows 侧，据此决定 mac 版走哪条路。

set -u
export LC_ALL=en_US.UTF-8

say() { printf '%s\n' "$*"; }
h2()  { printf '\n## %s\n\n' "$*"; }
row() { printf '| %s | %s | %s | %s |\n' "$1" "$2" "$3" "$4"; }

mtime_of() { stat -f '%Sm' -t '%Y-%m-%d %H:%M:%S' "$1" 2>/dev/null; }
size_of()  { stat -f '%z' "$1" 2>/dev/null; }

say "# macOS 输入法探针报告"
say ""
say "- 生成时间：$(date '+%Y-%m-%d %H:%M:%S')"
say "- 系统版本：$(sw_vers -productVersion 2>/dev/null) ($(sw_vers -buildVersion 2>/dev/null))"
say "- 机型：$(sysctl -n hw.model 2>/dev/null)"
say "- 当前输入源："
defaults read com.apple.HIToolbox AppleEnabledInputSources 2>/dev/null \
  | grep -o '"Bundle ID" = "[^"]*"' | sed 's/^/  - /' | head -20

# ---------------------------------------------------------------- 已安装输入法
h2 "已安装输入法"
say "| 位置 | 名称 | 修改时间 |"
say "|---|---|---|"
for d in "$HOME/Library/Input Methods" "/Library/Input Methods"; do
  [ -d "$d" ] || continue
  while IFS= read -r app; do
    [ -n "$app" ] || continue
    printf '| %s | %s | %s |\n' "$d" "$(basename "$app")" "$(mtime_of "$app")"
  done < <(find "$d" -maxdepth 1 -name '*.app' 2>/dev/null)
done

# ---------------------------------------------------------------- 候选文件
h2 "候选词库文件"
say "大小单位 bytes。为空说明该位置没有文件。"
say ""
say "| 文件 | 大小 | 修改时间 |"
say "|---|---|---|"

CANDIDATES=(
  "$HOME/Library/Preferences/.GlobalPreferences.plist"
  "$HOME/Library/Preferences/com.apple.inputmethod.CoreChineseEngineFramework.plist"
  "$HOME/Library/Preferences/com.apple.inputmethod.CoreChineseEngine.preferences.plist"
  "$HOME/Library/Preferences/com.apple.InputMethodKit.UserDictionary.plist"
  "$HOME/Library/Preferences/com.apple.InputMethodKit.plist"
  "$HOME/Library/Preferences/com.apple.HIToolbox.plist"
  "$HOME/Library/Preferences/com.apple.ChineseTextConverter.plist"
  "$HOME/Library/Application Support/com.apple.inputmethod.CoreChineseEngine"
  "$HOME/Library/Caches/com.apple.inputmethod.CoreChineseEngine"
  "$HOME/Library/Application Support/InputMethodKit"
  "$HOME/Library/Caches/com.apple.InputMethodKit"
  "$HOME/Library/InputMethodData"
  "$HOME/Library/Dictionaries"
  "/Library/Input Methods"
)

for p in "${CANDIDATES[@]}"; do
  [ -e "$p" ] || continue
  if [ -d "$p" ]; then
    while IFS= read -r f; do
      [ -n "$f" ] || continue
      printf '| %s | %s | %s |\n' "${f/#$HOME/~}" "$(size_of "$f")" "$(mtime_of "$f")"
    done < <(find "$p" -maxdepth 2 -type f 2>/dev/null | head -40)
  else
    printf '| %s | %s | %s |\n' "${p/#$HOME/~}" "$(size_of "$p")" "$(mtime_of "$p")"
  fi
done

# ---------------------------------------------------------------- 偏好设置里跟输入法有关的键
h2 "Preferences 下与输入法相关的 plist"
say '```'
find "$HOME/Library/Preferences" -maxdepth 1 \( -iname '*inputmethod*' -o -iname '*ChineseEngine*' -o -iname '*HIToolbox*' \) 2>/dev/null | sed "s|$HOME|~|"
say '```'

# ---------------------------------------------------------------- Rime
h2 "Rime（鼠须管）"
RIME="$HOME/Library/Rime"
if [ -d "$RIME" ]; then
  say "用户目录：~/Library/Rime  （存在）"
  say ""
  say "| 文件 | 大小 | 修改时间 |"
  say "|---|---|---|"
  while IFS= read -r f; do
    [ -n "$f" ] || continue
    printf '| %s | %s | %s |\n' "$(basename "$f")" "$(size_of "$f")" "$(mtime_of "$f")"
  done < <(find "$RIME" -maxdepth 1 -type f 2>/dev/null | sort)
  say ""
  say "### 用户词典（*.userdb）"
  say '```'
  find "$RIME" -maxdepth 2 -name '*.userdb' -type d 2>/dev/null | sed "s|$HOME|~|"
  say '```'
  if [ -f "$RIME/installation.yaml" ]; then
    say ""
    say "### installation.yaml"
    say '```'
    cat "$RIME/installation.yaml"
    say '```'
  fi
else
  say "未安装鼠须管（~/Library/Rime 不存在）。"
fi

# ---------------------------------------------------------------- 文本替换
h2 "文本替换（Text Replacement）"
say "macOS 系统级「文本替换」，所有 App 共享。两条命令各导一次，便于对照。"
say ""
say "### defaults 视角"
say '```'
defaults read -g NSUserDictionaryReplacementItems 2>/dev/null | head -60 || say "(读不到)"
say '```'
say ""
say "### plist 文件大小"
say '```'
ls -l "$HOME/Library/Preferences/.GlobalPreferences.plist" 2>/dev/null | sed "s|$HOME|~|" || say "(不存在)"
say '```'

# ---------------------------------------------------------------- 进程
h2 "正在运行的输入法进程"
say '```'
ps aux | grep -iE 'Chinese|InputMethod|TextInput|IMK' | grep -v grep | awk '{print $11, $12}' | head -20
say '```'

h2 "下一步"
say "1. 在「系统设置 → 键盘 → 文本替换」里手工加一条测试项，再跑一次本脚本，看哪个文件的大小和修改时间变了。"
say "2. 在中文输入法下打一段话并选字，再跑一次，比较哪些文件变化。"
say "3. 报告里标出「加一条就变」的文件，那才是可写的目标。"
