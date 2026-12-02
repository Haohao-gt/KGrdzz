# KGrdzz 诊断脚本 —— 由 诊断.bat 调用
#
# 目的：用户「双击没反应」时，让他双击 诊断.bat 就能生成一份可以直接发给作者的
#       logs\diag-report.txt，里面包含：系统环境、文件是否齐全、WebView2 是否可用、
#       目录是否可写、杀软是否隔离过、系统事件日志里有没有崩溃记录、以及程序自己的日志。
#
# 编码：本文件必须存为 UTF-8 with BOM，否则 Windows PowerShell 5.1 会按 GBK 读，中文全乱。
#       文件名保持 ASCII，避免 诊断.bat 里的路径解析问题。

$ErrorActionPreference = 'Continue'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
Set-Location -LiteralPath $PSScriptRoot

$root = $PSScriptRoot
$exe = Join-Path $root 'KGrdzz.exe'
$rptDir = Join-Path $root 'logs'
$rpt = Join-Path $rptDir 'diag-report.txt'

function Line([string]$text, [string]$color) {
    if ($color) { Write-Host $text -ForegroundColor $color } else { Write-Host $text }
}

Line '==========================================' 'Cyan'
Line '  KGrdzz 诊断' 'Cyan'
Line '==========================================' 'Cyan'
Line ''

if (-not (Test-Path -LiteralPath $rptDir)) {
    try { New-Item -ItemType Directory -Path $rptDir -Force | Out-Null } catch { }
}

# ── 1. 主程序在不在 ─────────────────────────────────────────────────
if (-not (Test-Path -LiteralPath $exe)) {
    Line '[问题] 当前目录没有 KGrdzz.exe' 'Yellow'
    Line '       最常见原因：杀毒软件把它隔离/删掉了，或者压缩包没解压就直接双击。'
    Line '       请先看下面报告里的「关键文件」和「杀毒软件检测记录」。'
    Line ''
    Line '正在生成基础环境报告…'

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('KGrdzz 基础诊断报告（主程序缺失）')
    [void]$sb.AppendLine('生成时间 : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    [void]$sb.AppendLine('目录     : ' + $root)
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('【1】系统')
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        [void]$sb.AppendLine('  ' + $os.Caption + '  ' + $os.Version + '  ' + $os.OSArchitecture)
        [void]$sb.AppendLine('  安装时间 : ' + $os.InstallDate.ToString('yyyy-MM-dd'))
    } catch {
        [void]$sb.AppendLine('  读取失败 : ' + $_.Exception.Message)
    }
    try {
        $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction Stop
        [void]$sb.AppendLine('  版本号   : ' + $cv.DisplayVersion + ' build ' + $cv.CurrentBuildNumber + '.' + $cv.UBR)
        [void]$sb.AppendLine('  版本类型 : ' + $cv.EditionID)
    } catch { }
    [void]$sb.AppendLine('')

    [void]$sb.AppendLine('【2】关键文件')
    $must = @('KGrdzz.exe', 'KGrdzz.dll', 'KGrdzz.runtimeconfig.json', 'KGrdzz.deps.json',
              'integrity.json', 'integrity.sig', 'WebView2Loader.dll',
              'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll',
              'web\index.html', 'data\buff_catalog.csv', 'data\modes.json')
    $miss = 0
    foreach ($f in $must) {
        $p = Join-Path $root $f
        if (Test-Path -LiteralPath $p) { [void]$sb.AppendLine('  [OK]   ' + $f) }
        else { [void]$sb.AppendLine('  [缺失] ' + $f); $miss++ }
    }
    [void]$sb.AppendLine('  汇总 : 缺 ' + $miss + ' 个（缺 KGrdzz.exe / *.dll 基本就是被隔离了）')
    [void]$sb.AppendLine('')

    [void]$sb.AppendLine('【3】目录概况')
    try {
        $files = Get-ChildItem -LiteralPath $root -File -ErrorAction Stop
        [void]$sb.AppendLine('  根目录文件数 : ' + $files.Count + '（完整包应该是 200+）')
    } catch {
        [void]$sb.AppendLine('  枚举失败 : ' + $_.Exception.Message)
    }
    try {
        $probe = Join-Path $root ('.write-probe-' + $PID)
        Set-Content -LiteralPath $probe -Value '1' -Encoding ASCII -ErrorAction Stop
        Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
        [void]$sb.AppendLine('  目录可写     : 是')
    } catch {
        [void]$sb.AppendLine('  目录可写     : 否 —— ' + $_.Exception.Message)
    }
    [void]$sb.AppendLine('')

    try {
        [IO.File]::WriteAllText($rpt, $sb.ToString(), (New-Object Text.UTF8Encoding($true)))
    } catch {
        $rpt = Join-Path $env:TEMP 'KGrdzz-diag-report.txt'
        [IO.File]::WriteAllText($rpt, $sb.ToString(), (New-Object Text.UTF8Encoding($true)))
    }
} else {
    # ── 2. 主程序在：让它自己出完整报告 ─────────────────────────────
    Line '正在调用 KGrdzz.exe --diag（不开窗口，约 3 秒）…'
    try {
        $p = Start-Process -FilePath $exe -ArgumentList '--diag' -Wait -PassThru -WindowStyle Hidden
        if ($p.ExitCode -ne 0) { Line ('[提示] --diag 返回 ' + $p.ExitCode + '，报告可能不完整。') 'Yellow' }
    } catch {
        Line ('[提示] 调用失败：' + $_.Exception.Message) 'Yellow'
    }
    if (-not (Test-Path -LiteralPath $rpt)) {
        # --diag 自己都跑不起来，退回基础报告
        Line '[提示] 程序没能生成报告，改为收集基础信息。' 'Yellow'
        $rpt = Join-Path $env:TEMP 'KGrdzz-diag-report.txt'
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.AppendLine('KGrdzz 诊断报告（--diag 未产出）')
        [void]$sb.AppendLine('生成时间 : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
        [void]$sb.AppendLine('目录     : ' + $root)
        [void]$sb.AppendLine('说明     : KGrdzz.exe 存在但 --diag 没有写出报告，通常是程序一启动就崩了。')
        [void]$sb.AppendLine('           请看下面的事件日志与杀软记录。')
        [void]$sb.AppendLine('')
        [IO.File]::WriteAllText($rpt, $sb.ToString(), (New-Object Text.UTF8Encoding($true)))
    }
    Line ''
    Line '主报告已生成，继续收集杀软与崩溃记录…'
}

# ── 3. 追加：杀软隔离记录 ───────────────────────────────────────────
function Append([string]$text) {
    try { Add-Content -LiteralPath $rpt -Value $text -Encoding UTF8 -ErrorAction Stop } catch { }
}

Append ''
Append '补充 · 杀毒软件检测记录（最近 5 条）'
try {
    $det = Get-MpThreatDetection -ErrorAction Stop |
           Sort-Object InitialDetectionTime -Descending |
           Select-Object -First 5
    if ($det) {
        foreach ($d in $det) {
            Append ('  ' + $d.InitialDetectionTime + '  ' + ($d.Resources -join '; '))
        }
        Append '  → 上面有 KGrdzz 相关记录，说明被杀软处理过。把整个文件夹加进排除项后重新解压。'
    } else {
        Append '  (没有记录)'
    }
} catch {
    Append ('  读不到（Defender 可能被其它杀软接管）：' + $_.Exception.Message)
}

# ── 4. 追加：系统事件日志里的崩溃记录 ───────────────────────────────
Append ''
Append '补充 · 系统事件日志里的 KGrdzz 崩溃记录（近 7 天）'
try {
    $ev = Get-WinEvent -FilterHashtable @{
              LogName = 'Application'
              StartTime = (Get-Date).AddDays(-7)
          } -ErrorAction Stop |
          Where-Object {
              $_.ProviderName -match 'Application Error|\.NET Runtime|Windows Error Reporting' -and
              ('' + $_.Message) -match 'KGrdzz'
          } |
          Select-Object -First 10
    if ($ev) {
        foreach ($e in $ev) {
            $msg = ('' + $e.Message)
            if ($msg.Length -gt 400) { $msg = $msg.Substring(0, 400) }
            $msg = $msg -replace "`r`n", ' | '
            Append ('  [' + $e.TimeCreated + '] ' + $e.ProviderName + ' :: ' + $msg)
        }
        Append '  → 有 .NET Runtime 记录说明程序启动时抛了异常，把这段一起发过来。'
    } else {
        Append '  (近 7 天没有相关记录)'
    }
} catch {
    Append ('  Get-WinEvent 读不到：' + $_.Exception.Message)
    try {
        $raw = & wevtutil qe Application "/q:*[System[Provider[@Name='Application Error' or @Name='.NET Runtime']]]" /c:20 /rd:true /f:text 2>$null
        $hit = @($raw | Select-String -Pattern 'KGrdzz' -SimpleMatch)
        if ($hit.Count -gt 0) {
            foreach ($h in $hit) { Append ('  ' + ('' + $h.Line).Trim()) }
        } else {
            Append '  (wevtutil 也没找到 KGrdzz 相关记录)'
        }
    } catch {
        Append '  (wevtutil 也不可用)'
    }
}



# ── 5. 打开报告 ─────────────────────────────────────────────────────
Line ''
if (Test-Path -LiteralPath $rpt) {
    $len = (Get-Item -LiteralPath $rpt).Length
    Line ('报告已生成：' + $rpt + '  (' + $len + ' 字节)') 'Green'
    Line '请把这个 diag-report.txt 整个文件发给作者。'
    Line ''
    try { Start-Process -FilePath 'notepad.exe' -ArgumentList ('"' + $rpt + '"') } catch { }
} else {
    Line '[失败] 没能生成报告，请手动截图本窗口发给作者。' 'Red'
}
