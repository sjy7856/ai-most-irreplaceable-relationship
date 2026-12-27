# 编译 AI最不可替代的关系 动态桌面并组装 dist\AI最不可替代的关系.exe
# 用法：pwsh -File "scripts\make-bundle.ps1"
$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'src\YiKouTianYa.Saver\YiKouTianYa.Saver.csproj'
$iss    = Join-Path $root 'installer\YikouTianya.iss'
$dist   = Join-Path $root 'dist'

if (-not (Test-Path $csproj)) { throw "缺少工程文件：$csproj" }
if (-not (Test-Path $iss)) { throw "缺少安装脚本：$iss" }

# 版本一致性：csproj <Version> 与 iss MyAppVersion 必须一致
$csprojVersion = (Select-String -Path $csproj -Pattern '<Version>([^<]+)</Version>').Matches[0].Groups[1].Value
$issVersion = (Select-String -Path $iss -Pattern '#define MyAppVersion "([^"]+)"').Matches[0].Groups[1].Value
if ($csprojVersion -ne $issVersion) {
    throw "版本不一致：csproj=$csprojVersion，iss=$issVersion；请同步后再打包"
}

Write-Host "[build] dotnet build Release -> $csproj" -ForegroundColor Cyan
& dotnet build $csproj -c Release
if ($LASTEXITCODE -ne 0) { throw '编译失败，已中止' }

$built = Join-Path $root 'src\YiKouTianYa.Saver\bin\Release\net48\YiKouTianYa.Desktop.exe'
if (-not (Test-Path $built)) { throw "缺少编译产物：$built" }

New-Item -ItemType Directory -Path $dist -Force | Out-Null
$target = Join-Path $dist 'AI最不可替代的关系.exe'
[System.IO.File]::Copy($built, $target, $true)

Write-Host "exe: $target（$((Get-Item $target).Length) B，v$csprojVersion）" -ForegroundColor Green
