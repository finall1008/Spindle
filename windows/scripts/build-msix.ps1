<#
.SYNOPSIS
    Builds Spindle for Windows as an MSIX package (default) or an Unpackaged portable build.
.DESCRIPTION
    Supports overriding the MSIX Package.appxmanifest Version and Publisher (for example, to match
    a SignPath Foundation code-signing certificate's Subject DN during GitHub Actions releases)
    while restoring Package.appxmanifest cleanly after the build finishes.
#>
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [ValidateSet("x64", "ARM64")]
    [string]$Platform = "x64",
    [string]$Version = "",
    [string]$Publisher = "",
    [switch]$Unpackaged,
    [switch]$ZipPortable,
    [switch]$SkipLibmpvFetch,
    [switch]$KeepManifestChanges
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repoRoot "src\Spindle.App\Spindle.App.csproj"
$manifestPath = Join-Path $repoRoot "src\Spindle.App\Package.appxmanifest"
$releaseDir = Join-Path $repoRoot "dist\release"

function Normalize-MsixVersion([string]$raw) {
    $clean = $raw.Trim().TrimStart('v', 'V')
    # Strip pre-release / build metadata (e.g. 1.2.3-beta.1 -> 1.2.3)
    $clean = ($clean -split '[-+]')[0]
    $parts = $clean -split '\.'
    if ($parts.Count -lt 2 -or $parts.Count -gt 4) {
        throw "Invalid version '$raw'. Expected Major.Minor[.Build[.Revision]] (e.g. 1.0.0 or 1.0.0.0)."
    }
    $nums = @()
    foreach ($p in $parts) {
        $n = 0
        if (-not [int]::TryParse($p, [ref]$n) -or $n -lt 0 -or $n -gt 65535) {
            throw "Invalid numeric version component '$p' in '$raw'."
        }
        $nums += $n
    }
    while ($nums.Count -lt 4) { $nums += 0 }
    return ($nums -join '.')
}

$displayVersion = if ([string]::IsNullOrWhiteSpace($Version)) { "1.0.0" } else { $Version.Trim().TrimStart('v', 'V') }
$msixVersion = if ([string]::IsNullOrWhiteSpace($Version)) { "" } else { Normalize-MsixVersion $Version }
$archLower = $Platform.ToLowerInvariant()

if (-not $SkipLibmpvFetch -and $Platform -eq "x64") {
    & (Join-Path $PSScriptRoot "fetch-libmpv.ps1")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$originalManifestBytes = $null
$manifestModified = $false

try {
    if (-not $Unpackaged -and (-not [string]::IsNullOrWhiteSpace($msixVersion) -or -not [string]::IsNullOrWhiteSpace($Publisher))) {
        $originalManifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
        [xml]$xml = Get-Content -Path $manifestPath -Raw -Encoding UTF8
        $ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
        $ns.AddNamespace("m", "http://schemas.microsoft.com/appx/manifest/foundation/windows10")
        $identity = $xml.SelectSingleNode("/m:Package/m:Identity", $ns)
        if (-not $identity) {
            throw "Could not find <Identity> node in $manifestPath"
        }

        if (-not [string]::IsNullOrWhiteSpace($msixVersion)) {
            Write-Host "[build] Setting MSIX Identity Version -> $msixVersion"
            $identity.SetAttribute("Version", $msixVersion)
        }
        if (-not [string]::IsNullOrWhiteSpace($Publisher)) {
            Write-Host "[build] Setting MSIX Identity Publisher -> $Publisher"
            $identity.SetAttribute("Publisher", $Publisher)
        }

        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        $writerSettings = New-Object System.Xml.XmlWriterSettings
        $writerSettings.Encoding = $utf8NoBom
        $writerSettings.Indent = $true
        $writerSettings.OmitXmlDeclaration = $false
        $sw = New-Object System.IO.StreamWriter($manifestPath, $false, $utf8NoBom)
        try {
            $xw = [System.Xml.XmlWriter]::Create($sw, $writerSettings)
            try { $xml.Save($xw) } finally { $xw.Dispose() }
        } finally {
            $sw.Dispose()
        }
        $manifestModified = $true
    }

    $versionArgs = @()
    if (-not [string]::IsNullOrWhiteSpace($msixVersion)) {
        $versionArgs += "-p:Version=$displayVersion"
        $versionArgs += "-p:AssemblyVersion=$msixVersion"
        $versionArgs += "-p:FileVersion=$msixVersion"
    }

    if ($Unpackaged) {
        $outDir = Join-Path $repoRoot "dist\Spindle-win-$archLower-portable"
        if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
        Write-Host "[build] Publishing unpackaged portable build to $outDir ..."
        $publishArgs = @(
            "publish", $appProj,
            "-c", $Configuration,
            "-p:Platform=$Platform",
            "-p:RuntimeIdentifier=win-$archLower",
            "-p:WindowsPackageType=None",
            "-p:WindowsAppSDKSelfContained=true",
            "-p:SelfContained=true",
            "-o", $outDir
        ) + $versionArgs

        & dotnet @publishArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        if ($ZipPortable) {
            New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
            $zipPath = Join-Path $releaseDir "Spindle-$displayVersion-win-$archLower-portable.zip"
            if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
            Write-Host "[build] Creating portable zip: $zipPath"
            Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
        }
    } else {
        $pkgDir = Join-Path $repoRoot "dist\msix\"
        if (Test-Path $pkgDir) { Remove-Item -Recurse -Force $pkgDir }
        New-Item -ItemType Directory -Force -Path $pkgDir | Out-Null

        Write-Host "[build] Building unsigned MSIX package to $pkgDir ..."
        $buildArgs = @(
            "build", $appProj,
            "-c", $Configuration,
            "-p:Platform=$Platform",
            "-p:RuntimeIdentifier=win-$archLower",
            "-p:WindowsPackageType=MSIX",
            "-p:GenerateAppxPackageOnBuild=true",
            "-p:AppxPackageSigningEnabled=false",
            "-p:AppxPackageDir=$pkgDir"
        ) + $versionArgs

        & dotnet @buildArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        $msixFile = Get-ChildItem -Path $pkgDir -Recurse -Filter "*.msix" |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if (-not $msixFile) {
            throw "No .msix package was generated under $pkgDir"
        }

        New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
        $stagedMsix = Join-Path $releaseDir "Spindle-$displayVersion-win-$archLower.msix"
        Copy-Item -Path $msixFile.FullName -Destination $stagedMsix -Force
        Write-Host "[build] Staged MSIX: $stagedMsix ($([math]::Round((Get-Item $stagedMsix).Length / 1MB, 2)) MB)"
    }
}
finally {
    if ($manifestModified -and -not $KeepManifestChanges -and $null -ne $originalManifestBytes) {
        [System.IO.File]::WriteAllBytes($manifestPath, $originalManifestBytes)
        Write-Host "[build] Restored $manifestPath"
    }
}

Write-Host "[build] Done!"
