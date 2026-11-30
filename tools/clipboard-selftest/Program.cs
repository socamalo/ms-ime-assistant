using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using MsImeDict.App;

namespace ClipboardTests;

/// <summary>
/// 剪贴板读取的完整测试矩阵。写剪贴板只发生在测试进程里，
/// 产品代码（ClipboardText）只读；结束时把测试前的文本写回。
/// </summary>
internal static class Program
{
    private const uint CF_TEXT = 1;
    private const uint CF_DIB = 8;
    private const uint CF_UNICODETEXT = 13;
    private const uint CF_HDROP = 15;
    private const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint fmt, IntPtr hMem);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint fmt);
    [DllImport("user32.dll")] private static extern int GetClipboardFormatName(uint fmt, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint fmt);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr h);

    private static int _fail;
    private static int _pass;
    private static string _savedText = "";

    private static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length > 0 && args[0] == "--hold")
        {
            // 占住剪贴板，供父进程验证「被占用」分支。
            // 必须带一个窗口句柄：OpenClipboard(NULL) 在同一窗口站里不挡别的进程。
            ApplicationConfiguration.Initialize();
            var holder = new Form { ShowInTaskbar = false, Opacity = 0, Size = new Size(1, 1), Location = new Point(-4000, -4000) };
            holder.Show();

            var deadline = Environment.TickCount64 + 4000;
            while (Environment.TickCount64 < deadline)
            {
                if (OpenClipboard(holder.Handle))
                {
                    Console.WriteLine("holding");
                    Console.Out.Flush();
                    System.Threading.Thread.Sleep(2500);
                    CloseClipboard();
                    return;
                }
                System.Threading.Thread.Sleep(20);
            }
            return;
        }

        if (args.Length > 0 && args[0] == "--delay-owner")
        {
            DelayOwnerMain(int.Parse(args[1]));
            return;
        }

        _savedText = ClipboardText.Read(out _) ?? "";
        Console.WriteLine($"测试前剪贴板文本长度 {_savedText.Length}（结束后按文本恢复）");
        Console.WriteLine();

        try
        {
            BasicFormats();
            EdgeCases();
            LockedByOtherProcess();
            DelayedRender();
            RealApps();
        }
        finally
        {
            Restore();
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} 项，失败 {_fail} 项");
    }

    private static void BasicFormats()
    {
        Test("普通英文", () => SetUnicode("hello world"), "hello world");
        Test("中文", () => SetUnicode("汉字输入助手"), "汉字输入助手");
        Test("中英混排 + CRLF", () => SetUnicode("第一行abc\r\n第二行"), "第一行abc\r\n第二行");
        Test("LF 换行", () => SetUnicode("a\nb"), "a\nb");
        Test("emoji（代理对）", () => SetUnicode("测试🙂完成"), "测试🙂完成");
        Test("首尾空格原样保留", () => SetUnicode("  中间有空格  "), "  中间有空格  ");
        Test("2000 字", () => SetUnicode(new string('字', 2000)), new string('字', 2000));
        Test("1 MB 文本", () => SetUnicode(new string('a', 1024 * 1024)), new string('a', 1024 * 1024));
    }

    private static void EdgeCases()
    {
        // GlobalSize 是分配块大小，可能比字符串长——必须按 NUL 截断
        Test("块尾多 64 字节垃圾", () => SetUnicode("padding test", 64, fill: 0x6B6B), "padding test");
        Test("块尾多 4096 字节垃圾", () => SetUnicode("tail garbage", 4096, fill: 0x4141), "tail garbage");

        Expect("空字符串", () => SetUnicode(""), null, "剪贴板里的文字是空的");
        Expect("只有空白字符", () => SetUnicode("   \r\n\t "), null, "剪贴板里的文字是空的");

        SetAnsi("ansi only");
        Console.WriteLine($"    └ CF_TEXT-only 时系统合成 CF_UNICODETEXT：{IsClipboardFormatAvailable(CF_UNICODETEXT)}");
        Test("只有 CF_TEXT（老旧程序）", () => SetAnsi("ansi only"), "ansi only");

        Expect("只有 CF_DIB 图片", SetDib, null, "剪贴板里不是文字（可能是图片或文件）");
        Expect("只有 CF_HDROP 文件", () => SetFileDrop(@"C:\Windows\notepad.exe"), null, "剪贴板里不是文字（可能是图片或文件）");
        Expect("9 MB 文本被拒", () => SetUnicode(new string('a', 9 * 1024 * 1024 / 2)), null, "剪贴板内容长度异常");
        Expect("剪贴板为空", () => { OpenClipboard(IntPtr.Zero); EmptyClipboard(); CloseClipboard(); },
            null, "剪贴板里不是文字（可能是图片或文件）");
    }

    private static void LockedByOtherProcess()
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--hold")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;

        var line = child.StandardOutput.ReadLine();
        if (line != "holding")
        {
            _fail++;
            Console.WriteLine("✗ 别的进程占着剪贴板  子进程没能占上");
            try { child.Kill(); } catch { }
            return;
        }

        var sw = Stopwatch.StartNew();
        var text = ClipboardText.Read(out var reason);
        sw.Stop();

        var ok = text is null && reason.Contains("占用");
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"{(ok ? "✓" : "✗")} 别的进程占着剪贴板  {sw.ElapsedMilliseconds} ms  reason=\"{reason}\"");

        try { child.Kill(); } catch { }
    }

    /// <summary>延迟渲染：已知不支持，要求「快速失败、给出原因」，绝不能挂住。</summary>
    private static void DelayedRender()
    {
        var text = RunWithDelayedOwner(300, out var elapsedMs, out var reason);
        var ok = text is null && elapsedMs < 2000;
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"{(ok ? "✓" : "✗")} 延迟渲染（不等待，直接给原因）  {elapsedMs} ms  len={text?.Length ?? -1}  reason=\"{reason}\"");
    }

    /// <summary>另一个进程登记延迟渲染并进入消息循环。</summary>
    private static void DelayOwnerMain(int delayMs)
    {
        ApplicationConfiguration.Initialize();
        var form = new Form
        {
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            Opacity = 0,
            Size = new Size(1, 1),
            Location = new Point(-4000, -4000)
        };
        form.Load += (_, _) =>
        {
            if (OpenClipboard(form.Handle))
            {
                try
                {
                    EmptyClipboard();
                    SetClipboardData(CF_UNICODETEXT, IntPtr.Zero);   // NULL = 延迟渲染
                }
                finally { CloseClipboard(); }
            }
            Console.WriteLine("ready");
            Console.Out.Flush();
            form.Hide();
        };
        Application.Run(form);
    }

    private static string? RunWithDelayedOwner(int delayMs, out long elapsedMs, out string reason)
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--delay-owner {delayMs}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;

        if (child.StandardOutput.ReadLine() != "ready")
        {
            elapsedMs = -1;
            reason = "所有者进程没起来";
            try { child.Kill(); } catch { }
            return null;
        }

        var sw = Stopwatch.StartNew();
        var text = ClipboardText.Read(out reason);
        sw.Stop();
        elapsedMs = sw.ElapsedMilliseconds;

        try { child.Kill(); } catch { }
        return text;
    }

    private static void RealApps()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true })!;
            p.WaitForInputIdle(5000);
            System.Threading.Thread.Sleep(900);

            if (!TryFocus(p.MainWindowHandle))
            {
                // 前台被别的窗口占着（用户正在操作），这一项跳过，不算失败
                Console.WriteLine("~ 记事本 Ctrl+C  跳过：拿不到前台焦点");
                try { p.CloseMainWindow(); } catch { }
                return;
            }

            SendKeys.SendWait("^a");
            SendKeys.SendWait("记事本里的一段中文 text");
            System.Threading.Thread.Sleep(200);
            SendKeys.SendWait("^a");
            SendKeys.SendWait("^c");
            System.Threading.Thread.Sleep(300);

            var text = ClipboardText.Read(out var reason);
            var ok = text == "记事本里的一段中文 text";
            if (ok) _pass++; else _fail++;
            Console.WriteLine($"{(ok ? "✓" : "✗")} 记事本 Ctrl+C  len={text?.Length ?? -1}  reason=\"{reason}\""
                + (ok ? "" : $"  actual=\"{text}\""));

            p.CloseMainWindow();
            p.WaitForExit(2000);
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine($"✗ 记事本测试异常：{ex.Message}");
        }

        RunPowerShell("Set-Clipboard -Path 'C:\\Windows\\notepad.exe'");
        Expect2("复制文件（资源管理器同款 CF_HDROP）", "不是文字");

        RunPowerShell("Set-Clipboard -Value 'external process text'");
        Test("别的进程写文本后退出", () => { }, "external process text");
    }

    private static bool TryFocus(IntPtr hwnd)
    {
        for (var i = 0; i < 10; i++)
        {
            if (GetForegroundWindow() == hwnd) return true;
            SetForegroundWindow(hwnd);
            System.Threading.Thread.Sleep(120);
        }
        return GetForegroundWindow() == hwnd;
    }

    private static void RunPowerShell(string command)
    {
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + command + "\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit(20000);
    }

    private static void Expect2(string name, string reasonKeyword)
    {
        var text = ClipboardText.Read(out var reason);
        var ok = text is null && reason.Contains(reasonKeyword);
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"{(ok ? "✓" : "✗")} {name}  len={text?.Length ?? -1}  reason=\"{reason}\"");
    }

    // ---------- 断言 ----------

    private static void Test(string name, Action setup, string? expected)
        => Expect(name, setup, expected, null);

    private static void Expect(string name, Action setup, string? expected, string? expectedReason)
    {
        string? text = null;
        var reason = "";
        long ms;

        try
        {
            setup();
            var sw = Stopwatch.StartNew();
            text = ClipboardText.Read(out reason);
            ms = sw.ElapsedMilliseconds;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"✗ {name}  异常：{ex.Message}");
            _fail++;
            return;
        }

        var ok = expected is null
            ? text is null && (expectedReason is null || reason == expectedReason)
            : text == expected;

        if (ok) _pass++; else _fail++;

        var shown = text is null ? "null" : (text.Length <= 20 ? text : text[..20] + "…");
        Console.WriteLine($"{(ok ? "✓" : "✗")} {name}  {ms} ms  len={text?.Length ?? -1}  reason=\"{reason}\""
            + (expected is not null && text != expected ? "  actual=" + shown : ""));
    }

    // ---------- 写剪贴板（测试专用） ----------

    private static void SetUnicode(string text, int extraBytes = 0, int fill = 0)
    {
        var chars = (text.Length + 1) * 2;
        var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(chars + extraBytes));
        var p = GlobalLock(h);
        if (extraBytes > 0)
        {
            var junk = new byte[chars + extraBytes];
            for (var i = 0; i < junk.Length; i += 2)
            {
                junk[i] = (byte)(fill & 0xFF);
                junk[i + 1] = (byte)((fill >> 8) & 0xFF);
            }
            Marshal.Copy(junk, 0, p, junk.Length);
        }
        Marshal.Copy(Encoding.Unicode.GetBytes(text + "\0"), 0, p, chars);
        GlobalUnlock(h);
        Put(CF_UNICODETEXT, h);
    }

    private static void SetAnsi(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text + "\0");
        var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
        Marshal.Copy(bytes, 0, GlobalLock(h), bytes.Length);
        GlobalUnlock(h);
        Put(CF_TEXT, h);
    }

    private static void SetDib()
    {
        var dib = new byte[44];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(1).CopyTo(dib, 4);
        BitConverter.GetBytes(1).CopyTo(dib, 8);
        BitConverter.GetBytes((short)1).CopyTo(dib, 14);
        BitConverter.GetBytes((short)24).CopyTo(dib, 16);
        var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)dib.Length);
        Marshal.Copy(dib, 0, GlobalLock(h), dib.Length);
        GlobalUnlock(h);
        Put(CF_DIB, h);
    }

    private static void SetFileDrop(string path)
    {
        var files = Encoding.Unicode.GetBytes(path + "\0\0");
        var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(20 + files.Length));
        var p = GlobalLock(h);
        var header = new byte[20];
        BitConverter.GetBytes(20).CopyTo(header, 0);
        BitConverter.GetBytes(1).CopyTo(header, 16);
        Marshal.Copy(header, 0, p, 20);
        Marshal.Copy(files, 0, p + 20, files.Length);
        GlobalUnlock(h);
        Put(CF_HDROP, h);
    }

    private static void Put(uint format, IntPtr h)
    {
        if (!OpenClipboard(IntPtr.Zero))
        {
            Console.WriteLine("!! OpenClipboard 失败，写不进测试数据");
            GlobalFree(h);
            return;
        }
        try
        {
            EmptyClipboard();
            if (SetClipboardData(format, h) == IntPtr.Zero)
            {
                Console.WriteLine("!! SetClipboardData 失败 " + Marshal.GetLastWin32Error());
                GlobalFree(h);
            }
        }
        finally { CloseClipboard(); }
    }

    private static void Restore()
    {
        if (_savedText.Length > 0) SetUnicode(_savedText);
        Console.WriteLine($"已把测试前的文本（{_savedText.Length} 字）写回剪贴板");
    }
}
