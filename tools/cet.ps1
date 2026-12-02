# CET 兼容标记开关
#
# 背景：.NET 9 起 apphost / singlefilehost 默认带 /CETCOMPAT 编译，PE 头
# DllCharacteristics 的 0x8000 位（IMAGE_DLLCHARACTERISTICS_EX_CET_COMPAT）被置起，
# 进程启动时 Windows 会给它挂上硬件影子栈（Intel CET / AMD Shadow Stack）。
#
# 老版本 Windows 10 的 ntdll 没有 2022 年那批 CET 修复，.NET 9 的 coreclr 在
# coreclr_initialize 里会命中
#   Assert failure: !AreShadowStacksEnabled() || UseSpecialUserModeApc()
#   File: src\coreclr\vm\threads.cpp
# 然后 RaiseFailFastException 直接把进程干掉，退出码 0xC0000602，
# 托管代码（含 [ModuleInitializer]）一行都不执行，stderr 一个字都不输出。
# 现象就是"双击没反应/闪退"，杀软关了也没用。
#
# 官方口径：这个开关只存在于 exe 的 PE 标记里，进程跑起来之后改不了 ——
# 所以只能在构建期改 exe 的字节。
#   https://learn.microsoft.com/dotnet/core/compatibility/interop/9.0/cet-support
#   https://github.com/dotnet/runtime/issues/110920
#
# 注：SDK 的 <CETCompat>false</CETCompat> 属性对托管工程无效（实测发布产物仍是
# 0xC160），只有 C++ 原生工程认它。所以必须自己改。

function Get-PeDllCharacteristics {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { throw "找不到文件：$Path" }
    $b = [IO.File]::ReadAllBytes($Path)
    if ($b.Length -lt 0x200 -or $b[0] -ne 0x4D -or $b[1] -ne 0x5A) { throw "不是 PE 文件：$Path" }

    $e = [BitConverter]::ToInt32($b, 0x3C)
    if ($e -le 0 -or ($e + 26) -ge $b.Length) { throw "PE 头偏移异常：$Path" }
    if ([BitConverter]::ToUInt32($b, $e) -ne 0x00004550) { throw "PE 签名无效：$Path" }

    # PE32 / PE32+ 的 DllCharacteristics 都在 OptionalHeader + 0x46
    return [BitConverter]::ToUInt16($b, $e + 24 + 0x46)
}

function Test-PeCetCompat {
    param([Parameter(Mandatory = $true)][string]$Path)

    return ((Get-PeDllCharacteristics -Path $Path) -band 0x8000) -ne 0
}

# 已经是干净的就返回 $false，真的改了才返回 $true
function Disable-PeCetCompat {
    param([Parameter(Mandatory = $true)][string]$Path)

    $b = [IO.File]::ReadAllBytes($Path)
    $e = [BitConverter]::ToInt32($b, 0x3C)
    if ([BitConverter]::ToUInt32($b, $e) -ne 0x00004550) { throw "PE 签名无效：$Path" }

    $off = $e + 24 + 0x46
    $dc = [BitConverter]::ToUInt16($b, $off)
    if (($dc -band 0x8000) -eq 0) { return $false }

    $bytes = [BitConverter]::GetBytes([uint16]($dc -band 0x7FFF))
    [Array]::Copy($bytes, 0, $b, $off, 2)
    [IO.File]::WriteAllBytes($Path, $b)
    return $true
}
