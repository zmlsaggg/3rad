# Downloads official Chrome Web Store CRX packages and unpacks them for WebView2.
# Third-party extension code is not committed to this repository.
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$ExtensionRoot = Join-Path $RepoRoot "extensions"
New-Item -ItemType Directory -Force -Path $ExtensionRoot | Out-Null

function Get-CrxPayloadOffset([byte[]] $Bytes) {
    if ($Bytes.Length -lt 12 -or [Text.Encoding]::ASCII.GetString($Bytes, 0, 4) -ne "Cr24") {
        throw "The extension download is not a valid CRX file."
    }

    $version = [BitConverter]::ToUInt32($Bytes, 4)
    if ($version -eq 3) {
        $headerSize = [BitConverter]::ToUInt32($Bytes, 8)
        return [int](12 + $headerSize)
    }

    if ($version -eq 2) {
        if ($Bytes.Length -lt 16) { throw "Invalid CRX2 header." }
        $publicKeyLength = [BitConverter]::ToUInt32($Bytes, 8)
        $signatureLength = [BitConverter]::ToUInt32($Bytes, 12)
        return [int](16 + $publicKeyLength + $signatureLength)
    }

    throw "Unsupported CRX version: $version"
}

function Save-Extension([string] $Id, [string] $Folder) {
    $destination = Join-Path $ExtensionRoot $Folder
    $crxPath = Join-Path $env:TEMP "$Folder.crx"
    $zipPath = Join-Path $env:TEMP "$Folder.zip"

    if (Test-Path $destination) { Remove-Item $destination -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $destination | Out-Null

    $url = "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=159.0.0.0&acceptformat=crx3&x=id%3D$Id%26installsource%3Dondemand%26uc"
    Write-Host "Downloading $Folder ($Id)..."
    Invoke-WebRequest -Uri $url -OutFile $crxPath -MaximumRedirection 10

    $bytes = [IO.File]::ReadAllBytes($crxPath)
    $offset = Get-CrxPayloadOffset $bytes
    if ($offset -ge $bytes.Length) { throw "CRX payload is empty for $Folder." }

    $payload = New-Object byte[] ($bytes.Length - $offset)
    [Array]::Copy($bytes, $offset, $payload, 0, $payload.Length)
    [IO.File]::WriteAllBytes($zipPath, $payload)

    Expand-Archive -LiteralPath $zipPath -DestinationPath $destination -Force
    if (-not (Test-Path (Join-Path $destination "manifest.json"))) {
        throw "The extracted package for $Folder does not contain manifest.json."
    }

    Remove-Item $crxPath, $zipPath -Force -ErrorAction SilentlyContinue
    Write-Host "Installed package files: $destination"
}

Save-Extension "mnjggcdmjocbbbhaepdhchncahnbgone" "sponsorblock"
Save-Extension "ddkjiahejlhfcafbddmgiahcphecmpfh" "ublock-origin-lite"

Write-Host "Extension packages are ready."
