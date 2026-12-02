# KGrdzz 深度诊断脚本 v2 —— 由 诊断.bat 调用
#
# 与 v1 的区别：完全不依赖 KGrdzz.exe 能跑起来。
# 目标场景：双击没反应 / 主程序一启动就 0xc0000602 崩掉 / --diag 写不出任何日志。
# 这种时候唯一能拿到真相的地方是：退出码、hostfxr 的 COREHOST_TRACE、WER 报表、
# 文件完整性、以及系统策略拦截日志。
#
# 编码：本文件必须存为 UTF-8 with BOM，否则 Windows PowerShell 5.1 会按 GBK 读，中文全乱。

$ErrorActionPreference = 'Continue'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
try { Set-Location -LiteralPath $PSScriptRoot } catch { }

$root = $PSScriptRoot
if (-not $root) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
$exe  = Join-Path $root 'KGrdzz.exe'

$S = New-Object System.Text.StringBuilder
function W([string]$t) { [void]$S.AppendLine($t) }
function Sec([string]$t) { [void]$S.AppendLine(''); [void]$S.AppendLine('----- ' + $t + ' -----') }
function Say([string]$t, [string]$c) { if ($c) { Write-Host $t -ForegroundColor $c } else { Write-Host $t } }

try { Clear-Host } catch { }
Say '==========================================' 'Cyan'
Say '  KGrdzz 深度诊断 v2' 'Cyan'
Say '==========================================' 'Cyan'
Say ''
Say '正在收集信息，大约 20 秒，期间请不要关闭这个窗口…'
Say ''

W 'KGrdzz 深度诊断报告 v2'
W ('生成时间 : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
W ('目录     : ' + $root)

# ══ 1. 环境 ══════════════════════════════════════════════════════
Sec '1. 运行环境'
try {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
    W ('  系统     : ' + $os.Caption + '  ' + $os.Version + '  ' + $os.OSArchitecture)
} catch { W ('  系统     : 读取失败 ' + $_.Exception.Message) }
try {
    $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction Stop
    W ('  版本     : ' + $cv.DisplayVersion + ' build ' + $cv.CurrentBuildNumber + '.' + $cv.UBR + '   edition=' + $cv.EditionID)
} catch { }
W ('  PowerShell: ' + $PSVersionTable.PSVersion + '  (' + $PSVersionTable.CLRVersion + ')')
$admin = $false
try { $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) } catch { }
W ('  管理员   : ' + $admin)
try {
    $drv = (Get-Item -LiteralPath $root).PSDrive
    if ($drv) {
        if ($drv.Free -ge 0) { W ('  磁盘剩余 : ' + [math]::Round($drv.Free / 1GB, 1) + ' GB  (' + $drv.Root + ')') }
    }
} catch { }

# ══ 2. 关键文件完整性 ════════════════════════════════════════════
Sec '2. 关键文件（大小 + PE 头）'
$must = @(
    'KGrdzz.exe',
    'KGrdzz.dll',
    'KGrdzz.runtimeconfig.json',
    'KGrdzz.deps.json',
    'hostfxr.dll',
    'hostpolicy.dll',
    'coreclr.dll',
    'clrjit.dll',
    'System.Private.CoreLib.dll',
    'WebView2Loader.dll',
    'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.WinForms.dll',
    'integrity.json',
    'integrity.sig',
    'web\index.html',
    'data\buff_catalog.csv',
    'data\modes.json'
)
$bad = @()
foreach ($f in $must) {
    $p = Join-Path $root $f
    if (-not (Test-Path -LiteralPath $p)) {
        W ('  [缺失] ' + $f)
        $bad += $f
        continue
    }
    try {
        $i = Get-Item -LiteralPath $p
        $len = $i.Length
        $tag = ''
        if ($f -match '\.(dll|exe)$') {
            if ($len -lt 1024) { $tag = '  <== 文件被清空/截断' ; $bad += $f }
            elseif ($len -eq 0) { $tag = '  <== 0 字节' ; $bad += $f }
            else {
                try {
                    $b = [IO.File]::ReadAllBytes($p)
                    if (-not ($b.Length -ge 2 -and $b[0] -eq 0x4D -and $b[1] -eq 0x5A)) {
                        $tag = '  <== 不是有效的 PE 文件（被改写/劫持）'
                        $bad += $f
                    }
                } catch { $tag = '  <== 读不出来：' + $_.Exception.Message }
            }
        } else {
            if ($len -eq 0) { $tag = '  <== 0 字节' ; $bad += $f }
        }
        W ('  [OK]   ' + $f.PadRight(42) + ('{0,12}' -f $len) + $tag)
    } catch {
        W ('  [异常] ' + $f + '  ' + $_.Exception.Message)
        $bad += $f
    }
}
if ($bad.Count -gt 0) { W ('  汇总   : 有 ' + $bad.Count + ' 个文件不正常 -> ' + ($bad -join ', ')) }
else { W '  汇总   : 关键文件齐全且头部正常' }

# ══ 2.5 CET 兼容标记（.NET 9 在旧版 Win10 上启动即崩的头号原因）══
Sec '2.5 CET 兼容标记 / 系统 ntdll 版本'
$cetState = $null
try {
    $cetExe = Join-Path $root 'KGrdzz.exe'
    if (Test-Path -LiteralPath $cetExe) {
        $bb = [IO.File]::ReadAllBytes($cetExe)
        $oe = [BitConverter]::ToInt32($bb, 0x3C)
        $dc = [BitConverter]::ToUInt16($bb, $oe + 24 + 0x46)
        $cetState = (($dc -band 0x8000) -ne 0)
        W ('  KGrdzz.exe  DllCharacteristics = 0x' + $dc.ToString('X4') + '   CET_COMPAT = ' + $cetState)
        if ($cetState) {
            W '  [警告] exe 声明了 CET 兼容。旧版 Windows 10 的 ntdll 没修好 CET，进程会在 CLR'
            W '         初始化时直接 RaiseFailFastException（0xC0000602），托管代码一行都不执行 ——'
            W '         表现就是"双击没反应"，换 CLR 开关、关杀软全部无效。2.5.4 起的包这里必须是 False。'
        } else {
            W '  [OK] 未声明 CET 兼容，不会在旧版 Win10 上被影子栈打死。'
        }
    } else { W '  KGrdzz.exe 不存在，跳过。' }
} catch { W ('  读 exe 头失败：' + $_.Exception.Message) }

try {
    $ntdllPath = Join-Path $env:WINDIR 'System32\ntdll.dll'
    $ntv = (Get-Item -LiteralPath $ntdllPath).VersionInfo
    W ('  ntdll.dll   ' + $ntv.FileVersion + '   (产品 ' + $ntv.ProductVersion + ')')
    W '  判读：2022 年 6 月以前（低于 10.0.19041.1889）的 ntdll 没有 CET 修复；'
    W '        彻底干净要 KB5044273 / 10.0.19041.5007 以上。系统旧不一定非得升级，'
    W '        把 exe 的 CET 标记关掉就够。'
} catch { W ('  读 ntdll 版本失败：' + $_.Exception.Message) }


# ══ 3. 目录概况 ══════════════════════════════════════════════════
Sec '3. 目录概况'
try {
    $all = @(Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction Stop)
    $sum = 0
    foreach ($x in $all) { $sum += $x.Length }
    $dlls = @($all | Where-Object { $_.Extension -eq '.dll' })
    W ('  文件总数 : ' + $all.Count + '   dll 数 : ' + $dlls.Count + '   总字节 : ' + $sum + '  (' + [math]::Round($sum / 1MB, 1) + ' MB)')
    W '  对照基线 : 官方完整包 380+ 个文件 / 约 118 MB。数量明显偏少 = 被杀软删过。'
    $zero = @($all | Where-Object { $_.Length -eq 0 })
    if ($zero.Count -gt 0) {
        W ('  0 字节文件 : ' + $zero.Count)
        foreach ($z in $zero | Select-Object -First 20) { W ('    ' + $z.FullName.Substring($root.Length).TrimStart('\')) }
    }
} catch { W ('  枚举失败 : ' + $_.Exception.Message) }

$probe = Join-Path $root ('.write-probe-' + $PID)
try {
    Set-Content -LiteralPath $probe -Value '1' -Encoding ASCII -ErrorAction Stop
    Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
    W '  目录可写 : 是'
} catch { W ('  目录可写 : 否 —— ' + $_.Exception.Message) }

# ══ 4. 直接运行，拿退出码 ════════════════════════════════════════
Sec '4. 直接运行 KGrdzz.exe --diag（看退出码）'
$exitText = '(未运行)'
$timeout = $false
if (Test-Path -LiteralPath $exe) {
    try {
        $old = Join-Path $root 'logs\diag-report.txt'
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue }
        $p = Start-Process -FilePath $exe -ArgumentList '--diag' -PassThru -WindowStyle Hidden -ErrorAction Stop
        if (-not $p.WaitForExit(20000)) { $timeout = $true; try { $p.Kill() } catch { } }
        if ($timeout) { $exitText = '超时未退出（20 秒），已强杀' }
        else {
            $c = $p.ExitCode
            $hex = '0x' + ('{0:X8}' -f $c)
            $exitText = ($c.ToString()) + '  (' + $hex + ')'
            if ($hex -eq '0xC0000602') { $exitText += '  <== STATUS_FAIL_FAST_EXCEPTION：托管/宿主层未捕获异常，进程被强制终止' }
            elseif ($hex -eq '0xC0000005') { $exitText += '  <== 访问冲突' }
            elseif ($hex -eq '0xC0000135') { $exitText += '  <== 缺少依赖 DLL' }
            elseif ($hex -eq '0x80008096') { $exitText += '  <== 找不到 .NET 运行时' }
        }
    } catch { $exitText = '启动失败：' + $_.Exception.Message }
} else { $exitText = 'KGrdzz.exe 不存在' }
W ('  退出码   : ' + $exitText)

# ══ 5. COREHOST_TRACE：宿主层到底停在哪一步 ══════════════════════
Sec '5. COREHOST_TRACE（关键：能看出是不是宿主/文件层的崩溃）'
$trace = Join-Path $env:TEMP ('kgrdzz-corehost-' + $PID + '.txt')
if (Test-Path -LiteralPath $exe) {
    try {
        if (Test-Path -LiteralPath $trace) { Remove-Item -LiteralPath $trace -Force -ErrorAction SilentlyContinue }
        $env:COREHOST_TRACE = '1'
        $env:COREHOST_TRACE_VERBOSITY = '4'
        $env:COREHOST_TRACEFILE = $trace
        $p2 = Start-Process -FilePath $exe -ArgumentList '--diag' -PassThru -WindowStyle Hidden -ErrorAction Stop
        if (-not $p2.WaitForExit(20000)) { try { $p2.Kill() } catch { } }
        $env:COREHOST_TRACE = ''
        $env:COREHOST_TRACE_VERBOSITY = ''
        $env:COREHOST_TRACEFILE = ''
    } catch {
        W ('  运行失败 : ' + $_.Exception.Message)
    }
    Start-Sleep -Milliseconds 300
    if (Test-Path -LiteralPath $trace) {
        $tl = @(Get-Content -LiteralPath $trace -ErrorAction SilentlyContinue)
        W ('  trace 行数 : ' + $tl.Count + '   (' + $trace + ')')
        if ($tl.Count -eq 0) {
            W '  trace 是空的 => 进程连 hostfxr 都没进到就被干掉了（杀软拦截 / 进程被阻止）。'
        } else {
            W '  末尾 40 行：'
            $from = [Math]::Max(0, $tl.Count - 40)
            for ($i = $from; $i -lt $tl.Count; $i++) { $t = '' + $tl[$i]; if ($t.Length -gt 300) { $t = $t.Substring(0,300) + '…' }; W ('    ' + $t) }
        }
    } else {
        W '  没有生成 trace 文件 => 进程在 hostfxr 之前就死了（exe 本身被执行策略/杀软拦住）。'
    }
} else { W '  跳过（exe 不存在）' }

# ══ 5.5 CLR 降级重试：逐个关掉 CLR 特性，看哪个能让进程活下来 ═══
Sec '5.5 CLR 初始化降级重试（定位 0xC0000602 到底是哪个特性炸的）'
W '  依次用不同 CLR 兼容开关启动，记退出码。哪一组不崩，那一组就是解药。'
$knobs = @('DOTNET_EnableWriteXorExecute', 'DOTNET_TieredCompilation', 'DOTNET_ReadyToRun',
    'DOTNET_gcConcurrent', 'DOTNET_EnableAlternateStackCheck', 'DOTNET_EnableDiagnostics')
$combos = @(
    @{ n = '1 只关 W^X'; e = @('DOTNET_EnableWriteXorExecute=0') },
    @{ n = '2 关 W^X + 分层编译'; e = @('DOTNET_EnableWriteXorExecute=0', 'DOTNET_TieredCompilation=0') },
    @{ n = '3 再加关 R2R'; e = @('DOTNET_EnableWriteXorExecute=0', 'DOTNET_TieredCompilation=0', 'DOTNET_ReadyToRun=0') },
    @{ n = '4 全套降级'; e = @('DOTNET_EnableWriteXorExecute=0', 'DOTNET_TieredCompilation=0', 'DOTNET_ReadyToRun=0',
            'DOTNET_gcConcurrent=0', 'DOTNET_EnableAlternateStackCheck=0', 'DOTNET_EnableDiagnostics=0') }
)
$saved = @{}
foreach ($k in $knobs) { $saved[$k] = [Environment]::GetEnvironmentVariable($k, 'Process') }
$winner = $null
$allFailFast = $true
if (Test-Path -LiteralPath $exe) {
    foreach ($c in $combos) {
        foreach ($k in $knobs) { [Environment]::SetEnvironmentVariable($k, $null, 'Process') }
        foreach ($kv in $c.e) {
            $i = $kv.IndexOf('='); [Environment]::SetEnvironmentVariable($kv.Substring(0, $i), $kv.Substring($i + 1), 'Process')
        }
        $res = '(未运行)'; $ok = $false
        try {
            $pp = Start-Process -FilePath $exe -ArgumentList '--diag' -PassThru -WindowStyle Hidden -ErrorAction Stop
            if (-not $pp.WaitForExit(25000)) {
                try { $pp.Kill() } catch { }
                $res = '超时未退出（进程活着，多半已经起来了）'; $ok = $true
            } else {
                $cc = $pp.ExitCode
                $hh = '0x' + ('{0:X8}' -f $cc)
                $res = $cc.ToString() + ' (' + $hh + ')'
                if ($cc -eq 0) { $res += '  <== 通过'; $ok = $true }
                elseif ($hh -eq '0xC0000602') { $res += '  <== 仍然 fail-fast' }
                else { $ok = $true }
            }
        } catch { $res = '启动失败：' + $_.Exception.Message }
        if ($ok) {
            $allFailFast = $false
            if (-not $winner) { $winner = $c }
            W ('  [' + $c.n + '] ' + $res + '   ★ 这一组可行')
        } else {
            W ('  [' + $c.n + '] ' + $res)
        }
    }
    foreach ($k in $knobs) { [Environment]::SetEnvironmentVariable($k, $saved[$k], 'Process') }
} else { W '  跳过（exe 不存在）' }
if ($winner) {
    W ('  判读 : 「' + $winner.n + '」能让程序启动 => 就是 CLR 特性兼容问题，把这一组开关固化进启动器即可。')
} elseif (Test-Path -LiteralPath $exe) {
    W '  判读 : 四组全崩 => 与 CLR 特性无关，是外部拦截或 runtimeconfig 根本没被读到，看第 6/9/10 段。'
}

# ══ 5.6 stderr 捕获：CLR 的 Fatal error 原文 ════════════════════
Sec '5.6 stderr 捕获（CLR 崩前会往 stderr 打 Fatal error 原文）'
$so = Join-Path $env:TEMP ('kgrdzz-stdout-' + $PID + '.txt')
$se = Join-Path $env:TEMP ('kgrdzz-stderr-' + $PID + '.txt')
if (Test-Path -LiteralPath $exe) {
    foreach ($f in @($so, $se)) { if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue } }
    try {
        $line = '""' + $exe + '" --diag > "' + $so + '" 2> "' + $se + '""'
        $cp = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', $line -PassThru -WindowStyle Hidden -ErrorAction Stop
        if (-not $cp.WaitForExit(25000)) { try { $cp.Kill() } catch { } }
        Start-Sleep -Milliseconds 300
        $seLen = if (Test-Path -LiteralPath $se) { (Get-Item -LiteralPath $se).Length } else { -1 }
        $soLen = if (Test-Path -LiteralPath $so) { (Get-Item -LiteralPath $so).Length } else { -1 }
        W ('  stdout ' + $soLen + ' 字节   stderr ' + $seLen + ' 字节')
        if ($seLen -gt 0) {
            W '  stderr 内容（重点看 Fatal error / Unhandled exception）：'
            foreach ($l in @(Get-Content -LiteralPath $se -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -First 40)) {
                $t = '' + $l; if ($t.Length -gt 300) { $t = $t.Substring(0, 300) + '…' }; W ('    ' + $t)
            }
        } elseif ($seLen -eq 0) {
            W '  stderr 为空 => CLR 是 RaiseFailFastException 直接死的，没有走打印路径。'
            W '              （WIN10 的 fail-fast 一般不打印；这时只能靠 5.5 的重试矩阵来二分。）'
        }
    } catch { W ('  失败 : ' + $_.Exception.Message) }
} else { W '  跳过（exe 不存在）' }

# ══ 6. 程序自己的日志 ════════════════════════════════════════════
Sec '6.5 启动探针 %TEMP%\KGrdzz-boot.log（Main 之前崩溃的唯一线索）'
$probe = Join-Path $env:TEMP 'KGrdzz-boot.log'
if (Test-Path -LiteralPath $probe) {
    $pi = Get-Item -LiteralPath $probe
    W ('  存在 : ' + $pi.Length + ' 字节，最后写入 ' + $pi.LastWriteTime)
    $pl = @(Get-Content -LiteralPath $probe -Tail 40 -Encoding UTF8 -ErrorAction SilentlyContinue)
    if ($pl.Count -gt 0) {
        W '  末尾 40 行：'
        foreach ($l in $pl) { $t = '' + $l; if ($t.Length -gt 400) { $t = $t.Substring(0,400) + '…' }; W ('    ' + $t) }
    }
    $all = ($pl -join "`n")
    if ($all -match 'Main 已进入') {
        W '  判读 : Main 已经进去了 —— 崩溃点在 Main 之后（WebView2 / 页面 / 内存读写）。'
    } elseif ($all -match '模块初始化器已执行') {
        W '  判读 : 探针到了、Main 没到 => 崩在 Host 的类型初始化（静态构造器）或 Main 的参数处理。'
    } else {
        W '  判读 : 文件在但内容不全，按「末尾 40 行」自己看。'
    }
    if ($all -match '未捕获的托管异常') {
        W '  判读 : 抓到了托管异常原文，见上方「!!! 未捕获的托管异常」那一段，直接照着改。'
    }
} else {
    W '  不存在 => KGrdzz 的托管代码一次都没开始执行。'
    W '           要么 exe 根本没被启动（双击被拦截 / 路径不存在），要么 CLR 加载阶段就死了。'
    W '           此时只有第 5 段的 COREHOST_TRACE 能说话：trace 也是空的就说明 exe 被外部拦住。'
}
# ══ 6.6 调试事件捕获：CLR 的断言原文 ════════════════════════════
# CoreCLR 在 coreclr_initialize 里 fail-fast 之前，会把断言原文通过
# OutputDebugString 打给「调试器」。没有调试器就一个字都留不下（stderr 是空的，
# WER 里也只有模块名）。这里用 CreateProcess(DEBUG_ONLY_THIS_PROCESS) + 调试事件
# 循环把它截下来 —— 这是唯一能拿到 *到底哪个断言* 炸了的办法。
Sec '6.6 调试事件捕获（CLR 的断言原文 / 首次异常码）'
if (-not (Test-Path -LiteralPath $exe)) {
    W '  跳过（exe 不存在）'
} else {
    $dbgSrc = @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class KGrdzzDbg
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
        public int dwX; public int dwY; public int dwXSize; public int dwYSize;
        public int dwXCountChars; public int dwYCountChars; public int dwFillAttribute;
        public int dwFlags; public short wShowWindow; public short cbReserved2;
        public IntPtr lpReserved2; public IntPtr hStdInput; public IntPtr hStdOutput; public IntPtr hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess; public IntPtr hThread; public int dwProcessId; public int dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WaitForDebugEvent(IntPtr e, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ContinueDebugEvent(uint pid, uint tid, uint status);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DebugSetProcessKillOnExit(bool kill);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(IntPtr hp, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);

    const uint DEBUG_ONLY_THIS_PROCESS = 0x2;
    const uint CREATE_NO_WINDOW = 0x08000000;
    const uint DBG_CONTINUE = 0x00010002;
    const uint DBG_EXCEPTION_NOT_HANDLED = 0x80010001;

    public static string Capture(string exePath, string args, int timeoutMs)
    {
        var lines = new List<string>();
        var si = new STARTUPINFO();
        si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
        si.dwFlags = 1;            // STARTF_USESHOWWINDOW
        si.wShowWindow = 0;        // SW_HIDE
        PROCESS_INFORMATION pi;
        string cmd = "\"" + exePath + "\" " + args;
        if (!CreateProcessW(exePath, cmd, IntPtr.Zero, IntPtr.Zero, false,
                DEBUG_ONLY_THIS_PROCESS | CREATE_NO_WINDOW, IntPtr.Zero, null, ref si, out pi))
            return "CreateProcess 失败：" + Marshal.GetLastWin32Error();
        try { DebugSetProcessKillOnExit(false); } catch { }

        IntPtr ev = Marshal.AllocHGlobal(512);
        var sw = DateTime.UtcNow;
        int lastExit = -1;
        bool done = false;
        try
        {
            while (!done)
            {
                if ((DateTime.UtcNow - sw).TotalMilliseconds > timeoutMs) { lines.Add("[超时 " + timeoutMs + "ms，强制结束]"); break; }
                if (!WaitForDebugEvent(ev, 200)) continue;
                int code = Marshal.ReadInt32(ev, 0);
                int pid = Marshal.ReadInt32(ev, 4);
                int tid = Marshal.ReadInt32(ev, 8);
                uint cont = DBG_CONTINUE;
                switch (code)
                {
                    case 1: // EXCEPTION_DEBUG_EVENT
                        {
                            int exc = Marshal.ReadInt32(ev, 16);
                            int first = Marshal.ReadInt32(ev, 16 + 152);
                            IntPtr addr = Marshal.ReadIntPtr(ev, 32);
                            string tag = (exc == unchecked((int)0x80000003)) ? "[断点]" : "";
                            lines.Add("EXCEPTION " + tag + " 0x" + ((uint)exc).ToString("X8")
                                + "  addr=0x" + ((ulong)addr.ToInt64()).ToString("X") + (first != 0 ? "  first-chance" : "  second-chance"));
                            cont = DBG_EXCEPTION_NOT_HANDLED;
                            if (exc == unchecked((int)0x80000003)) cont = DBG_CONTINUE;
                            if (exc == unchecked((int)0xC0000602)) { }   // 拦不住，让它继续死
                            break;
                        }
                    case 8: // OUTPUT_DEBUG_STRING_EVENT
                        {
                            IntPtr p = Marshal.ReadIntPtr(ev, 16);
                            short uni = Marshal.ReadInt16(ev, 24);
                            int len = (int)(ushort)Marshal.ReadInt16(ev, 26);
                            int bytes = (uni != 0) ? len * 2 : len;
                            if (bytes > 0 && bytes < 8192)
                            {
                                var buf = new byte[bytes];
                                IntPtr got;
                                if (ReadProcessMemory(pi.hProcess, p, buf, (IntPtr)bytes, out got) && got.ToInt64() > 0)
                                {
                                    string s = (uni != 0) ? Encoding.Unicode.GetString(buf, 0, (int)got.ToInt64())
                                                          : Encoding.Default.GetString(buf, 0, (int)got.ToInt64());
                                    foreach (var ln in s.Replace("\r", "").Split('\n'))
                                        if (ln.Trim().Length > 0) lines.Add("DBG: " + ln.Trim());
                                }
                            }
                            break;
                        }
                    case 5: // EXIT_PROCESS_DEBUG_EVENT
                        lastExit = Marshal.ReadInt32(ev, 16);
                        done = true;
                        break;
                }
                if (!ContinueDebugEvent((uint)pid, (uint)tid, cont)) break;
                if (done) break;
            }
        }
        finally
        {
            if (!done) { try { TerminateProcess(pi.hProcess, 0xFFFFFFFF); } catch { } }
            Marshal.FreeHGlobal(ev);
            try { CloseHandle(pi.hThread); } catch { }
            try { CloseHandle(pi.hProcess); } catch { }
        }
        if (lastExit >= 0) lines.Add("EXIT_CODE " + lastExit + " (0x" + ((uint)lastExit).ToString("X8") + ")");
        return string.Join("\n", lines.ToArray());
    }
}
'@
    $captured = $null
    try {
        if (-not ('KGrdzzDbg' -as [type])) { Add-Type -TypeDefinition $dbgSrc -Language CSharp -ErrorAction Stop }
        $captured = [KGrdzzDbg]::Capture($exe, '--diag', 15000)
    } catch {
        W ('  Add-Type/捕获失败 : ' + $_.Exception.Message)
    }
    if ($captured) {
        $cl = @($captured -split "`n" | Where-Object { $_.Trim().Length -gt 0 })
        if ($cl.Count -eq 0) {
            W '  没有捕获到任何调试事件（连 OutputDebugString 都没有）。'
        } else {
            W ('  捕获 ' + $cl.Count + ' 行：')
            foreach ($l in ($cl | Select-Object -First 60)) {
                $t = '' + $l; if ($t.Length -gt 400) { $t = $t.Substring(0, 400) + '…' }; W ('    ' + $t)
            }
            $allCap = ($cl -join "`n")
            if ($allCap -match 'Assert failure|Assertion|assert') {
                W '  ★ 抓到了 CLR 的断言原文（上面 DBG: 那几行）—— 这一行就是根因，直接发给作者。'
            }
            if ($allCap -match '0xC0000602') {
                W '  判读 : 调试器视角下仍然是 0xC0000602，且断言原文在上方。'
            }
        }
    }
}

Sec '6. 程序日志 logs\KGrdzz.log'
$log = Join-Path $root 'logs\KGrdzz.log'
if (Test-Path -LiteralPath $log) {
    $li = Get-Item -LiteralPath $log
    W ('  存在 : ' + $li.Length + ' 字节，最后写入 ' + $li.LastWriteTime)
    $lines = @(Get-Content -LiteralPath $log -Tail 40 -Encoding UTF8 -ErrorAction SilentlyContinue)
    if ($lines.Count -gt 0) { W '  末尾 40 行：'; foreach ($l in $lines) { $t = '' + $l; if ($t.Length -gt 400) { $t = $t.Substring(0,400) + '…' }; W ('    ' + $t) } }
} else {
    W '  不存在 => 程序在 Main 之前/Diag.Init 之前就退出了。这条最重要。'
}
$tlogDir = Join-Path $env:TEMP 'KGrdzz-logs'
if (Test-Path -LiteralPath $tlogDir) {
    W ('  临时回退目录存在 : ' + $tlogDir)
    Get-ChildItem -LiteralPath $tlogDir -File -ErrorAction SilentlyContinue | ForEach-Object {
        W ('    ' + $_.Name + '  ' + $_.Length + ' 字节  ' + $_.LastWriteTime)
    }
}

# ══ 7. WER 崩溃报表（能拿到崩溃时加载了哪些模块）════════════════
Sec '7. WER 崩溃报表'
$werDirs = @(
    'C:\ProgramData\Microsoft\Windows\WER\ReportArchive',
    'C:\ProgramData\Microsoft\Windows\WER\ReportQueue',
    (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\WER\ReportArchive'),
    (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\WER\ReportQueue')
)
$werHit = $null
foreach ($wd in $werDirs) {
    if (-not (Test-Path -LiteralPath $wd)) { continue }
    try {
        $c = Get-ChildItem -LiteralPath $wd -Directory -Filter 'AppCrash_KGrdzz*' -ErrorAction SilentlyContinue |
             Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($c) { if (-not $werHit -or $c.LastWriteTime -gt $werHit.LastWriteTime) { $werHit = $c } }
    } catch { }
}
if ($werHit) {
    W ('  最新 : ' + $werHit.FullName)
    $wer = Join-Path $werHit.FullName 'Report.wer'
    if (Test-Path -LiteralPath $wer) {
        $raw = @(Get-Content -LiteralPath $wer -Encoding Unicode -ErrorAction SilentlyContinue)
        W '  签名：'
        foreach ($l in $raw) {
            if ($l -match '^Sig\[(\d+)\]\.(Name|Value)=(.*)$') { W ('    SQ' + $matches[1] + ' ' + $matches[2] + ' = ' + $matches[3]) }
        }
        W '  加载的非系统模块（重点看有没有杀软/注入的 dll，以及 coreclr 在不在）：'
        $shown = 0
        foreach ($l in $raw) {
            if ($l -match '^LoadedModule\[\d+\]=(.+)$') {
                $m = $matches[1]
                $isCore = $m -match '(coreclr|hostfxr|hostpolicy|clrjit|System\.Private\.CoreLib|KGrdzz)'
                $isSys  = $m -match '^[A-Za-z]:\\Windows\\'
                if ($isCore -or (-not $isSys)) {
                    W ('    ' + $m)
                    $shown++
                    if ($shown -ge 60) { W '    …（截断）'; break }
                }
            }
        }
        if ($shown -eq 0) { W '    (报表里没有 LoadedModule 段)' }
    } else { W '  没有 Report.wer' }
} else { W '  没找到 AppCrash_KGrdzz 的报表目录（可能被清理）' }

# ══ 8. 系统事件日志 ══════════════════════════════════════════════
Sec '8. 系统事件日志（KGrdzz 相关，近 7 天）'
try {
    $ev = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddDays(-7) } -ErrorAction Stop |
          Where-Object { ('' + $_.Message) -match 'KGrdzz' -or ('' + $_.ProviderName) -match '^\.NET Runtime$' } |
          Select-Object -First 12
    if ($ev) {
        foreach ($e in $ev) {
            $msg = ('' + $e.Message) -replace "`r`n", ' | '
            if ($msg.Length -gt 500) { $msg = $msg.Substring(0, 500) }
            W ('  [' + $e.TimeCreated + '] ' + $e.ProviderName + ' :: ' + $msg)
        }
    } else { W '  近 7 天没有记录' }
} catch {
    W ('  Get-WinEvent 读不到 : ' + $_.Exception.Message)
    try {
        $raw = & wevtutil qe Application "/q:*[System[Provider[@Name='Application Error' or @Name='.NET Runtime' or @Name='Windows Error Reporting']]]" /c:30 /rd:true /f:text 2>$null
        $hit = @($raw | Select-String -Pattern 'KGrdzz' -SimpleMatch)
        if ($hit.Count -gt 0) { foreach ($h in $hit) { W ('  ' + ('' + $h.Line).Trim()) } }
        else { W '  wevtutil 也没找到' }
    } catch { W '  wevtutil 不可用' }
}

# ══ 9. 策略拦截（AppLocker / CodeIntegrity / SmartScreen）════════
Sec '9. 应用控制策略拦截（这类拦截不弹窗、不报毒，进程直接死）'
$policyLogs = @(
    @{ Log = 'Microsoft-Windows-AppLocker/EXE and DLL'; Id = @(8004, 8003); Name = 'AppLocker' },
    @{ Log = 'Microsoft-Windows-AppLocker/MSI and Script'; Id = @(8004, 8003); Name = 'AppLocker(脚本)' },
    @{ Log = 'Microsoft-Windows-CodeIntegrity/Operational'; Id = @(3033, 3077, 3076, 3004); Name = 'CodeIntegrity/WDAC' },
    @{ Log = 'Microsoft-Windows-SmartScreen/Debug'; Id = @(); Name = 'SmartScreen' }
)
$anyPolicy = $false
foreach ($pl in $policyLogs) {
    try {
        $q = @{ LogName = $pl.Log; StartTime = (Get-Date).AddDays(-7); MaxEvents = 20 }
        $events = @(Get-WinEvent -FilterHashtable $q -ErrorAction Stop)
        $events = @($events | Where-Object { $pl.Id.Count -eq 0 -or ($pl.Id -contains $_.Id) })
        $events = @($events | Where-Object { ('' + $_.Message) -match 'KGrdzz' })
        if ($events.Count -gt 0) {
            $anyPolicy = $true
            W ('  [' + $pl.Name + '] 命中 ' + $events.Count + ' 条：')
            foreach ($e in $events | Select-Object -First 5) {
                $m = ('' + $e.Message) -replace "`r`n", ' | '
                if ($m.Length -gt 300) { $m = $m.Substring(0, 300) }
                W ('    [' + $e.TimeCreated + '] id=' + $e.Id + ' ' + $m)
            }
        }
    } catch { }
}
if (-not $anyPolicy) { W '  没有 AppLocker / WDAC / SmartScreen 拦截记录' }
try {
    $srp = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Safer\CodeIdentifiers' -ErrorAction Stop
    W ('  SRP 策略 : DefaultLevel=' + $srp.DefaultLevel + '  TransparentEnabled=' + $srp.TransparentEnabled)
} catch { }
try {
    $ci = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' -ErrorAction Stop
    W ('  WDAC     : ' + (($ci.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' } | ForEach-Object { $_.Name + '=' + $_.Value }) -join '  '))
} catch { }

# ══ 9.5 进程缓解策略（ACG / CIG / CFG 会把未签名的托管程序打死）══
Sec '9.5 漏洞利用保护 / 进程缓解策略'
$mit = $false
try {
    $sys = Get-ProcessMitigation -System -ErrorAction Stop
    $mit = $true
    $flat = @()
    foreach ($p in $sys.PSObject.Properties) {
        if ($p.Value -is [PSCustomObject]) {
            foreach ($q in $p.Value.PSObject.Properties) {
                if ($q.Value -ne 'NOTSET' -and $q.Value -ne 'OFF' -and $q.Value -ne $false) {
                    $flat += ($p.Name + '.' + $q.Name + '=' + $q.Value)
                }
            }
        }
    }
    if ($flat.Count -gt 0) {
        W '  系统级已启用的缓解项：'
        foreach ($f in $flat) { W ('    ' + $f) }
    } else { W '  系统级缓解项：全部未设置' }
} catch {
    W ('  Get-ProcessMitigation -System 不可用：' + $_.Exception.Message)
}
try {
    $pm = Get-ProcessMitigation -Name 'KGrdzz.exe' -ErrorAction Stop
    W ('  KGrdzz.exe 专属策略：' + ($pm.PSObject.Properties.Name -join ', '))
} catch { W '  KGrdzz.exe 没有专属缓解策略' }
$acg = $false
foreach ($n in @('EXPLOIT_GUARD','ExploitGuard','IFEO')) { }
try {
    $eg = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\ASR\Rules' -ErrorAction Stop
    $on = @($eg.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' -and $_.Value -eq 1 })
    W ('  Defender ASR 已启用规则数：' + $on.Count)
    foreach ($r in $on) { W ('    ' + $r.Name) }
} catch { }
try {
    $g = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\KGrdzz.exe'
    if (Test-Path $g) {
        $v = Get-ItemProperty $g
        W ('  IFEO 劫持项存在！ ' + (($v.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' } | ForEach-Object { $_.Name + '=' + $_.Value }) -join '  '))
    } else { W '  IFEO：没有针对 KGrdzz.exe 的劫持项' }
} catch { }

# ══ 10. 安全软件 ═════════════════════════════════════════════════
Sec '10. 安全软件'
try {
    $av = @(Get-CimInstance -Namespace 'root\SecurityCenter2' -ClassName AntiVirusProduct -ErrorAction Stop)
    if ($av.Count -gt 0) {
        foreach ($a in $av) {
            $state = $a.productState
            W ('  ' + $a.displayName + '   state=' + $state + '   path=' + $a.pathToSignedProductExe)
        }
    } else { W '  SecurityCenter2 里没有注册杀软（可能是精简系统）' }
} catch { W ('  读不到 SecurityCenter2 : ' + $_.Exception.Message) }
$names = '360|huorong|hips|qqpcmgr|kingsoft|kxe|avast|avp|kav|kaspersky|mcafee|symantec|norton|eset|ekrn|bitdefender|vsserv|trend|tmccsf|comodo|cis|sophos|drweb|rising|baidusd|txhy|qqsafe'
$proc = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -match $names })
if ($proc.Count -gt 0) {
    W ('  在跑的安全软件进程 : ' + (($proc | ForEach-Object { $_.Name } | Sort-Object -Unique) -join ', '))
} else { W '  没有发现常见第三方安全软件进程' }
try {
    $mp = Get-MpComputerStatus -ErrorAction Stop
    W ('  Defender : AntivirusEnabled=' + $mp.AntivirusEnabled + '  RealTimeProtection=' + $mp.RealTimeProtectionEnabled + '  Tamper=' + $mp.IsTamperProtected)
} catch { W '  Microsoft Defender 模块不可用（多半已被第三方杀软接管/系统精简）' }
foreach ($hr in @('C:\Program Files\Huorong\Sysdiag', 'C:\ProgramData\Huorong\Sysdiag')) {
    if (Test-Path -LiteralPath $hr) {
        W ('  火绒目录 : ' + $hr)
        try {
            $recent = @(Get-ChildItem -LiteralPath $hr -Recurse -File -ErrorAction SilentlyContinue |
                        Where-Object { $_.LastWriteTime -gt (Get-Date).AddDays(-3) } |
                        Sort-Object LastWriteTime -Descending | Select-Object -First 12)
            if ($recent.Count -gt 0) {
                W '    近 3 天有改动的文件（隔离区/日志都在里面）：'
                foreach ($rf in $recent) { W ('      ' + $rf.LastWriteTime + '  ' + $rf.Length + '  ' + $rf.FullName.Substring($hr.Length)) }
            }
        } catch { }
    }
}

# ══ 11. 签名与下载标记 ═══════════════════════════════════════════
Sec '11. 数字签名与下载标记'
if (Test-Path -LiteralPath $exe) {
    try {
        $sig = Get-AuthenticodeSignature -LiteralPath $exe -ErrorAction Stop
        $sm = '' + $sig.StatusMessage; if ($sm.Length -gt 160) { $sm = $sm.Substring(0,160) + '…' }; W ('  Authenticode : ' + $sig.Status + '   ' + $sm)
        if ($sig.SignerCertificate) { W ('  签名者       : ' + $sig.SignerCertificate.Subject) }
    } catch { W ('  签名读取失败 : ' + $_.Exception.Message) }
    try {
        $z = Get-Item -LiteralPath $exe -Stream Zone.Identifier -ErrorAction Stop
        $zid = Get-Content -LiteralPath $exe -Stream Zone.Identifier -ErrorAction Stop
        W ('  MOTW         : 存在  ' + (($zid -join ' ') -replace "`r`n", ' '))
    } catch { W '  MOTW         : 无' }
}

# ══ 12. 结论 ════════════════════════════════════════════════════
Sec '12. 判断'
if (-not (Test-Path -LiteralPath $log)) {
    W '  logs\KGrdzz.log 不存在 => 程序没有被任何一行托管代码执行过。'
    W '  这不是界面/WebView2/权限问题，而是进程在 .NET 宿主启动阶段就被终止。'
} else {
    W '  logs\KGrdzz.log 存在 => 托管代码跑到了，看末尾 40 行的最后一条记录。'
}
if ($trace -and (Test-Path -LiteralPath $trace) -and ((Get-Item -LiteralPath $trace).Length -gt 0)) {
    W '  COREHOST_TRACE 有内容 => 崩溃点在 hostfxr 之后（CLR 加载 / 主程序集 / 类型初始化）。'
    $tail = @(Get-Content -LiteralPath $trace -ErrorAction SilentlyContinue | Select-Object -Last 3)
    if (($tail -join ' ') -match 'Loaded library from .*coreclr\.dll') {
        W '  trace 最后一行是 "Loaded library from ...coreclr.dll" => coreclr 已装载，'
        W '  崩在 coreclr_initialize 内部。.NET 9 的头号元凶是 CET 影子栈：旧版 Win10 的'
        W '  ntdll 没有相应修复，CLR 一碰影子栈就 fail-fast。看 2.5 段的 CET_COMPAT。'
        W '  不是缺 .NET 运行库，不是杀软删文件，也不是 W^X 双映射。'
    }
} elseif (Test-Path -LiteralPath $exe) {
    W '  COREHOST_TRACE 没有内容 => 崩溃点在 hostfxr 之前，最可能是执行策略或安全软件直接拦了 exe。'
}
if ($script:winner) { W ('  ★ 5.5 已经找到解药：「' + $script:winner.n + '」那一组开关能让程序启动。') }
if ($script:allFailFast) {
    W '  5.5 四组开关全崩 => 与 CLR 开关无关。0xC0000602 + 零日志 + 旧版 Win10，'
    W '                     基本就是 CET 影子栈，看 2.5 段：CET_COMPAT 必须是 False。'
}
if ($cetState -eq $true) {
    W '  ★ 定位：exe 仍带 CET 标记，这就是崩溃原因。请换 2.5.4 及以后的包。'
}
if ($cetState -eq $false) {
    W '  CET 标记已关。若仍旧 0xC0000602，把 2.5 / 5.6 / 7 段一起发给作者。'
}
W ''
W '  把本文件整个发给作者即可，不需要额外描述现象。'

# ══ 落盘 ════════════════════════════════════════════════════════
$rptDir = Join-Path $root 'logs'
if (-not (Test-Path -LiteralPath $rptDir)) { try { New-Item -ItemType Directory -Path $rptDir -Force | Out-Null } catch { } }
$rpt = Join-Path $rptDir 'diag-report.txt'
$written = $false
try {
    [IO.File]::WriteAllText($rpt, $S.ToString(), (New-Object Text.UTF8Encoding($true)))
    $written = $true
} catch {
    try {
        $rpt = Join-Path $env:TEMP 'KGrdzz-diag-report.txt'
        [IO.File]::WriteAllText($rpt, $S.ToString(), (New-Object Text.UTF8Encoding($true)))
        $written = $true
    } catch { }
}

Say ''
if ($written) {
    Say ('报告已生成：' + $rpt) 'Green'
    Say ('大小：' + (Get-Item -LiteralPath $rpt).Length + ' 字节')
    Say '把这个 diag-report.txt 整个发给作者。'
    try { Start-Process -FilePath 'notepad.exe' -ArgumentList ('"' + $rpt + '"') } catch { }
} else {
    Say '[失败] 写不出报告文件，请直接截图本窗口。' 'Red'
}
