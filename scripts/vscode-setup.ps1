# VS Code + bu proje için gereken eklentileri kurar ve projeyi VS Code'da açar. Sonuç: logs\vscode-setup.log
# Kaynaklar: VS Code -> Microsoft (winget), eklentiler -> Visual Studio Marketplace.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$Root = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $Root "logs"
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir "vscode-setup.log"
Set-Content -Path $log -Value "vscode-setup $(Get-Date)" -Encoding UTF8
function W($m) { Add-Content -Path $log -Value $m -Encoding UTF8; Write-Host $m }

function Find-Code {
    $cmd = Get-Command code.cmd -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($p in @("$env:LOCALAPPDATA\Programs\Microsoft VS Code\bin\code.cmd", "$env:ProgramFiles\Microsoft VS Code\bin\code.cmd",
                     "${env:ProgramFiles(x86)}\Microsoft VS Code\bin\code.cmd")) {
        if ($p -and (Test-Path $p)) { return $p }
    }
    return $null
}

# 1) VS Code
$code = Find-Code
if ($code) {
    W "VS Code bulundu: $code"
} else {
    W "VS Code bulunamadı; winget ile kuruluyor (Microsoft.VisualStudioCode)..."
    $winget = Get-Command winget -ErrorAction SilentlyContinue
    if (-not $winget) { W "HATA: winget yok. VS Code'u https://code.visualstudio.com adresinden kurup bu betiği tekrar çalıştırın."; W "done"; exit 1 }
    winget install -e --id Microsoft.VisualStudioCode --scope user --silent --accept-package-agreements --accept-source-agreements 2>&1 | ForEach-Object { W "  $_" }
    $code = Find-Code
    if (-not $code) { W "HATA: VS Code kurulumu doğrulanamadı."; W "done"; exit 1 }
    W "VS Code kuruldu: $code"
}
W ("Sürüm: " + ((& $code --version 2>$null | Select-Object -First 1) -join ""))

# 2) Eklentiler (.vscode/extensions.json ile aynı liste)
$extensions = @(
    @{ Id = "anthropic.claude-code";        Name = "Claude Code for VS Code (Anthropic)" },
    @{ Id = "ms-dotnettools.csdevkit";      Name = "C# Dev Kit (Microsoft)" },
    @{ Id = "ms-dotnettools.csharp";        Name = "C# (Microsoft)" },
    @{ Id = "ms-python.python";             Name = "Python (Microsoft)" },
    @{ Id = "ms-python.vscode-pylance";     Name = "Pylance (Microsoft)" },
    @{ Id = "ms-azuretools.vscode-docker";  Name = "Docker (Microsoft)" },
    @{ Id = "ms-ossdata.vscode-pgsql";      Name = "PostgreSQL (Microsoft)" },
    @{ Id = "dbaeumer.vscode-eslint";       Name = "ESLint" },
    @{ Id = "EditorConfig.EditorConfig";    Name = "EditorConfig" },
    @{ Id = "eamodio.gitlens";              Name = "GitLens" },
    @{ Id = "humao.rest-client";            Name = "REST Client" }
)
$installed = (& $code --list-extensions 2>$null) | ForEach-Object { $_.ToLowerInvariant() }
$ok = 0; $fail = 0
foreach ($e in $extensions) {
    if ($installed -contains $e.Id.ToLowerInvariant()) { W "OK    $($e.Name) — zaten kurulu"; $ok++; continue }
    $out = & $code --install-extension $e.Id --force 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0 -and $out -notmatch "Failed|not found") { W "OK    $($e.Name) — kuruldu"; $ok++ }
    else { W "FAIL  $($e.Name) — $($out.Trim() -replace '\s+', ' ')"; $fail++ }
}
W "ÖZET: $ok eklenti hazır, $fail başarısız"

# 3) Projeyi aç (güncel PATH ile: yeni kurulan araçlar, ör. claude.exe, VS Code terminalinde bulunsun)
$env:Path = [Environment]::GetEnvironmentVariable("Path", "User") + ";" + [Environment]::GetEnvironmentVariable("Path", "Machine")
& $code $Root
W "Proje VS Code'da açıldı: $Root"
W "done"
