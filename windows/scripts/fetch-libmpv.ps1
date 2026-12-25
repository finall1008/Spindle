<#
.SYNOPSIS
    Downloads prebuilt x64 libmpv-2.dll (shinchiro/mpv-winbuild-cmake) into native/win-x64/.
#>
param(
    [string]$Arch = "x86_64",
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $repoRoot "native\win-x64"
$dllPath = Join-Path $outDir "libmpv-2.dll"

if ((Test-Path $dllPath) -and -not $Force) {
    Write-Host "[fetch-libmpv] Already exists: $dllPath"
    exit 0
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$tmpDir = Join-Path $repoRoot "native\downloads"
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

function Get-AssetUrl {
    # 1. Try gh CLI if authenticated
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        try {
            $json = gh api repos/shinchiro/mpv-winbuild-cmake/releases/latest 2>$null
            if ($LASTEXITCODE -eq 0 -and $json) {
                $rel = $json | ConvertFrom-Json
                $asset = $rel.assets | Where-Object { $_.name -match "^mpv-dev-$Arch-.*\.7z$" -and $_.name -notmatch "v3" } | Select-Object -First 1
                if ($asset) { return $asset.browser_download_url }
            }
        } catch {}
    }

    # 2. Try GitHub REST API directly
    try {
        $headers = @{ "User-Agent" = "Spindle-Windows-Builder" }
        if ($env:GITHUB_TOKEN) { $headers["Authorization"] = "Bearer $($env:GITHUB_TOKEN)" }
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest" -Headers $headers -TimeoutSec 20
        $asset = $rel.assets | Where-Object { $_.name -match "^mpv-dev-$Arch-.*\.7z$" -and $_.name -notmatch "v3" } | Select-Object -First 1
        if ($asset) { return $asset.browser_download_url }
    } catch {}

    # 3. Fallback: scrape GitHub latest release expanded_assets HTML (no API rate limit)
    $latestResp = Invoke-WebRequest -Uri "https://github.com/shinchiro/mpv-winbuild-cmake/releases/latest" -MaximumRedirection 5 -UseBasicParsing -TimeoutSec 20
    $tag = ($latestResp.BaseResponse.ResponseUri.AbsoluteUri -split "/")[-1]
    $assetsHtml = (Invoke-WebRequest -Uri "https://github.com/shinchiro/mpv-winbuild-cmake/releases/expanded_assets/$tag" -UseBasicParsing -TimeoutSec 20).Content
    $m = [regex]::Match($assetsHtml, "/shinchiro/mpv-winbuild-cmake/releases/download/[^""']+/mpv-dev-$Arch-(?!v3)[^""']+\.7z")
    if ($m.Success) {
        return "https://github.com$($m.Value)"
    }

    # 4. Fallback: SourceForge RSS feed
    $rss = Invoke-RestMethod -Uri "https://sourceforge.net/projects/mpv-player-windows/rss?path=/libmpv" -TimeoutSec 20
    $item = $rss | Where-Object { $_.link -match "mpv-dev-$Arch-(?!v3).*\.7z" } | Select-Object -First 1
    if ($item) { return $item.link }

    throw "Could not resolve libmpv release asset URL."
}

$url = Get-AssetUrl
Write-Host "[fetch-libmpv] Downloading: $url"
$archivePath = Join-Path $tmpDir "mpv-dev-$Arch.7z"
Invoke-WebRequest -Uri $url -OutFile $archivePath -UseBasicParsing -TimeoutSec 180

$extractDir = Join-Path $tmpDir "extracted"
if (Test-Path $extractDir) { Remove-Item -Recurse -Force $extractDir }
New-Item -ItemType Directory -Force -Path $extractDir | Out-Null

# Windows 11 built-in bsdtar supports .7z natively; fallback to 7z if installed
if (Get-Command 7z -ErrorAction SilentlyContinue) {
    & 7z x $archivePath "-o$extractDir" -y | Out-Null
} else {
    & tar.exe -xf $archivePath -C $extractDir
}
if ($LASTEXITCODE -ne 0) {
    throw "Failed to extract $archivePath"
}

$found = Get-ChildItem -Path $extractDir -Recurse -Filter "libmpv-2.dll" | Select-Object -First 1
if (-not $found) {
    throw "libmpv-2.dll not found inside extracted archive."
}

Copy-Item -Path $found.FullName -Destination $dllPath -Force
Write-Host "[fetch-libmpv] Installed $dllPath ($([math]::Round((Get-Item $dllPath).Length / 1MB, 2)) MB)"
