# SWAGGER.cmd: API belgesini (Swagger) tarayıcıda açar. Sistem çalışmıyorsa önce başlatır.
$ErrorActionPreference = 'SilentlyContinue'
$Root = Split-Path -Parent $PSScriptRoot
$Health = 'http://127.0.0.1:5080/health'
$SwaggerUrl = 'http://localhost:5080/swagger'
$host.UI.RawUI.WindowTitle = 'DIP Swagger'

function Test-Api {
    try { (Invoke-WebRequest -UseBasicParsing -TimeoutSec 3 $Health).StatusCode -eq 200 } catch { $false }
}

if (-not (Test-Api)) {
    Write-Host 'API çalışmıyor; sistem başlatılıyor (START)...' -ForegroundColor Yellow
    Start-Process powershell -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$Root\scripts\start.ps1`""
    Write-Host 'API hazır olana kadar bekleniyor (en fazla 3 dakika)...'
    $ok = $false
    for ($i = 0; $i -lt 90; $i++) {
        Start-Sleep -Seconds 2
        if (Test-Api) { $ok = $true; break }
        Write-Host '.' -NoNewline
    }
    Write-Host ''
    if (-not $ok) {
        Write-Host 'API 3 dakika içinde açılmadı. logs\api-console.log dosyasına bakın.' -ForegroundColor Red
        Read-Host 'Kapatmak için Enter'
        exit 1
    }
}

Write-Host "Swagger açılıyor: $SwaggerUrl" -ForegroundColor Green
Start-Process $SwaggerUrl
Start-Sleep -Seconds 2
