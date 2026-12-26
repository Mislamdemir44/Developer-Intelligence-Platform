# Tam doğrulama turu: testler + derleme -> servisleri başlat -> demo verisi -> gerçek repo analizi -> sağlık/duman testi
$s = $PSScriptRoot
$logs = Join-Path (Split-Path -Parent $s) "logs"
& "$s\verify.ps1"
& "$s\start.ps1" -NoBrowser
& "$s\demo.ps1"
& "$s\analyze-repo.ps1"
& "$s\check.ps1"

# Özet rapor: logs\test-report.txt
$report = Join-Path $logs "test-report.txt"
$lines = @("DIP doğrulama raporu - $(Get-Date -Format 'yyyy-MM-dd HH:mm')", "")
$lines += "[Derleme ve birim testleri]"
$lines += (Get-Content (Join-Path $logs "verify.log") -ErrorAction SilentlyContinue | Where-Object { $_ -match "EXIT|Ge.ti|^Ran |Toplam test|Ba.ar.s.z:|Failed" })
$lines += "", "[Demo analizi]"
$lines += (Get-Content (Join-Path $logs "demo.log") -ErrorAction SilentlyContinue | Where-Object { $_ -match "^run durumu|^i.g.r.|^sarif" })
$lines += "", "[Sağlık ve API duman testi]"
$lines += (Get-Content (Join-Path $logs "check.log") -ErrorAction SilentlyContinue | Where-Object { $_ -match "^(OK|FAIL)|ÖZET" })
Set-Content -Path $report -Value $lines -Encoding UTF8
Write-Host ""
Write-Host "Rapor: $report"
