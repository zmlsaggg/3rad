$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Runtime = Join-Path $Root "runtime"
$DesktopRuntime = Join-Path $Runtime "windowsdesktop-runtime-10.0.16-win-x64.exe"
$WebViewRuntime = Join-Path $Runtime "MicrosoftEdgeWebView2Setup.exe"
$Browser = Join-Path $Root "3rad.exe"

if (-not (Test-Path $DesktopRuntime)) {
    throw "Не найден .NET Desktop Runtime installer: $DesktopRuntime"
}
if (-not (Test-Path $WebViewRuntime)) {
    throw "Не найден WebView2 Runtime installer: $WebViewRuntime"
}
if (-not (Test-Path $Browser)) {
    throw "Не найден 3rad.exe. Распакуйте весь архив, не запускайте скрипт из ZIP."
}

Write-Host "Установка .NET 10 Desktop Runtime..."
Start-Process -FilePath $DesktopRuntime -ArgumentList @("/install", "/quiet", "/norestart") -Wait

Write-Host "Установка Microsoft Edge WebView2 Runtime..."
Start-Process -FilePath $WebViewRuntime -ArgumentList @("/silent", "/install") -Wait

Write-Host "Запуск 3rad..."
Start-Process -FilePath $Browser -WorkingDirectory $Root
