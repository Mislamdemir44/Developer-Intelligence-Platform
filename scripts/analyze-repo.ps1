# Gerçek bir git reposunu uçtan uca analiz eder: repo ekle -> analiz -> yazarları çalışan yap -> tekrar analiz -> özet.
# Kullanım: powershell -File scripts\analyze-repo.ps1 -Url https://github.com/org/repo.git -Name repo
param(
    [string]$Url = "https://github.com/dotnet-architecture/eShopOnWeb.git",
    [string]$Name = "eShopOnWeb",
    [int]$MinCommits = 3,
    [switch]$KeepImported
)
$Root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $Root "logs\analyze-$Name.log"
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null
Set-Content -Path $out -Value "analyze $Name $(Get-Date)" -Encoding UTF8
function W($m) { Add-Content -Path $out -Value $m -Encoding UTF8; Write-Host $m }
$api = "http://127.0.0.1:5080/api"
$login = Invoke-RestMethod -Method Post -Uri "$api/auth/login" -ContentType "application/json" -Body '{"email":"admin@dip.local","password":"Admin123!"}'
$h = @{ Authorization = "Bearer $($login.token)" }
function Post($path, $obj) {
    [byte[]]$body = $null
    if ($obj) { $body = [Text.Encoding]::UTF8.GetBytes(($obj | ConvertTo-Json -Depth 5)) }
    try { return Invoke-RestMethod -Method Post -Uri "$api$path" -Headers $h -ContentType "application/json; charset=utf-8" -Body $body }
    catch {
        $detail = $_.ErrorDetails.Message
        if (-not $detail -and $_.Exception.Response) { try { $detail = (New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())).ReadToEnd() } catch {} }
        W "POST $path -> $($_.Exception.Message) $detail"; if ($body) { W "   body: $([Text.Encoding]::UTF8.GetString($body))" }; return $null
    }
}
function RunAnalysis($repoId) {
    $q = Post "/repositories/$repoId/analyze" $null
    if (-not $q) { return $null }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    do { Start-Sleep 5; $run = Invoke-RestMethod -Uri "$api/analysis-runs/$($q.runId)" -Headers $h } while ($run.status -in "Queued", "Running" -and $sw.Elapsed.TotalMinutes -lt 30)
    W ("run {0}: {1} in {2:0}s commits={3} files={4} lines={5} authors={6} assessments={7} {8}" -f $run.id, $run.status, $sw.Elapsed.TotalSeconds, $run.commits, $run.files, $run.lines, $run.authors, $run.assessmentsCreated, $run.error)
    return $run
}

if (-not $KeepImported) {
    # önceki denemelerde git'ten içe aktarılan çalışanları temizle
    foreach ($e in (Invoke-RestMethod -Uri "$api/employees" -Headers $h) | Where-Object { $_.position -in "(git'ten içe aktarıldı)", "Dış katkıcı (anonim)" }) {
        Invoke-RestMethod -Method Delete -Uri "$api/employees/$($e.id)" -Headers $h | Out-Null
    }
}
$repo = (Invoke-RestMethod -Uri "$api/repositories" -Headers $h) | Where-Object { $_.name -eq $Name } | Select-Object -First 1
$repoId = if ($repo) { $repo.id } else { (Post "/repositories" @{ name = $Name; url = $Url; localPath = $null; branch = $null; anonymizeAuthors = $true }).id }
W "repo id $repoId"
# Açık kaynak repo: şirket dışı geliştiriciler takma adla gösterilir (gerçek ad / e-posta hiçbir ekranda yer almaz)
if ($repo -and -not $repo.anonymizeAuthors) {
    try {
        $p = Invoke-RestMethod -Method Put -Uri "$api/repositories/$repoId/privacy" -Headers $h -ContentType "application/json" -Body '{"anonymizeAuthors":true}'
        W "anonimleştirildi: $($p.employees) kişi"
    } catch { W "anonimleştirme FAIL $($_.Exception.Message)" }
}
$run = RunAnalysis $repoId
if ($run -and $run.status -eq "Completed") {
    $imp = Post "/analysis-runs/$($run.id)/import-authors?minCommits=$MinCommits" $null
    W "içe aktarılan yazar: $($imp.created), bağlanan ek e-posta: $($imp.linkedEmails)"
    if ($imp.created -gt 0) { $run = RunAnalysis $repoId }
}

$emps = Invoke-RestMethod -Uri "$api/employees" -Headers $h
$rules = @{}
$samples = @{}
foreach ($e in $emps | Where-Object { $_.latest }) {
    $a = Invoke-RestMethod -Uri "$api/assessments/$($e.latest.id)" -Headers $h
    if ($a.repository -ne $Name) { continue }
    $skills = ($a.skills | ForEach-Object { "$($_.skill)=$(if ($_.score -ne $null) { $_.score } else { '-' })" }) -join " "
    W ("{0} | prod={1} test={2} | kalite={3} uyum={4} ai={5} aiKodu={6} elle={7} | {8}" -f $e.fullName, $a.productionLines, $a.testLines, $a.codeQualityScore, $a.benchmark.fit, $a.ai.usageRatio, $a.ai.comparison.aiScore, $a.ai.comparison.humanScore, $skills)
    W ("   diller={0} platform={1} benchmark={2}" -f ($a.languages | ConvertTo-Json -Compress), ($a.frameworks | ConvertTo-Json -Compress), $a.benchmark.name)
    foreach ($ev in $a.evidence) {
        $k = "$($ev.ruleId) $($ev.rule)"; $rules[$k] = 1 + [int]$rules[$k]
        if (-not $ev.isPositive) {
            if (-not $samples.ContainsKey($ev.ruleId)) { $samples[$ev.ruleId] = New-Object System.Collections.ArrayList }
            if ($samples[$ev.ruleId].Count -lt 6) { [void]$samples[$ev.ruleId].Add("$($ev.filePath):$($ev.line) | $($ev.snippet)") }
        }
    }
}
try {
    $i = (Invoke-RestMethod -Uri "$api/repositories/$repoId/insights" -Headers $h).insights
    W ("--- içgörü: sağlık={0} sağlıklıPay=%{1} busFactor={2} bilgiAdası={3} sahipsiz={4} satır={5}" -f $i.averageHealth, $i.healthyShare, $i.busFactor, $i.knowledgeIslands, $i.orphanShare, $i.totalLines)
    foreach ($f in @($i.hotspots | Select-Object -First 6)) { W ("   hotspot {0} sağlık={1} değişiklik={2} kişi={3} bulgu={4} cc={5} skor={6}" -f $f.path, $f.health, $f.changes, $f.authors, $f.findings, $f.maxComplexity, $f.hotspotScore) }
    foreach ($f in @($i.knowledgeRisks | Select-Object -First 4)) { W ("   bilgi-riski {0} sahibi={1} pay={2} çalışan={3}" -f $f.path, $f.topOwner, $f.topOwnerShare, $f.topOwnerIsEmployee) }
    foreach ($c in @($i.churn | Select-Object -First 6)) { W ("   churn {0}: eklenen={1} churn={2} ai={3} elle={4}" -f $c.name, $c.codeLinesAdded, $c.churnRate, $c.aiChurnRate, $c.humanChurnRate) }
} catch { W "içgörü FAIL: $($_.Exception.Message)" }
W "--- kural dağılımı (kanıt sayısı)"
$rules.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { W ("{0,5}  {1}" -f $_.Value, $_.Key) }
W "--- örnek bulgular"
foreach ($k in ($samples.Keys | Sort-Object)) { W "[$k]"; foreach ($x in $samples[$k]) { W "   $x" } }
W "done"
