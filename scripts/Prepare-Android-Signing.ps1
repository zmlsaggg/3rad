$ErrorActionPreference = "Stop"

$encoded = [Environment]::GetEnvironmentVariable("ANDROID_KEYSTORE_BASE64")
$storePassword = [Environment]::GetEnvironmentVariable("ANDROID_KEYSTORE_PASSWORD")
$keyAlias = [Environment]::GetEnvironmentVariable("ANDROID_KEY_ALIAS")
$keyPassword = [Environment]::GetEnvironmentVariable("ANDROID_KEY_PASSWORD")

$values = @($encoded, $storePassword, $keyAlias, $keyPassword)
$present = @($values | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count

if ($present -eq 0) {
    Write-Host "Android release keystore not configured; producing an unsigned/debug-signed preview APK."
    exit 0
}
if ($present -ne 4) {
    throw "Configure all four secrets: ANDROID_KEYSTORE_BASE64, ANDROID_KEYSTORE_PASSWORD, ANDROID_KEY_ALIAS, ANDROID_KEY_PASSWORD."
}

$path = Join-Path $PWD "3rad-release.keystore"
[System.IO.File]::WriteAllBytes($path, [Convert]::FromBase64String($encoded))
@(
    "ANDROID_KEYSTORE_PATH=$path",
    "ANDROID_KEYSTORE_PASSWORD=$storePassword",
    "ANDROID_KEY_ALIAS=$keyAlias",
    "ANDROID_KEY_PASSWORD=$keyPassword"
) | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8

Write-Host "Android signing keystore configured. SHA-1 fingerprint for Google Cloud Android OAuth registration:"
& keytool -list -v -keystore $path -alias $keyAlias -storepass $storePassword |
    Select-String -Pattern "SHA1:"
