param([switch]$NoBrowser)
# Tüm servisleri ayrı pencerelerde başlatır (geliştirme modu).
$ErrorActionPreference = "Continue"
$Root = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $Root "logs"
$repoDir = Join-Path $Root ".repos"
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$status = Join-Path $logDir "start-status.log"
function Log($m) { $line = "$(Get-Date -Format 'HH:mm:ss') $m"; Write-Host $line -ForegroundColor Cyan; Add-Content -Path $status -Value $line -Encoding UTF8 }
Set-Content -Path $status -Value "" -Encoding UTF8

# 1) Eski süreçleri kapat (portlar: 8000 analiz, 5080 API, 5173 web)
# önceki çalıştırmalardan kalan servis pencerelerini kapat (pencereler -NoExit ile açık kalır ve birikir)
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like "*WindowTitle='DIP *" -and $_.ProcessId -ne $PID } |
    ForEach-Object { Log "Eski servis penceresi kapatılıyor (PID $($_.ProcessId))"; taskkill /PID $_.ProcessId /T /F *> $null }
# eski analiz servisi python süreçlerini kapat
Get-Process python, pythonw -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "*DeveloperIntelligencePlatform*" } | ForEach-Object { Log "Eski python süreci kapatılıyor (PID $($_.Id))"; taskkill /PID $_.Id /T /F *> $null }
foreach ($port in 8001, 5080, 5173) {
    $conns = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
    foreach ($c in $conns) {
        Log "Port $port kullanan süreç kapatılıyor (PID $($c.OwningProcess))"
        taskkill /PID $c.OwningProcess /T /F *> $null
    }
}

# 2) Docker hazır mı?
docker info *> $null
if ($LASTEXITCODE -ne 0) {
    Log "Docker Desktop başlatılıyor..."
    $dd = "C:\Program Files\Docker\Docker\Docker Desktop.exe"
    if (Test-Path $dd) { Start-Process $dd }
    for ($i = 0; $i -lt 60; $i++) { Start-Sleep 3; docker info *> $null; if ($LASTEXITCODE -eq 0) { break } }
}
docker info *> $null
if ($LASTEXITCODE -ne 0) { Log "HATA: Docker çalışmıyor."; Read-Host "Kapatmak için Enter"; exit 1 }
Log "Docker hazır"

# 3) Servisler arası gizli anahtar (yalnızca bu makinede, .secrets klasöründe; git'e girmez)
$secretDir = Join-Path $Root ".secrets"
New-Item -ItemType Directory -Force -Path $secretDir | Out-Null
$keyFile = Join-Path $secretDir "service.key"
if (-not (Test-Path $keyFile) -or (Get-Item $keyFile).Length -lt 24) {
    $bytes = New-Object byte[] 36
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    Set-Content -Path $keyFile -Value ([Convert]::ToBase64String($bytes)) -NoNewline -Encoding ASCII
    Log "Analiz servisi için yeni gizli anahtar oluşturuldu"
}
# anahtar dosyasını yalnızca geçerli kullanıcı okuyabilsin
try { icacls $keyFile /inheritance:r /grant:r "$($env:USERNAME):(R,W)" *> $null } catch {}
$localRoots = "$Root\samples\repos;$repoDir"

# 4) PostgreSQL
# docker-compose.yml tüm servislerin gizli değerlerini zorunlu tutar (üretim güvenliği). Yerelde yalnızca 'db' başlatıldığı
# için diğer değişkenlere bu süreç içinde geçici, rastgele değerler verilir; hiçbir yere yazılmaz.
function RandomSecret { $b = New-Object byte[] 36; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b) }
if (-not $env:DIP_SERVICE_KEY) { $env:DIP_SERVICE_KEY = (Get-Content $keyFile -Raw).Trim() }
if (-not $env:DIP_JWT_KEY) { $env:DIP_JWT_KEY = RandomSecret }
if (-not $env:DIP_ADMIN_PASSWORD) { $env:DIP_ADMIN_PASSWORD = "Aa1!" + (RandomSecret) }
Push-Location $Root
docker compose up -d db 2>&1 | ForEach-Object { Add-Content -Path $status -Value $_ -Encoding UTF8 }
$ready = $false
for ($i = 0; $i -lt 60; $i++) {
    docker compose exec -T db pg_isready -U dip -d dip *> $null
    if ($LASTEXITCODE -eq 0) { $ready = $true; break }
    Start-Sleep 2
}
Pop-Location
if (-not $ready) { Log "HATA: PostgreSQL hazır olmadı."; Read-Host "Kapatmak için Enter"; exit 1 }
Log "PostgreSQL hazır"

# 5) Servisler
Start-Process powershell -ArgumentList "-NoExit", "-Command", "`$host.UI.RawUI.WindowTitle='DIP analiz servisi'; cd '$Root\analysis-service'; `$env:DIP_REPO_DIR='$repoDir'; `$env:DIP_SERVICE_KEY_FILE='$keyFile'; `$env:DIP_LOCAL_ROOTS='$localRoots'; .\.venv\Scripts\python.exe -m uvicorn app.main:app --host 127.0.0.1 --port 8001 --no-server-header 2>&1 | ForEach-Object { [string]`$_ } | Tee-Object -FilePath '$logDir\analysis.log'"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "`$host.UI.RawUI.WindowTitle='DIP API'; cd '$Root\backend'; `$env:AnalysisService__BaseUrl='http://127.0.0.1:8001'; `$env:AnalysisService__ServiceKeyFile='$keyFile'; dotnet run --project src/Dip.Api --launch-profile Dip.Api 2>&1 | ForEach-Object { [string]`$_ } | Tee-Object -FilePath '$logDir\api-console.log'"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "`$host.UI.RawUI.WindowTitle='DIP web'; cd '$Root\frontend'; npm run dev 2>&1 | ForEach-Object { [string]`$_ } | Tee-Object -FilePath '$logDir\web.log'"
Log "Servis pencereleri açıldı, API bekleniyor..."

# 6) API hazır olana kadar bekle
$apiOk = $false
for ($i = 0; $i -lt 90; $i++) {
    try { $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 3 "http://127.0.0.1:5080/health"; if ($r.StatusCode -eq 200) { $apiOk = $true; break } } catch {}
    Start-Sleep 2
}
if ($apiOk) { Log "API hazır" } else { Log "UYARI: API 3 dakikada yanıt vermedi, 'DIP API' penceresine bakın." }
try { $w = Invoke-WebRequest -UseBasicParsing -TimeoutSec 5 "http://localhost:5173/"; Log "Web hazır ($($w.StatusCode))" } catch { Log "UYARI: Web yanıt vermedi" }
try { $a = Invoke-WebRequest -UseBasicParsing -TimeoutSec 5 "http://127.0.0.1:8001/health"; Log "Analiz servisi hazır ($($a.StatusCode))" } catch { Log "UYARI: Analiz servisi yanıt vermedi" }

if (-not $NoBrowser) { Start-Process "http://localhost:5173" }
Log "Tarayıcı açıldı. Giriş: admin@dip.local / Admin123!"
Write-Host "Demo repo yolu: $Root\samples\repos\demo-shop"
