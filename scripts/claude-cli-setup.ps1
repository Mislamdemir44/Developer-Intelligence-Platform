# Claude Code'un yerel Windows sürümünü (claude.exe) kurar ve PATH'te öne alır.
# Neden: npm sürümü "claude.ps1" betiğidir ve Windows'un varsayılan betik politikası PowerShell'de çalışmasını engeller;
# claude.exe bu politikadan etkilenmez. Windows güvenlik ayarlarına dokunulmaz.
# Kaynak: Anthropic resmi kurulum betiği https://claude.ai/install.ps1 . Sonuç: logs\claude-cli-setup.log
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$Root = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $Root "logs"
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir "claude-cli-setup.log"
Set-Content -Path $log -Value "claude-cli-setup $(Get-Date)" -Encoding UTF8
function W($m) { Add-Content -Path $log -Value $m -Encoding UTF8; Write-Host $m }

$bin = Join-Path $env:USERPROFILE ".local\bin"
$exe = Join-Path $bin "claude.exe"
W ("Git: " + ((git --version 2>$null) -join ""))

# 1) Yerel Windows sürümü
if (Test-Path $exe) {
    W "claude.exe zaten kurulu: $exe"
} else {
    W "claude.exe kuruluyor (https://claude.ai/install.ps1)..."
    try {
        $installer = Invoke-RestMethod -Uri "https://claude.ai/install.ps1" -UseBasicParsing
        & ([scriptblock]::Create($installer)) 2>&1 | ForEach-Object { W "  $_" }
    } catch {
        W "HATA: kurulum betiği indirilemedi/çalıştırılamadı: $($_.Exception.Message)"
    }
    if (-not (Test-Path $exe)) { W "HATA: kurulumdan sonra $exe bulunamadı."; W "done"; exit 1 }
    W "Kuruldu: $exe"
}
W ("Sürüm: " + ((& $exe --version 2>&1) -join " "))

# 2) Kullanıcı PATH'inde ~/.local/bin en başta olsun (npm'deki claude.ps1'den önce bulunsun)
$userPath = [Environment]::GetEnvironmentVariable("Path", "User")
$parts = @($userPath -split ";" | Where-Object { $_ -and $_.TrimEnd('\') -ine $bin })
$newPath = (@($bin) + $parts) -join ";"
if ($newPath -ne $userPath) {
    [Environment]::SetEnvironmentVariable("Path", $newPath, "User")
    W "PATH güncellendi: $bin en başa alındı."
} else {
    W "PATH zaten doğru."
}

# 3) Yeni açılan bir PowerShell'de (varsayılan betik politikasıyla) hangi claude çalışıyor?
$machine = [Environment]::GetEnvironmentVariable("Path", "Machine")
$env:Path = $newPath + ";" + $machine
$env:PSExecutionPolicyPreference = $null
$check = & powershell.exe -NoProfile -Command "(Get-Command claude).Source; claude --version" 2>&1 | Out-String
W ("Yeni PowerShell testi: " + ($check.Trim() -replace "\r?\n", " | "))
W "done"
