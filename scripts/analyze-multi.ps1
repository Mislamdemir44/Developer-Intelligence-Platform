# Farklı dillerdeki gerçek açık kaynak projeleri analiz eder (Java/Spring, Kotlin/Android, Python+TypeScript).
# Kullanım: scripts\ANALYZE-MULTI.cmd   (API çalışıyor olmalı: START.cmd)
$Root = Split-Path -Parent $PSScriptRoot
$repos = @(
    @{ Url = "https://github.com/spring-projects/spring-petclinic.git"; Name = "spring-petclinic" },
    @{ Url = "https://github.com/android/sunflower.git"; Name = "sunflower" },
    @{ Url = "https://github.com/fastapi/full-stack-fastapi-template.git"; Name = "fastapi-template" }
)
$first = $true
foreach ($r in $repos) {
    $args = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PSScriptRoot "analyze-repo.ps1"), "-Url", $r.Url, "-Name", $r.Name)
    if (-not $first) { $args += "-KeepImported" }
    & powershell @args
    $first = $false
}
Write-Host "done"
