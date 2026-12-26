# PostgreSQL veritabanının yedeğini alır: backups\dip-<tarih>.dump (pg_dump custom format). Son 14 yedek saklanır.
# Geri yükleme (DİKKAT: mevcut veriyi değiştirir) README'deki "Yedekleme" bölümünde.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$Root = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $Root "logs"
$dir = Join-Path $Root "backups"
New-Item -ItemType Directory -Force -Path $dir, $logDir | Out-Null
$log = Join-Path $logDir "backup.log"
function W($m) { $line = "$(Get-Date -Format 'HH:mm:ss') $m"; Add-Content -Path $log -Value $line -Encoding UTF8; Write-Host $line }

$container = docker ps -q --filter "label=com.docker.compose.service=db" --filter "label=com.docker.compose.project=developerintelligenceplatform" | Select-Object -First 1
if (-not $container) { W "HATA: veritabanı container'ı çalışmıyor (önce START.cmd)."; exit 1 }

$name = "dip-$(Get-Date -Format 'yyyyMMdd-HHmmss').dump"
docker exec $container pg_dump -U dip -d dip -Fc -f "/tmp/$name" 2>&1 | ForEach-Object { W $_ }
if ($LASTEXITCODE -ne 0) { W "HATA: pg_dump başarısız (çıkış kodu $LASTEXITCODE)."; exit 1 }
docker cp "${container}:/tmp/$name" (Join-Path $dir $name) | Out-Null
docker exec $container rm -f "/tmp/$name" | Out-Null
$file = Get-Item (Join-Path $dir $name) -ErrorAction SilentlyContinue
if (-not $file -or $file.Length -eq 0) { W "HATA: yedek dosyası oluşmadı."; exit 1 }
W "Yedek alındı: backups\$name ($([math]::Round($file.Length / 1KB)) KB)"

# eski yedekler: en yeni 14 dosya kalır
Get-ChildItem $dir -Filter "dip-*.dump" | Sort-Object LastWriteTime -Descending | Select-Object -Skip 14 | ForEach-Object {
    Remove-Item $_.FullName; W "Eski yedek silindi: $($_.Name)"
}
W "done"
