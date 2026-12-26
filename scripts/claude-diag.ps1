# Teşhis: PowerShell'de "claude" neden çalışmıyor? Sonuç: logs\claude-diag.log (hiçbir ayarı değiştirmez)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$Root = Split-Path -Parent $PSScriptRoot
$log = Join-Path $Root "logs\claude-diag.log"
Set-Content -Path $log -Value "claude-diag $(Get-Date)" -Encoding UTF8
function W($m) { Add-Content -Path $log -Value $m -Encoding UTF8 }
W "--- Execution policy"
Get-ExecutionPolicy -List | ForEach-Object { W ("  {0,-14} {1}" -f $_.Scope, $_.ExecutionPolicy) }
W "--- claude komutları (çözümleme sırası)"
Get-Command claude -All -ErrorAction SilentlyContinue | ForEach-Object { W ("  {0,-12} {1}" -f $_.CommandType, $_.Source) }
W "--- Normal PowerShell'de 'claude --version' (bypass olmadan)"
$out = & powershell.exe -NoProfile -Command "claude --version" 2>&1 | Out-String
W ("  " + ($out.Trim() -replace "\r?\n", " | "))
W "--- claude.cmd ile"
$cmd = Join-Path $env:APPDATA "npm\claude.cmd"
if (Test-Path $cmd) { W ("  " + ((& $cmd --version 2>&1) -join " ")) } else { W "  claude.cmd yok" }
W "--- Native kurulum (~/.local/bin/claude.exe)"
W ("  " + (Test-Path (Join-Path $env:USERPROFILE ".local\bin\claude.exe")))
W "--- VS Code kullanıcı ayarları (claude ile ilgili satırlar)"
$settings = Join-Path $env:APPDATA "Code\User\settings.json"
if (Test-Path $settings) { Get-Content $settings | Where-Object { $_ -match "claude|terminal\.integrated\.defaultProfile" } | ForEach-Object { W "  $($_.Trim())" } } else { W "  settings.json yok" }
W "done"
