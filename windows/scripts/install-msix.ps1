<#
.SYNOPSIS
    Installs the self-signed Spindle MSIX package by trusting Spindle.cer and running Add-AppxPackage.
.DESCRIPTION
    Right-click this script and choose "Run with PowerShell", or execute:
      powershell -ExecutionPolicy Bypass -File .\install-msix.ps1
    Automatically requests Administrator elevation (UAC) if needed to import Spindle.cer into
    LocalMachine\TrustedPeople.
#>
param(
    [string]$MsixPath = "",
    [string]$CertPath = ""
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

if ([string]::IsNullOrWhiteSpace($CertPath)) {
    $CertPath = Join-Path $scriptDir "Spindle.cer"
}
if ([string]::IsNullOrWhiteSpace($MsixPath)) {
    $found = Get-ChildItem -Path $scriptDir -Filter "Spindle*.msix" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($found) { $MsixPath = $found.FullName }
}

if (-not (Test-Path $CertPath)) {
    throw "未找到证书文件：$CertPath（请确保 Spindle.cer 与本脚本在同一目录）"
}
if ([string]::IsNullOrWhiteSpace($MsixPath) -or -not (Test-Path $MsixPath)) {
    throw "未找到 .msix 安装包（请确保 Spindle-*.msix 与本脚本在同一目录）"
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator
)

if (-not $isAdmin) {
    Write-Host "[Spindle] 需要管理员权限以导入自签名证书 Spindle.cer，正在请求 UAC 提权..."
    $argList = @(
        "-NoProfile",
        "-ExecutionPolicy", "Bypass",
        "-File", "`"$($MyInvocation.MyCommand.Path)`"",
        "-MsixPath", "`"$MsixPath`"",
        "-CertPath", "`"$CertPath`""
    )
    $proc = Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs -Wait -PassThru
    exit $proc.ExitCode
}

Write-Host "[Spindle] 1/2 导入证书到 LocalMachine\TrustedPeople..."
$imported = Import-Certificate -FilePath $CertPath -CertStoreLocation "Cert:\LocalMachine\TrustedPeople"
Write-Host "          已信任证书: $($imported.Subject) ($($imported.Thumbprint))"

Write-Host "[Spindle] 2/2 安装 MSIX 包: $(Split-Path -Leaf $MsixPath)..."
Add-AppxPackage -Path $MsixPath -ForceApplicationShutdown
Write-Host "[Spindle] 安装完成！可在开始菜单搜索「留声 Spindle」启动。"
