using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

try
{
    return Run(args);
}
catch (Exception ex)
{
    WriteLineColor($"[ERROR] {ex.Message}", ConsoleColor.Red);
    return 1;
}

static int Run(string[] args)
{
    var opt = ParseArgs(args);
    if (opt.ShowHelp)
    {
        PrintHelp();
        return 0;
    }

    var (rootCode, rootOut, _) = RunCapture("git", ["rev-parse", "--show-toplevel"]);
    var repoRoot = rootOut.Trim();
    if (rootCode != 0 || string.IsNullOrWhiteSpace(repoRoot))
        throw new InvalidOperationException("当前目录不在 Git 仓库内。");

    // 1. 读取 patch（文件 / 标准输入 / 剪贴板）
    string raw = opt.FilePath switch
    {
        "-" => Console.In.ReadToEnd(),
        { Length: > 0 } p => File.ReadAllText(Path.GetFullPath(p), new UTF8Encoding(false)),
        _ => ReadClipboardText()
    };

    var patchText = ExtractPatch(raw);
    var tmpPatch = Path.Combine(Path.GetTempPath(), $"pship_{Guid.NewGuid():N}.patch");

    try
    {
        File.WriteAllText(tmpPatch, patchText, new UTF8Encoding(false));

        // 2. 解析涉及文件
        var (numCode, numOut, numErr) = RunCapture("git", ["-c", "core.quotepath=false", "apply", "--recount", "--numstat", tmpPatch], repoRoot);
        if (numCode != 0)
            throw new InvalidOperationException($"无法解析 patch：{numErr.Trim()}");

        var touchedFiles = numOut
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t', 3))
            .Where(parts => parts.Length == 3 && !string.IsNullOrWhiteSpace(parts[2]))
            .Select(parts => parts[2].Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (touchedFiles.Count == 0)
            throw new InvalidOperationException("patch 中未解析到任何目标文件。");

        WriteLineColor($"[Patch] 目标文件 ({touchedFiles.Count}):", ConsoleColor.Cyan);
        foreach (var line in numOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            WriteLineColor($"  {line}", ConsoleColor.DarkGray);

        // 3. 预检查（先严格 3 行上下文，失败降级到 -C1）
        List<string> applyFlags = ["--recount", "--ignore-whitespace", "--whitespace=nowarn"];
        var (chkCode, _, chkErr) = RunCapture("git", ["apply", "--check", .. applyFlags, tmpPatch], repoRoot);
        if (chkCode != 0)
        {
            WriteLineColor("[Warn] 标准上下文匹配失败，尝试放宽到 -C1 ...", ConsoleColor.Yellow);
            applyFlags = ["--recount", "--ignore-whitespace", "--whitespace=nowarn", "-C1"];
            (chkCode, _, chkErr) = RunCapture("git", ["apply", "--check", .. applyFlags, tmpPatch], repoRoot);
            if (chkCode != 0)
            {
                Console.Error.WriteLine(chkErr.Trim());
                throw new InvalidOperationException("预检查失败，未修改任何文件。");
            }
        }

        if (opt.DryRun)
        {
            WriteLineColor("[OK] Dry-run 通过，patch 可干净合入。", ConsoleColor.Green);
            return 0;
        }

        // 4. 如指定分支，或开启 --pr 且当前在 main/master，先切新分支再应用
        var (_, curBranchOut, _) = RunCapture("git", ["branch", "--show-current"], repoRoot);
        var curBranch = curBranchOut.Trim();
        string? targetBranch = opt.Branch;
        if (targetBranch is null && opt.CreatePr && curBranch is "" or "main" or "master")
            targetBranch = $"patch/{DateTime.Now:yyyyMMdd-HHmmss}";

        if (!string.IsNullOrWhiteSpace(targetBranch) && !targetBranch.Equals(curBranch, StringComparison.Ordinal))
        {
            var (swCode, _, _) = RunCapture("git", ["show-ref", "--verify", "--quiet", $"refs/heads/{targetBranch}"], repoRoot);
            var switchArgs = swCode == 0 ? new[] { "switch", targetBranch } : new[] { "switch", "-c", targetBranch };
            if (RunLive("git", switchArgs, repoRoot) != 0)
                throw new InvalidOperationException($"切换分支失败: {targetBranch}");
        }

        // 5. 应用 patch
        if (RunLive("git", ["apply", .. applyFlags, tmpPatch], repoRoot) != 0)
            throw new InvalidOperationException("git apply 执行失败。");
        WriteLineColor("[OK] 已应用 patch。", ConsoleColor.Green);

        // 6. 自动编译
        if (!opt.NoBuild)
        {
            var sln = Directory.GetFiles(repoRoot, "*.sln", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (sln is not null)
            {
                WriteLineColor($"\n[Build] dotnet build {Path.GetFileName(sln)} -c {opt.Config}", ConsoleColor.Cyan);
                var buildCode = RunLive("dotnet", ["build", sln, "-c", opt.Config], repoRoot);
                if (buildCode != 0)
                {
                    var restoreArgs = string.Join(" ", touchedFiles.Select(f => $"\"{f}\""));
                    WriteLineColor("\n[FAIL] 编译失败，未执行 commit/push。如需只撤回本次文件：", ConsoleColor.Red);
                    WriteLineColor($"  git restore -- {restoreArgs}", ConsoleColor.Yellow);
                    return buildCode;
                }
                WriteLineColor($"[OK] 编译通过 ({opt.Config})。", ConsoleColor.Green);
            }
            else
            {
                WriteLineColor("[Info] 根目录未找到 .sln，跳过编译。", ConsoleColor.Yellow);
            }
        }

        // 7. 仅提交本次 patch 涉及的文件（不会混入工作区其他改动）
        if (!opt.NoCommit)
        {
            var defaultMsg = touchedFiles.Count == 1
                ? $"chore: apply patch ({Path.GetFileName(touchedFiles[0])})"
                : $"chore: apply patch ({touchedFiles.Count} files)";

            var commitMsg = opt.Message;
            if (string.IsNullOrWhiteSpace(commitMsg))
            {
                if (!Console.IsInputRedirected)
                {
                    Console.Write($"\nCommit message (回车使用 \"{defaultMsg}\"): ");
                    var input = Console.ReadLine()?.Trim();
                    commitMsg = string.IsNullOrWhiteSpace(input) ? defaultMsg : input;
                }
                else
                {
                    commitMsg = defaultMsg;
                }
            }

            if (RunLive("git", ["add", "-A", "--", .. touchedFiles], repoRoot) != 0)
                throw new InvalidOperationException("git add 失败。");

            if (RunLive("git", ["commit", "-m", commitMsg, "--", .. touchedFiles], repoRoot) != 0)
                throw new InvalidOperationException("git commit 失败。");

            WriteLineColor($"[OK] 已提交: {commitMsg}", ConsoleColor.Green);
        }

        // 8. 推送并创建/更新 PR，召唤 GitHub Copilot AI 评论
        if (opt.CreatePr)
        {
            if (opt.NoCommit)
                WriteLineColor("[Warn] 已开启 --no-commit，仅推送已提交的内容并请求 PR 评审。", ConsoleColor.Yellow);

            WriteLineColor("\n[Push] git push -u origin HEAD", ConsoleColor.Cyan);
            if (RunLive("git", ["push", "-u", "origin", "HEAD"], repoRoot) != 0)
                throw new InvalidOperationException("git push 失败。");

            var (ghChk, _, _) = RunCapture("gh", ["--version"], repoRoot);
            if (ghChk != 0)
            {
                WriteLineColor("[Warn] 未检测到 GitHub CLI (gh)，已完成 push，请手动创建 PR。", ConsoleColor.Yellow);
                return 0;
            }

            var (viewCode, prOut, _) = RunCapture("gh", ["pr", "view", "--json", "url"], repoRoot);
            if (viewCode == 0)
            {
                WriteLineColor("[PR] 检测到已有 PR，追加 Copilot 评审 ...", ConsoleColor.Cyan);
                if (RunLive("gh", ["pr", "edit", "--add-reviewer", "@copilot"], repoRoot) != 0)
                    WriteLineColor("[Warn] 追加 @copilot 失败（请确认 gh 版本及仓库 Copilot Code Review 权限）。", ConsoleColor.Yellow);
                if (!string.IsNullOrWhiteSpace(prOut)) Console.WriteLine(prOut.Trim());
            }
            else
            {
                WriteLineColor("[PR] 创建 PR 并请求 Copilot Code Review ...", ConsoleColor.Cyan);
                if (RunLive("gh", ["pr", "create", "--fill", "--reviewer", "@copilot"], repoRoot) != 0)
                {
                    WriteLineColor("[Warn] 带 --reviewer @copilot 创建失败，尝试不指定 reviewer 创建 ...", ConsoleColor.Yellow);
                    RunLive("gh", ["pr", "create", "--fill"], repoRoot);
                }
            }
        }

        WriteLineColor("\n[DONE] 全部完成！", ConsoleColor.Green);
        return 0;
    }
    finally
    {
        try { if (File.Exists(tmpPatch)) File.Delete(tmpPatch); } catch { }
    }
}

static string ExtractPatch(string raw)
{
    if (string.IsNullOrWhiteSpace(raw))
        throw new InvalidOperationException("剪贴板或输入为空。");

    var lines = raw.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n')
        .Where(l => !l.StartsWith("```", StringComparison.Ordinal))
        .ToArray();

    int start = Array.FindIndex(lines, l =>
        l.StartsWith("diff --git ", StringComparison.Ordinal) ||
        l.StartsWith("--- a/", StringComparison.Ordinal) ||
        l.StartsWith("--- b/", StringComparison.Ordinal) ||
        l.StartsWith("--- ", StringComparison.Ordinal));

    if (start < 0)
        throw new InvalidOperationException("未识别到 unified diff（缺少 'diff --git' 或 '--- '）。");

    return string.Join('\n', lines[start..]).TrimEnd('\n') + "\n";
}

static string ReadClipboardText()
{
    if (!OperatingSystem.IsWindows())
        throw new PlatformNotSupportedException("非 Windows 环境请使用 -f <file> 或管道 - 传入 patch。");

    for (int i = 0; i < 4; i++)
    {
        if (Win32Clipboard.OpenClipboard(IntPtr.Zero))
        {
            try
            {
                var handle = Win32Clipboard.GetClipboardData(Win32Clipboard.CF_UNICODETEXT);
                if (handle == IntPtr.Zero) return "";
                var ptr = Win32Clipboard.GlobalLock(handle);
                if (ptr == IntPtr.Zero) return "";
                try { return Marshal.PtrToStringUni(ptr) ?? ""; }
                finally { Win32Clipboard.GlobalUnlock(handle); }
            }
            finally { Win32Clipboard.CloseClipboard(); }
        }
        Thread.Sleep(30);
    }
    throw new InvalidOperationException("无法打开系统剪贴板（可能正被其他程序占用）。");
}

static int RunLive(string exe, IEnumerable<string> arguments, string? workDir = null)
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workDir ?? Environment.CurrentDirectory,
        UseShellExecute = false
    };
    foreach (var a in arguments) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
    p.WaitForExit();
    return p.ExitCode;
}

static (int ExitCode, string StdOut, string StdErr) RunCapture(string exe, IEnumerable<string> arguments, string? workDir = null)
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workDir ?? Environment.CurrentDirectory,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };
    foreach (var a in arguments) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
    var outTask = p.StandardOutput.ReadToEndAsync();
    var errTask = p.StandardError.ReadToEndAsync();
    p.WaitForExit();
    return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
}

static void WriteLineColor(string text, ConsoleColor color)
{
    var old = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.WriteLine(text);
    Console.ForegroundColor = old;
}

static Options ParseArgs(string[] args)
{
    var o = new Options();
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "-h" or "--help": o.ShowHelp = true; break;
            case "-f" or "--file": o.FilePath = i + 1 < args.Length ? args[++i] : throw new ArgumentException("缺少 -f 参数"); break;
            case "-m" or "--message": o.Message = i + 1 < args.Length ? args[++i] : throw new ArgumentException("缺少 -m 参数"); break;
            case "-b" or "--branch": o.Branch = i + 1 < args.Length ? args[++i] : throw new ArgumentException("缺少 -b 参数"); break;
            case "-c" or "--config": o.Config = i + 1 < args.Length ? args[++i] : throw new ArgumentException("缺少 -c 参数"); break;
            case "--dry-run": o.DryRun = true; break;
            case "--no-build": o.NoBuild = true; break;
            case "--no-commit": o.NoCommit = true; break;
            case "--pr": o.CreatePr = true; break;
            default: throw new ArgumentException($"未知参数: {args[i]}（用 --help 查看用法）");
        }
    }
    return o;
}

static void PrintHelp()
{
    Console.WriteLine("""
        PatchShip (pship) - 读取 diff -> 应用 -> 编译 -> 精确提交 -> PR + Copilot Code Review

        用法:
          pship                         从剪贴板读取 patch，应用、编译 Debug 并提交（提示输入 message）
          pship -m "fix: ..."           指定 commit message 直接提交
          pship -m "fix: ..." --pr      若在 main/master 自动建 patch/* 分支，提交并推送 + 创建/更新 PR 请求 @copilot 评审
          pship -b fix/bbcode --pr      指定分支名
          pship -f fix.patch            从文件读取（传 - 则从 stdin 读取）
          pship --dry-run               仅检查能否干净合入，不改文件
          pship --no-build              跳过 dotnet build
          pship --no-commit             只应用和编译，不提交
          pship -c Release              编译 Release 配置
        """);
}

sealed class Options
{
    public string? FilePath;
    public string? Message;
    public string? Branch;
    public string Config = "Debug";
    public bool DryRun;
    public bool NoBuild;
    public bool NoCommit;
    public bool CreatePr;
    public bool ShowHelp;
}

static class Win32Clipboard
{
    public const uint CF_UNICODETEXT = 13;

    [DllImport("user32.dll", SetLastError = true)] public static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr GetClipboardData(uint uFormat);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalUnlock(IntPtr hMem);
}