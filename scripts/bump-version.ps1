param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

# 一键同步版本号：csproj（Version/AssemblyVersion/FileVersion）与 installer\YikouTianya.iss（MyAppVersion）。
# 用法：pwsh -NoProfile -File scripts\bump-version.ps1 1.0.82
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'src\YiKouTianYa.Saver\YiKouTianYa.Saver.csproj'
$iss = Join-Path $root 'installer\YikouTianya.iss'

$xml = Get-Content $csproj -Raw -Encoding UTF8
$xml = [regex]::Replace($xml, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
$xml = [regex]::Replace($xml, '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$Version.0</AssemblyVersion>")
$xml = [regex]::Replace($xml, '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$Version.0</FileVersion>")
[System.IO.File]::WriteAllText($csproj, $xml, (New-Object System.Text.UTF8Encoding($false)))

$txt = Get-Content $iss -Raw -Encoding UTF8
$txt = [regex]::Replace($txt, '#define\s+MyAppVersion\s+"[^"]+"', "#define MyAppVersion `"$Version`"")
[System.IO.File]::WriteAllText($iss, $txt, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "版本号已同步为 $Version（csproj + iss）；如需备份/打包请先备份再执行 scripts\打包.ps1"
