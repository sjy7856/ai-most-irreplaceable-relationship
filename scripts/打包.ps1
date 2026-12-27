# AI最不可替代的关系 动态桌面一键打包：编译 → 组装 exe → Inno 安装包 → 自签名
# 用法：在项目根目录执行 pwsh -File scripts\打包.ps1
$ErrorActionPreference = 'Stop'

$root  = Split-Path -Parent $PSScriptRoot
$iss   = Join-Path $root 'installer\YikouTianya.iss'
$iscc  = @(
    $env:KX_ISCC,
    'H:\kxgl_tools\inno6\ISCC.exe',
    'H:\InnoTest6\ISCC.exe',
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw '未找到 ISCC.exe（Inno Setup 6）；可用环境变量 KX_ISCC 指定路径' }

$ver   = (Select-String -Path $iss -Pattern '^#define MyAppVersion "([^"]+)"').Matches[0].Groups[1].Value
$setupDir = if ($env:KX_SETUP_DIR) { $env:KX_SETUP_DIR } else { Join-Path (Split-Path -Parent $root) '打包区\AI最不可替代的关系_开源客户端' }
$setup = Join-Path $setupDir "AI最不可替代的关系_开源客户端_v$ver.exe"
New-Item -ItemType Directory -Path $setupDir -Force | Out-Null

Write-Host '[1/3] 编译并组装 exe' -ForegroundColor Cyan
& pwsh -NoProfile -File (Join-Path $root 'scripts\make-bundle.ps1')

# 素材快照：先做透明背景 QA 再镜像到 dist\_pack_videos，避免不透明图/半成品打进安装包
Write-Host '[素材快照] QA + assets\videos -> dist\_pack_videos' -ForegroundColor Cyan
& pwsh -NoProfile -File (Join-Path $root 'scripts\sync-videos.ps1') -DistOnly
if ($LASTEXITCODE -ne 0) { throw '素材 QA 或快照同步失败，已中止打包' }

Write-Host '[2/3] 生成安装包' -ForegroundColor Cyan
& $iscc $iss | Select-Object -Last 2
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup 编译失败' }

Write-Host '[3/3] 签名安装包' -ForegroundColor Cyan
& pwsh -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'installer\sign.ps1') $setup

Get-Item $setup | Select-Object FullName, Length, LastWriteTime | Format-List
Get-AuthenticodeSignature $setup | Select-Object Status, @{ n = 'Signer'; e = { $_.SignerCertificate.Subject } } | Format-List
