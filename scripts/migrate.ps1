# EF Core migration üretir (yalnızca model değiştiğinde gerekir). Sonuç: logs\migrate.log
param([string]$Name = "")
$Root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $Root "logs\migrate.log"
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null
Set-Content -Path $out -Value "migrate $(Get-Date)" -Encoding UTF8
function W($m) { Add-Content -Path $out -Value $m -Encoding UTF8; Write-Host $m }

# API çalışıyorsa DLL kilitli olur -> durdur
Get-NetTCPConnection -LocalPort 5080 -State Listen -ErrorAction SilentlyContinue | ForEach-Object { taskkill /PID $_.OwningProcess /T /F *> $null; W "API durduruldu (PID $($_.OwningProcess))" }
Start-Sleep 2

$env:Path += ";$env:USERPROFILE\.dotnet\tools"
$tools = dotnet tool list --global 2>&1 | Out-String
if ($tools -notmatch "dotnet-ef") {
    W "dotnet-ef kuruluyor..."
    dotnet tool install --global dotnet-ef --version 8.0.10 2>&1 | Out-String | ForEach-Object { W $_ }
}
Push-Location "$Root\backend"
$migDir = "src\Dip.Api\Data\Migrations"
if (-not $Name) { $Name = if (Test-Path $migDir) { "Update$(Get-Date -Format yyyyMMddHHmmss)" } else { "Initial" } }
W "migration: $Name"
dotnet ef migrations add $Name --project src/Dip.Api --output-dir Data/Migrations 2>&1 | Out-String | ForEach-Object { W $_ }
W "EXIT $LASTEXITCODE"
Pop-Location
W "done"
