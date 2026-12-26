# Tüm testleri ve derlemeleri çalıştırır, sonucu logs\verify.log dosyasına yazar.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$env:DOTNET_CLI_UI_LANGUAGE = "tr"
$Root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $Root "logs\verify.log"
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null
Set-Content -Path $out -Value "verify $(Get-Date)" -Encoding UTF8
function W($m) { Add-Content -Path $out -Value $m -Encoding UTF8; Write-Host $m }
function Run($name, $dir, [scriptblock]$cmd) {
    W "=== $name"
    Push-Location $dir
    $o = & $cmd 2>&1 | Out-String
    $code = $LASTEXITCODE
    Pop-Location
    Add-Content -Path $out -Value $o -Encoding UTF8
    W "=== $name EXIT $code"
}
Run "python-tests" "$Root\analysis-service" { .\.venv\Scripts\python.exe -m unittest discover -s tests -t . }
Run "dotnet-build" "$Root\backend" { dotnet build -nologo -v q --artifacts-path "$Root\.artifacts" }
Run "dotnet-test"  "$Root\backend" { dotnet test -nologo --no-build -v q --artifacts-path "$Root\.artifacts" --logger "console;verbosity=normal" }
Run "web-build"    "$Root\frontend" { npm run build }
W "done"
