# Sunum için tüm ana ekranların görüntüsünü alır: docs\screenshots\*.png  (önce START.cmd ile sistem çalışıyor olmalı)
# Tarayıcı: bilgisayardaki Chrome / Edge (headless). Gerekli paket .tools\shots altına bir kez kurulur.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$Root = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $Root "logs"
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir "screenshots.log"
Set-Content -Path $log -Value "screenshots $(Get-Date)" -Encoding UTF8
$tools = Join-Path $Root ".tools\shots"
if (-not (Test-Path (Join-Path $tools "node_modules\playwright-core"))) {
    New-Item -ItemType Directory -Force -Path $tools | Out-Null
    Add-Content -Path $log -Value "playwright-core kuruluyor..." -Encoding UTF8
    & npm install --prefix $tools playwright-core@1.48.2 --no-audit --no-fund 2>&1 | ForEach-Object { [string]$_ } | Add-Content -Path $log -Encoding UTF8
}
& node (Join-Path $PSScriptRoot "screenshots.cjs") 2>&1 | ForEach-Object { [string]$_ } | Tee-Object -FilePath $log -Append
Add-Content -Path $log -Value "EXIT $LASTEXITCODE" -Encoding UTF8
