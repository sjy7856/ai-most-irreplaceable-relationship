# 用本机证书库中的自签名证书给安装包签名
# 用法：pwsh -File sign.ps1 <待签文件>
param([Parameter(Mandatory = $true)][string]$FilePath)

$ErrorActionPreference = 'Stop'
$thumbprint = 'EAA6418DBCA43205C7ECFC992A6F2E4A5E5E2CE8'
$cert = Get-Item "Cert:\CurrentUser\My\$thumbprint" -ErrorAction Stop

# 自签名证书必须同时在「当前用户\受信任的根证书颁发机构」和「受信任的发布者」中，
# 否则 Set-AuthenticodeSignature 会返回 UnknownError（证书链在不信任的根终止）。
$cerFile = Join-Path $env:TEMP "kx_code_sign_$thumbprint.cer"
Export-Certificate -Cert $cert -FilePath $cerFile -Force | Out-Null
$trustStores = @(
    @{ Path = 'Cert:\CurrentUser\Root'; Name = 'Root' },
    @{ Path = 'Cert:\CurrentUser\TrustedPublisher'; Name = 'TrustedPublisher' }
)
foreach ($store in $trustStores) {
    $exists = Get-ChildItem $store.Path -ErrorAction SilentlyContinue | Where-Object Thumbprint -eq $thumbprint
    if (-not $exists) {
        & certutil.exe -user -addstore -f $store.Name $cerFile 2>&1 | Out-Null
        $exists = Get-ChildItem $store.Path -ErrorAction SilentlyContinue | Where-Object Thumbprint -eq $thumbprint
        if ($LASTEXITCODE -ne 0 -or -not $exists) {
            Write-Error "信任证书导入失败: $($store.Path)（certutil exit=$LASTEXITCODE）"
            exit 1
        }
        Write-Host "已导入信任证书: $($store.Path)" -ForegroundColor Yellow
    }
}

$result = Set-AuthenticodeSignature -FilePath $FilePath -Certificate $cert `
    -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com'

if ($result.Status -ne 'Valid') {
    Write-Error "签名失败: $($result.Status) $($result.StatusMessage)"
    exit 1
}

Write-Host "signed: $FilePath [$($result.Status)]"
