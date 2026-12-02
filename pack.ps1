# 打发布包：构建 → release\KGrdzz-<版本>\ → release\KGrdzz-<版本>-win64-portable.zip
#
# 用法：
#   .\pack.ps1              # 全量（前端 + 宿主自包含）并出 zip
#   .\pack.ps1 -SkipBuild   # 只把已有的 dist\KGrdzz 重新压一次
param(
    [switch]$SkipBuild,
    [string]$ZipPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$csproj = Join-Path $root 'app\KGrdzz.csproj'
$version = ([xml][IO.File]::ReadAllText($csproj)).Project.PropertyGroup.Version
$name = "KGrdzz-$version"
$stage = Join-Path $root "release\$name"
if (-not $ZipPath) { $ZipPath = Join-Path $root "release\$name-win64-portable.zip" }

if (-not $SkipBuild) {
    & (Join-Path $root 'build.ps1') -Dest $stage
    if ($LASTEXITCODE -ne 0) { throw '构建失败，停止打包' }
} else {
    if (-not (Test-Path (Join-Path $stage 'KGrdzz.exe'))) { throw "没有可打包的产物：$stage" }
}

# 面向用户的说明放在包根目录；源码目录里也留一份，改文案只改一处
$guide = Join-Path $root '使用说明.txt'
if (-not (Test-Path $guide)) { throw '缺少 使用说明.txt' }
Copy-Item $guide (Join-Path $stage '使用说明.txt') -Force

# 诊断脚本：用户双击一下就能生成 logs\diag-report.txt，反馈问题时直接发这个文件
# 兼容启动器：双击 exe 没反应时的第二入口，关掉 CLR 里在受限环境会 fail-fast 的特性
foreach ($n in '诊断.bat', 'diag.ps1', '启动（兼容模式）.bat') {
    $src = Join-Path $root $n
    if (Test-Path $src) { Copy-Item $src (Join-Path $stage $n) -Force }
    else { Write-Host ('警告：缺少 ' + $n + '，用户反馈问题时没有诊断入口') -ForegroundColor Yellow }
}

# 解压后直接跑，不要有随机的日志/缓存混进去
foreach ($junk in 'work', 'logs') {
    $p = Join-Path $stage $junk
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

# ── CET 兼容标记：必须在签名之前清掉（签名覆盖文件内容） ─────────────
# 带这个标记的 exe 在老版本 Win10（缺 CET 修复的 ntdll）上会 0xC0000602 直接闪退
. (Join-Path $root 'tools\cet.ps1')
$exe = Join-Path $stage 'KGrdzz.exe'
if (Test-PeCetCompat -Path $exe) {
    Disable-PeCetCompat -Path $exe | Out-Null
    Write-Host '已清掉 KGrdzz.exe 的 CET 兼容标记（旧版 Win10 必需）' -ForegroundColor Cyan
}
if (Test-PeCetCompat -Path $exe) { throw 'CET 标记清不掉，停止打包' }

# ── 签名：清单 + 独立签名，宿主启动时用内置公钥自证 ──────────────────
$signScript = Join-Path $root 'signing\wilds-sign.ps1'
$privKey = Join-Path $root 'signing\private.key.json'
if (Test-Path $privKey) {
    Write-Host '签名发布包…' -ForegroundColor Cyan
    & powershell -NoProfile -ExecutionPolicy Bypass -File $signScript -Sign $stage
    if ($LASTEXITCODE -ne 0) { throw '签名失败' }
    & powershell -NoProfile -ExecutionPolicy Bypass -File $signScript -Verify $stage
    if ($LASTEXITCODE -ne 0) { throw '签名校验失败' }

    # 让宿主自己再验一遍：能跑通才算这份包在用户机上会认作“官方”
    $exe = Join-Path $stage 'KGrdzz.exe'
    & $exe --selftest guard | Out-Null
    $rc = $LASTEXITCODE
    $log = Join-Path $stage 'work\04_logs\selftest.log'
    if (Test-Path $log) {
        Get-Content $log | Select-Object -Last 4 | ForEach-Object { Write-Host "  $_" }
    }
    # 自检会生成日志目录，别把随机文件带进包
    foreach ($junk in 'work', 'logs', 'wilds_log') {
        $p = Join-Path $stage $junk
        if (Test-Path $p) { Remove-Item $p -Recurse -Force -ErrorAction SilentlyContinue }
    }
    if ($rc -ne 0) { throw "宿主自检认为这不是官方构建（exit $rc）" }
} else {
    Write-Host '警告：没有发行私钥 signing\private.key.json，本次包不带签名（宿主会挂“非官方构建”水印）' -ForegroundColor Yellow
}

if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Write-Host "压缩中…（约 1 分钟，自包含产物 100MB+）" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $ZipPath -CompressionLevel Optimal
if (-not (Test-Path $ZipPath)) { throw '压缩失败' }

$zipMB = [math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
$hash = (Get-FileHash $ZipPath -Algorithm SHA256).Hash
Write-Host ''
Write-Host "发布包：$ZipPath  ($zipMB MB)" -ForegroundColor Green
Write-Host "SHA256：$hash"
