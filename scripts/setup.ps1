# Developer Intelligence Platform - Windows kurulum betiği
# Gerekli araçları winget ile kurar, bağımlılıkları indirir ve demo repoyu oluşturur.
# Çalıştırma: proje klasöründe  "SETUP.cmd"  dosyasına çift tıklayın.

$ErrorActionPreference = "Continue"
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

function Step($msg) { Write-Host "`n=== $msg ===" -ForegroundColor Cyan }
function Ok($msg)   { Write-Host "  [OK] $msg" -ForegroundColor Green }
function Warn($msg) { Write-Host "  [!]  $msg" -ForegroundColor Yellow }

function Refresh-Path {
    $env:Path = [System.Environment]::GetEnvironmentVariable("Path", "Machine") + ";" +
                [System.Environment]::GetEnvironmentVariable("Path", "User")
}

function Ensure-Winget($id, $name, $check) {
    if (& $check) { Ok "$name zaten kurulu"; return }
    Write-Host "  $name kuruluyor ($id)..."
    winget install --id $id -e --silent --accept-package-agreements --accept-source-agreements
    Refresh-Path
    if (& $check) { Ok "$name kuruldu" } else { Warn "$name kurulumu doğrulanamadı; terminali kapatıp SETUP.cmd'yi tekrar çalıştırın." }
}

Step "1/6 winget kontrolü"
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    Warn "winget bulunamadı. Microsoft Store'dan 'App Installer' kurun ve tekrar deneyin."
    Read-Host "Çıkmak için Enter"; exit 1
}
Ok "winget hazır"

Step "2/6 Araçlar"
Ensure-Winget "Microsoft.DotNet.SDK.8" ".NET 8 SDK" { (Get-Command dotnet -ErrorAction SilentlyContinue) -and ((dotnet --list-sdks) -match "^8\.") }
Ensure-Winget "OpenJS.NodeJS.LTS"      "Node.js LTS" { Get-Command node -ErrorAction SilentlyContinue }
Ensure-Winget "Python.Python.3.12"     "Python 3.12" { (Get-Command python -ErrorAction SilentlyContinue) -and ((python --version 2>&1) -match "Python 3\.(1[0-9])") }
Ensure-Winget "Git.Git"                "Git"         { Get-Command git -ErrorAction SilentlyContinue }
Ensure-Winget "Docker.DockerDesktop"   "Docker Desktop" { Get-Command docker -ErrorAction SilentlyContinue }

Step "3/6 VS Code eklentileri"
if (Get-Command code -ErrorAction SilentlyContinue) {
    foreach ($ext in @("ms-dotnettools.csdevkit", "ms-python.python", "ms-azuretools.vscode-docker", "dbaeumer.vscode-eslint")) {
        code --install-extension $ext --force | Out-Null
        Ok $ext
    }
} else { Warn "VS Code 'code' komutu bulunamadı; eklentileri VS Code içinden kurun (önerilenler otomatik gösterilir)." }

Step "4/6 Analiz servisi (Python venv + paketler)"
Push-Location "$Root\analysis-service"
if (-not (Test-Path ".venv")) { python -m venv .venv }
& ".\.venv\Scripts\python.exe" -m pip install --upgrade pip -q
& ".\.venv\Scripts\python.exe" -m pip install -r requirements.txt -q
& ".\.venv\Scripts\python.exe" -m unittest discover -s tests -t .
Pop-Location

Step "5/6 Backend (.NET restore + build + test) ve Frontend (npm install)"
Push-Location "$Root\backend"
dotnet restore
dotnet build --no-restore
dotnet test --no-build
Pop-Location
Push-Location "$Root\frontend"
npm install
Pop-Location

Step "6/6 Demo repo"
python "$Root\samples\make_demo_repo.py"

Write-Host "`nKurulum tamamlandı." -ForegroundColor Green
Write-Host "Docker Desktop'ı bir kez açıp çalıştığından emin olun (ilk kurulumda bilgisayarı yeniden başlatmak gerekebilir)."
Write-Host "Ardından projeyi başlatmak için START.cmd dosyasına çift tıklayın."
Read-Host "`nKapatmak için Enter"
