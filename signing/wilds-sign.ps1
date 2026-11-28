# 发行签名：密钥生成 / 清单签名 / 发布包校验
#
# 只做三件事，够用且没有外部依赖（.NET 自带 RSA）：
#   .\wilds-sign.ps1 -Init            生成 signing\private.key.json 与 public.key.txt，并把公钥同步到 app\guard.pub.txt
#   .\wilds-sign.ps1 -Sign  <目录>    给目录里所有运行期文件算 SHA256，写 integrity.json 并用私钥签名成 integrity.sig
#   .\wilds-sign.ps1 -Verify <目录>   校验签名与每个文件哈希（发布前跑一遍，别把坏包发出去）
#
# 私钥绝不进仓库、不外传：signing\private.key.json 已被 .gitignore 排除。
# 公钥（app\guard.pub.txt）编进宿主，用来在启动时自证“这份文件是官方发布的那份”。
param(
    [switch]$Init,
    [string]$Sign,
    [string]$Verify
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$pubPath = Join-Path $root 'public.key.txt'
$privPath = Join-Path $root 'private.key.json'
$embedded = Join-Path (Split-Path -Parent $root) 'app\guard.pub.txt'

function B64([byte[]]$b) { if ($null -eq $b -or $b.Length -eq 0) { return '' } ; return [Convert]::ToBase64String($b) }

function New-KeyPair {
    $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider 2048
    try {
        $p = $rsa.ExportParameters($true)
        $o = [ordered]@{}
        foreach ($k in 'Modulus', 'Exponent', 'P', 'Q', 'DP', 'DQ', 'InverseQ', 'D') {
            $o[$k.ToLowerInvariant()] = B64 $p.$k
        }
        ([IO.File]::WriteAllText($privPath, ($o | ConvertTo-Json), (New-Object System.Text.UTF8Encoding($false))))
        ([IO.File]::WriteAllText($pubPath, ($o['modulus'] + "`n" + $o['exponent'] + "`n"), (New-Object System.Text.ASCIIEncoding)))
        Copy-Item $pubPath $embedded -Force
    } finally { $rsa.Dispose() }
    Write-Host "已生成密钥：$privPath（不要外传）" -ForegroundColor Green
    Write-Host "公钥已写入：$pubPath 与 $embedded"
}

function Get-PublicKey {
    if (-not (Test-Path $pubPath)) { throw "缺少公钥 $pubPath，先跑 -Init" }
    $lines = [IO.File]::ReadAllLines($pubPath)
    $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
    $rsa.ImportParameters((New-Object System.Security.Cryptography.RSAParameters -Property @{
        Modulus  = [Convert]::FromBase64String($lines[0].Trim())
        Exponent = [Convert]::FromBase64String($lines[1].Trim())
    }))
    return $rsa
}

function Get-PrivateKey {
    if (-not (Test-Path $privPath)) { throw "缺少私钥 $privPath，先跑 -Init" }
    $j = [IO.File]::ReadAllText($privPath) | ConvertFrom-Json
    $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
    $rsa.ImportParameters((New-Object System.Security.Cryptography.RSAParameters -Property @{
        Modulus  = [Convert]::FromBase64String($j.modulus)
        Exponent = [Convert]::FromBase64String($j.exponent)
        P        = [Convert]::FromBase64String($j.p)
        Q        = [Convert]::FromBase64String($j.q)
        DP       = [Convert]::FromBase64String($j.dp)
        DQ       = [Convert]::FromBase64String($j.dq)
        InverseQ = [Convert]::FromBase64String($j.inverseq)
        D        = [Convert]::FromBase64String($j.d)
    }))
    return $rsa
}

# 参与签名的文件：宿主运行时 + 前端 + 数据。图标只影响外观，不签（数量多且不影响功能完整性）。
function Get-SignedFiles([string]$dir) {
    $top = @(
        'KGrdzz.exe', 'KGrdzz.dll', 'KGrdzz.deps.json', 'KGrdzz.runtimeconfig.json',
        'WebView2Loader.dll', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll',
        'app.ico', 'logo.png'
    )
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($f in $top) {
        $p = Join-Path $dir $f
        if (Test-Path $p) { $list.Add($f) }
    }
    foreach ($sub in 'web', 'data') {
        $base = Join-Path $dir $sub
        if (-not (Test-Path $base)) { continue }
        Get-ChildItem $base -Recurse -File | ForEach-Object {
            $list.Add((($_.FullName.Substring($dir.Length + 1)) -replace '\\', '/'))
        }
    }
    return ($list | Sort-Object -Unique)
}

function Read-Version([string]$dir) {
    $exe = Join-Path $dir 'KGrdzz.exe'
    if (-not (Test-Path $exe)) { throw "目录里没有 KGrdzz.exe：$dir" }
    return (Get-Item $exe).VersionInfo.FileVersion
}

function Invoke-Sign([string]$dir) {
    $dir = (Resolve-Path $dir).Path
    $version = Read-Version $dir
    $files = Get-SignedFiles $dir

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('{"version":"' + $version + '","files":{')
    $n = 0
    foreach ($rel in $files) {
        $hash = (Get-FileHash (Join-Path $dir $rel) -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($n -gt 0) { [void]$sb.Append(',') }
        [void]$sb.Append('"' + $rel + '":"' + $hash + '"')
        $n++
    }
    [void]$sb.Append('}}')
    $manifest = $sb.ToString()

    $manifestPath = Join-Path $dir 'integrity.json'
    [IO.File]::WriteAllText($manifestPath, $manifest, (New-Object System.Text.UTF8Encoding($false)))

    $rsa = Get-PrivateKey
    try {
        $sig = $rsa.SignData([IO.File]::ReadAllBytes($manifestPath),
            [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    } finally { $rsa.Dispose() }
    [IO.File]::WriteAllText((Join-Path $dir 'integrity.sig'), [Convert]::ToBase64String($sig), (New-Object System.Text.ASCIIEncoding))

    Write-Host "已签名 $dir（$n 个文件，版本 $version）" -ForegroundColor Green
}

function Invoke-Verify([string]$dir) {
    $dir = (Resolve-Path $dir).Path
    $manifestPath = Join-Path $dir 'integrity.json'
    $sigPath = Join-Path $dir 'integrity.sig'
    if (-not (Test-Path $manifestPath)) { throw "没有 integrity.json：$dir" }
    if (-not (Test-Path $sigPath)) { throw "没有 integrity.sig：$dir" }

    $rsa = Get-PublicKey
    try {
        $ok = $rsa.VerifyData([IO.File]::ReadAllBytes($manifestPath),
            [Convert]::FromBase64String(([IO.File]::ReadAllText($sigPath)).Trim()),
            [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    } finally { $rsa.Dispose() }
    if (-not $ok) { throw '签名校验失败：清单不是用配对的私钥签的' }

    $manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    $bad = 0
    $count = 0
    foreach ($p in $manifest.files.PSObject.Properties) {
        $count++
        $abs = Join-Path $dir ($p.Name -replace '/', '\')
        if (-not (Test-Path $abs)) { Write-Host "缺失：$($p.Name)" -ForegroundColor Red; $bad++; continue }
        $h = (Get-FileHash $abs -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($h -ne $p.Value) { Write-Host "被修改：$($p.Name)" -ForegroundColor Red; $bad++ }
    }
    if ($bad -gt 0) { throw "校验失败：$bad/$count 个文件不一致" }
    Write-Host "校验通过：$count 个文件，版本 $($manifest.version)" -ForegroundColor Green
}

if ($Init) { New-KeyPair; return }
if ($Sign) { Invoke-Sign $Sign; return }
if ($Verify) { Invoke-Verify $Verify; return }
Write-Host '用法：wilds-sign.ps1 -Init | -Sign <目录> | -Verify <目录>'
