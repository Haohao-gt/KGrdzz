# 构建便携版：前端 → 宿主 → 同步到 dist\KGrdzz
#
# 用法：
#   .\build.ps1                 # 完整构建（宿主自包含 win-x64，用户机器不用装 .NET）
#   .\build.ps1 -SkipFrontend   # 只重编宿主（前端没动时省 10 秒）
#   .\build.ps1 -Framework      # 框架依赖版（产物 ~1MB，要求目标机器装 .NET 9 桌面运行时）
#   .\build.ps1 -Dest D:\x\app  # 换输出目录
#
# 打包成可发布的 zip 用 pack.ps1。
param(
    [switch]$SkipFrontend,
    [switch]$Framework,
    [string]$Dest
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

function Info($msg) { Write-Host "  $msg" }
function Step($n, $msg) { Write-Host "[$n] $msg" -ForegroundColor Cyan }

# ── 版本号：csproj 是唯一来源 ────────────────────────────────────────
$csproj = Join-Path $root 'app\KGrdzz.csproj'
$version = ([xml][IO.File]::ReadAllText($csproj)).Project.PropertyGroup.Version
if (-not $version) { throw '读不到 app\KGrdzz.csproj 里的 <Version>' }
$pkgVersion = ([IO.File]::ReadAllText((Join-Path $root 'webapp\package.json')) | ConvertFrom-Json).version
if ($pkgVersion -ne $version) {
    throw "版本号不一致：csproj=$version / package.json=$pkgVersion（设置页显示的是 package.json 的号）"
}

if (-not $Dest) { $Dest = Join-Path $root 'dist\KGrdzz' }
$rid = 'win-x64'
$publish = Join-Path $root 'app\bin\publish'

Write-Host "KGrdzz $version  输出：$Dest" -ForegroundColor Green

# ── 1. 前端 ─────────────────────────────────────────────────────────
if (-not $SkipFrontend) {
    Step '1/4' '构建前端（Vite → web\）'
    Push-Location (Join-Path $root 'webapp')
    try {
        if (-not (Test-Path 'node_modules')) {
            Info '首次构建，安装依赖…'
            & npm.cmd install --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw 'npm install 失败' }
        }
        & npm.cmd run build
        if ($LASTEXITCODE -ne 0) { throw '前端构建失败' }
    } finally { Pop-Location }
    if (-not (Test-Path (Join-Path $root 'web\index.html'))) { throw '前端没有产出 web\index.html' }
} else {
    Step '1/4' '跳过前端（-SkipFrontend）'
    if (-not (Test-Path (Join-Path $root 'web\index.html'))) { throw 'web\index.html 不存在，不能跳过前端构建' }
}

# ── 2. 宿主 ─────────────────────────────────────────────────────────
Step '2/4' '构建宿主（dotnet publish）'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
$pubArgs = @('publish', $csproj, '-c', 'Release', '-nologo', '-o', $publish)
if ($Framework) {
    $pubArgs += @('-p:SelfContained=false')
} else {
    $pubArgs += @('-r', $rid, '-p:SelfContained=true', '-p:PublishReadyToRun=false')
}
& dotnet @pubArgs
if ($LASTEXITCODE -ne 0) { throw '宿主构建失败' }

# ── 3. 同步 ─────────────────────────────────────────────────────────
Step '3/4' "同步到 $Dest"
New-Item -ItemType Directory -Force -Path $Dest | Out-Null

$robo = @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1')
robocopy $publish $Dest @robo | Out-Null
if ($LASTEXITCODE -ge 8) { throw "复制宿主产物失败（robocopy $LASTEXITCODE）" }

robocopy (Join-Path $root 'web')   (Join-Path $Dest 'web')   @robo | Out-Null
robocopy (Join-Path $root 'data')  (Join-Path $Dest 'data')  @robo | Out-Null
if (Test-Path (Join-Path $root 'icons')) {
    robocopy (Join-Path $root 'icons') (Join-Path $Dest 'icons') @robo | Out-Null
} else {
    Info '警告：icons\ 不存在，技能图标会退化成首字徽章'
}

# 发布包不留调试符号与 zeroconf 之类的一次性文件
Get-ChildItem $Dest -Filter *.pdb -File | Remove-Item -Force
Get-ChildItem $Dest -Filter *.xml -File | Remove-Item -Force

# ── 3.5 CET 兼容标记 ───────────────────────────────────────────────
# .NET 9 的 apphost 默认带 CET 兼容标记（DllCharacteristics 0x8000）。老版本
# Windows 10 的 ntdll 缺少 2022 年那批 CET 修复，进程会在 coreclr 初始化阶段
# fail-fast（0xC0000602），托管代码一行都不执行，用户看到的就是"双击没反应"。
Step '3.5/4' '清 CET 兼容标记（旧版 Win10 兼容）'
. (Join-Path $root 'tools\cet.ps1')
$exePath = Join-Path $Dest 'KGrdzz.exe'
if (Test-PeCetCompat -Path $exePath) {
    Disable-PeCetCompat -Path $exePath | Out-Null
    Info '已清掉 KGrdzz.exe 的 CET 标记'
} else {
    Info 'KGrdzz.exe 本来就不带 CET 标记'
}
if (Test-PeCetCompat -Path $exePath) {
    throw 'CET 标记清不掉：这样的包在旧版 Win10 上会 0xC0000602 起不来'
}
Info ('DllCharacteristics = 0x{0:X4}' -f (Get-PeDllCharacteristics -Path $exePath))

# ── 4. 校验 ─────────────────────────────────────────────────────────
Step '4/4' '校验产物'
$must = @(
    'KGrdzz.exe',
    'WebView2Loader.dll',
    'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.WinForms.dll',
    'web\index.html',
    'data\buff_catalog.csv',
    'data\modes.json',
    'app.ico',
    'logo.png'
)
$missing = @()
foreach ($f in $must) { if (-not (Test-Path (Join-Path $Dest $f))) { $missing += $f } }
if ($missing.Count -gt 0) { throw ('产物缺文件：' + ($missing -join ', ')) }

# 硬门槛：带 CET 标记的 exe 在老版本 Win10 上必然 0xC0000602，不许流出去
if (Test-PeCetCompat -Path (Join-Path $Dest 'KGrdzz.exe')) {
    throw 'exe 带 CET 兼容标记，旧版 Win10 会 0xC0000602 起不来'
}

$exeVer = (Get-Item (Join-Path $Dest 'KGrdzz.exe')).VersionInfo.FileVersion
$size = [math]::Round((Get-ChildItem $Dest -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1)
Write-Host ''
Write-Host "完成：$Dest\KGrdzz.exe" -ForegroundColor Green
Info "exe 版本 $exeVer   目录 $size MB   $(if ($Framework) { '框架依赖（需 .NET 9 桌面运行时）' } else { '自包含（免运行时）' })"

# robocopy 成功会返回 1..7，把 $LASTEXITCODE 留给调用方会看起来像失败（pack.ps1 会据此停下）
exit 0
