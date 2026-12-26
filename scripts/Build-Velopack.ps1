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

# Network steps (tool install, previous feed download) are retried: a transient GitHub/NuGet
# failure must not fail the whole release build.
function Invoke-NativeWithRetry([string] $Executable, [string[]] $Arguments, [string] $FailureMessage, [int] $Attempts = 3) {
    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        try {
            Invoke-Native $Executable $Arguments $FailureMessage
            return
        }
        catch {
            if ($attempt -eq $Attempts) { throw }
            Write-Host "$FailureMessage (attempt $attempt of $Attempts); retrying in 15 seconds."
            Start-Sleep -Seconds 15
        }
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
Invoke-NativeWithRetry "dotnet" @(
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
    Invoke-NativeWithRetry $vpk $downloadArgs "Downloading the previous Velopack release failed"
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
# Optional Authenticode signing. Set WINDOWS_SIGNING_PFX_BASE64 (and the password) in GitHub secrets.
# Without them the package is unsigned, which Chrome and SmartScreen may flag as unknown.
$signingPfxPath = $null
$signingEnabled = -not [string]::IsNullOrWhiteSpace($env:WINDOWS_SIGNING_PFX_BASE64)
if ($signingEnabled) {
    $signingPfxPath = Join-Path ([System.IO.Path]::GetTempPath()) "3rad-signing-$([guid]::NewGuid().ToString('N')).pfx"
    [System.IO.File]::WriteAllBytes($signingPfxPath, [Convert]::FromBase64String($env:WINDOWS_SIGNING_PFX_BASE64))
    $timestampUrl = if ([string]::IsNullOrWhiteSpace($env:WINDOWS_SIGNING_TIMESTAMP_URL)) { "http://timestamp.digicert.com" } else { $env:WINDOWS_SIGNING_TIMESTAMP_URL }
    $signParams = "/f `"$signingPfxPath`" /p `"$($env:WINDOWS_SIGNING_PFX_PASSWORD)`" /fd sha256 /tr $timestampUrl /td sha256"
    $packArgs += @("--signParams", $signParams)
    Write-Host "Authenticode signing enabled."
}
else {
    Write-Host "Authenticode signing not configured; building an unsigned package."
}

try {
    Invoke-Native $vpk $packArgs "Velopack packaging failed"
}
finally {
    if ($signingPfxPath -and (Test-Path $signingPfxPath)) { Remove-Item -LiteralPath $signingPfxPath -Force }
}

if ($signingEnabled) {
    foreach ($signedFile in @(Get-ChildItem -LiteralPath $outputPath -Filter "*-win-Setup.exe" -File) + @(Get-ChildItem -LiteralPath $publishPath -Filter "3rad.exe" -File)) {
        $signature = Get-AuthenticodeSignature -LiteralPath $signedFile.FullName
        if ($signature.Status -ne "Valid") {
            throw "Signature check failed for $($signedFile.Name): $($signature.Status)"
        }
        Write-Host "Signed and verified: $($signedFile.Name)"
    }
}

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
