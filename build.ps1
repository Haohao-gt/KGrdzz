$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$dest = Join-Path $root 'dist\野蛮人BUFF'

Write-Host '[1/3] 构建前端'
Push-Location (Join-Path $root 'webapp')
try {
    & npm run build
    if ($LASTEXITCODE -ne 0) { throw '前端构建失败' }
} finally { Pop-Location }

Write-Host '[2/3] 构建宿主'
& dotnet build (Join-Path $root 'app\WildsBuff.csproj') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw '宿主构建失败' }

Write-Host "[3/3] 同步到 $dest"
New-Item -ItemType Directory -Force -Path $dest | Out-Null
robocopy (Join-Path $root 'web')   (Join-Path $dest 'web')   /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
robocopy (Join-Path $root 'icons') (Join-Path $dest 'icons') /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
Copy-Item (Join-Path $root 'assets\logo.png')  $dest -Force
Copy-Item (Join-Path $root 'assets\app.ico')   $dest -Force
$bin = Join-Path $root 'app\bin\Release\net9.0-windows'
Copy-Item (Join-Path $bin '*.dll')      $dest -Force
Get-ChildItem $bin -File | Where-Object { $_.Name -like 'WildsBuff.*' -and $_.Extension -ne '.pdb' } | Copy-Item -Destination $dest -Force
$dw = Join-Path $dest 'work'
New-Item -ItemType Directory -Force -Path $dw | Out-Null
Copy-Item (Join-Path $root 'work\buff_catalog.csv') (Join-Path $dw 'buff_catalog.csv') -Force

Write-Host ''
Write-Host "完成：$dest\WildsBuff.exe"