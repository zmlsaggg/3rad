param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$')]
    [string] $Version,

    [string] $PublishDirectory = "./artifacts/3rad",
    [string] $OutputDirectory = "./artifacts/velopack",
    [string] $VpkVersion = "1.2.161"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

function Invoke-Native([string] $Executable, [string[]] $Arguments, [string] $FailureMessage) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$FailureMessage (exit code $LASTEXITCODE)."
    }
}

$publishPath = Join-Path $repoRoot $PublishDirectory
$outputPath = Join-Path $repoRoot $OutputDirectory
$toolPath = Join-Path ([System.IO.Path]::GetTempPath()) "3rad-vpk-$VpkVersion"

if (Test-Path $publishPath) { Remove-Item -LiteralPath $publishPath -Recurse -Force }
if (Test-Path $outputPath) { Remove-Item -LiteralPath $outputPath -Recurse -Force }
New-Item -ItemType Directory -Force -Path $publishPath, $outputPath | Out-Null

# Ship .NET 10 with the app so no machine-wide runtime install or UAC is needed.
Invoke-Native "dotnet" @(
    "publish", "./src/3rad/3rad.csproj",
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "-p:Version=$Version",
    "-o", $publishPath
) "dotnet publish failed"

if (Test-Path $toolPath) {
    Remove-Item -LiteralPath $toolPath -Recurse -Force
}
Invoke-Native "dotnet" @(
    "tool", "install", "vpk",
    "--tool-path", $toolPath,
    "--version", $VpkVersion
) "Installing the Velopack CLI failed"

$vpk = Join-Path $toolPath "vpk.exe"
if (-not (Test-Path $vpk)) {
    throw "Velopack CLI was not found at $vpk."
}

# Download the last Velopack feed/packages when present. Previous releases used Inno Setup,
# so the first Velopack release is intentionally a full package.
$repoUrl = "https://github.com/zmlsaggg/3rad"
$latestUrl = "https://api.github.com/repos/zmlsaggg/3rad/releases/latest"
$headers = @{
    "User-Agent" = "3rad-release-builder"
    "X-GitHub-Api-Version" = "2022-11-28"
}
if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
    $headers.Authorization = "Bearer $env:GITHUB_TOKEN"
}

$hasPreviousVelopackRelease = $false
try {
    $latestRelease = Invoke-RestMethod -Uri $latestUrl -Headers $headers
    $hasPreviousVelopackRelease = @($latestRelease.assets | ForEach-Object { $_.name }) -contains "releases.win.json"
}
catch {
    Write-Host "Could not read the previous release feed; creating a full package."
}

if ($hasPreviousVelopackRelease) {
    $downloadArgs = @(
        "download", "github",
        "--repoUrl", $repoUrl,
        "--channel", "win",
        "--outputDir", $outputPath
    )
    if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
        $downloadArgs += @("--token", $env:GITHUB_TOKEN)
    }
    Invoke-Native $vpk $downloadArgs "Downloading the previous Velopack release failed"
}

$packArgs = @(
    "pack",
    "--packId", "zmlsaggg.3rad",
    "--packVersion", $Version,
    "--packDir", $publishPath,
    "--packTitle", "3rad",
    "--packAuthors", "zmlsaggg",
    "--runtime", "win-x64",
    "--channel", "win",
    "--outputDir", $outputPath,
    "--mainExe", "3rad.exe",
    "--icon", (Join-Path $repoRoot "src/3rad/branding/3rad.ico"),
    "--framework", "webview2",
    "--delta", "BestSpeed",
    "--noPortable"
)
Invoke-Native $vpk $packArgs "Velopack packaging failed"

# Keep a stable setup name for downloads and for one-time migration from old Inno builds.
$generatedSetup = Get-ChildItem -LiteralPath $outputPath -Filter "*-win-Setup.exe" -File |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $generatedSetup) {
    throw "Velopack did not create a Windows Setup bundle in $outputPath."
}
$setupPath = Join-Path $outputPath "3rad-Setup.exe"
Move-Item -LiteralPath $generatedSetup -Destination $setupPath -Force

$hash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText(
    "$setupPath.sha256",
    "$hash  3rad-Setup.exe",
    [System.Text.UTF8Encoding]::new($false)
)

# Retained only to let pre-Velopack versions migrate once.
$manifest = [ordered]@{
    version = $Version
    tag = "v$Version"
    sha256 = $hash
} | ConvertTo-Json -Compress

[System.IO.File]::WriteAllText(
    (Join-Path $outputPath "3rad-update.json"),
    $manifest,
    [System.Text.UTF8Encoding]::new($false)
)

if (-not (Test-Path (Join-Path $outputPath "releases.win.json"))) {
    throw "Velopack did not create releases.win.json."
}

Write-Host "Velopack package ready: $setupPath"
Write-Host "Release feed: $(Join-Path $outputPath 'releases.win.json')"
