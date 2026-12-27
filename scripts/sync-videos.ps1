# 素材 QA + 同步：校验透明背景后，将 assets\videos 镜像到 dist\_pack_videos 与 AppData\AI Most Irreplaceable Relationship\videos
# 用法：
#   pwsh -File scripts\sync-videos.ps1            # QA + 同步 dist 与 AppData
#   pwsh -File scripts\sync-videos.ps1 -DistOnly  # QA + 只同步 dist（打包用）
param([switch]$DistOnly)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$src      = Join-Path $root 'assets\videos'
$snap     = Join-Path $root 'dist\_pack_videos'
$appData  = Join-Path $env:LOCALAPPDATA 'AI Most Irreplaceable Relationship\videos'
$checkPy  = Join-Path $PSScriptRoot 'check-videos.py'

if (-not (Test-Path $src)) { throw "缺少素材目录：$src" }
$python = Get-Command python -ErrorAction SilentlyContinue
if (-not $python) { throw '未找到 python，无法执行素材透明背景 QA' }

Write-Host '[素材 QA] 检查透明背景与文件结构' -ForegroundColor Cyan
& $python.Source $checkPy $src
if ($LASTEXITCODE -ne 0) { throw "素材 QA 未通过（exit=$LASTEXITCODE），已中止同步" }

function Sync-Dir([string]$target, [string]$label) {
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    & robocopy $src $target /MIR /NFL /NDL /NJH /NJS /NP /R:3 /W:2 | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "$label 同步失败（robocopy exit=$LASTEXITCODE）" }
    $srcCount = (Get-ChildItem $src -Recurse -File | Measure-Object).Count
    $dstCount = (Get-ChildItem $target -Recurse -File | Measure-Object).Count
    if ($srcCount -ne $dstCount) { throw "$label 文件数不一致：源=$srcCount 目标=$dstCount" }
    Write-Host "  $label 同步完成：$dstCount 个文件" -ForegroundColor Green
}

Write-Host '[同步] assets\videos -> dist\_pack_videos' -ForegroundColor Cyan
Sync-Dir $snap 'dist\_pack_videos'
if (-not $DistOnly) {
    Write-Host '[同步] assets\videos -> AppData\AI Most Irreplaceable Relationship\videos' -ForegroundColor Cyan
    Sync-Dir $appData 'AppData\AI Most Irreplaceable Relationship\videos'
}
Write-Host '素材同步完成' -ForegroundColor Green
