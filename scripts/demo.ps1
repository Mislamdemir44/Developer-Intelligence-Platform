# Demo verisini yükler: 3 çalışan + demo-shop reposu + analiz.
$Root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $Root "logs\demo.log"
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null
Set-Content -Path $out -Value "demo $(Get-Date)" -Encoding UTF8
function W($m) { Add-Content -Path $out -Value $m -Encoding UTF8; Write-Host $m }
$api = "http://127.0.0.1:5080/api"
# Demo repoyu (Windows'ta) yeniden oluştur
& "$Root\analysis-service\.venv\Scripts\python.exe" "$Root\samples\make_demo_repo.py" 2>&1 | Out-String | ForEach-Object { W $_ }
try {
    $login = Invoke-RestMethod -Method Post -Uri "$api/auth/login" -ContentType "application/json" -Body '{"email":"admin@dip.local","password":"Admin123!"}'
} catch { W "login FAIL: $($_.Exception.Message)"; exit 1 }
$h = @{ Authorization = "Bearer $($login.token)" }
function Post($path, $obj) {
    try { return Invoke-RestMethod -Method Post -Uri "$api$path" -Headers $h -ContentType "application/json; charset=utf-8" -Body ([Text.Encoding]::UTF8.GetBytes(($obj | ConvertTo-Json -Depth 5))) }
    catch { W "POST $path -> $($_.Exception.Message) $($_.ErrorDetails.Message)"; return $null }
}
$teams = Invoke-RestMethod -Uri "$api/departments" -Headers $h
$teamId = $teams[0].teams[0].id
$existing = Invoke-RestMethod -Uri "$api/employees" -Headers $h
foreach ($e in @(
    @{ fullName = "Ahmet Yılmaz"; email = "ahmet@demo.dev"; position = "Senior .NET Developer"; level = "Senior" },
    @{ fullName = "Zeynep Kaya";  email = "zeynep@demo.dev"; position = ".NET Developer"; level = "Mid" },
    @{ fullName = "Can Demir";    email = "can@demo.dev"; position = "Junior Developer"; level = "Junior" },
    @{ fullName = "Elif Şahin";   email = "elif@demo.dev"; position = "Android Developer"; level = "Mid"; specialty = "auto" },
    @{ fullName = "Mert Aydın";   email = "mert@demo.dev"; position = "Python Developer"; level = "Mid"; specialty = "auto" })) {
    if ($existing | Where-Object { $_.email -eq $e.email }) { W "çalışan zaten var: $($e.email)"; continue }
    if (-not $e.specialty) { $e.specialty = "dotnet" }
    $e.teamId = $teamId; $e.gitEmails = ""
    $r = Post "/employees" $e; if ($r) { W "çalışan eklendi: $($e.email)" }
}
# Geliştirici hesapları (AI aracı, editör) ve Rater (EvalOps) değerlendirmesi onayı
function Put($path, $obj) {
    try { return Invoke-RestMethod -Method Put -Uri "$api$path" -Headers $h -ContentType "application/json; charset=utf-8" -Body ([Text.Encoding]::UTF8.GetBytes(($obj | ConvertTo-Json -Depth 5))) }
    catch { W "PUT $path -> $($_.Exception.Message) $($_.ErrorDetails.Message)"; return $null }
}
$accounts = @{
    "ahmet@demo.dev" = @{ aiTool = "claude-code"; editor = "visual-studio" }
    "zeynep@demo.dev" = @{ aiTool = "claude-code"; editor = "jetbrains" }
    "elif@demo.dev" = @{ aiTool = "none"; editor = "android-studio" }
    "mert@demo.dev" = @{ aiTool = "claude-code"; editor = "vscode" }
}
foreach ($row in (Invoke-RestMethod -Uri "$api/employees" -Headers $h)) {
    if (-not $accounts.ContainsKey($row.email)) { continue }
    $acc = $accounts[$row.email]
    $body = @{ fullName = $row.fullName; email = $row.email; gitEmails = $row.gitEmails; position = $row.position; level = $row.level
               specialty = $row.specialty; teamId = $row.teamId; loginPassword = $null
               gitHubUsername = $null; aiTool = $acc.aiTool; aiAccount = $row.email; editor = $acc.editor; editorAccount = $null
               wakaTimeApiKey = $null; aiReviewConsent = $true }
    $null = Put "/employees/$($row.id)" $body
}
W "hesaplar: demo çalışanlarına AI aracı / editör ve Rater (EvalOps) değerlendirmesi onayı tanımlandı"

$repos = Invoke-RestMethod -Uri "$api/repositories" -Headers $h
$repo = $repos | Where-Object { $_.name -eq "demo-shop" } | Select-Object -First 1
if (-not $repo) {
    $r = Post "/repositories" @{ name = "demo-shop"; localPath = (Join-Path $Root "samples\repos\demo-shop"); url = $null; branch = $null }
    $repoId = $r.id; W "repo eklendi: $repoId"
} else { $repoId = $repo.id; W "repo zaten var: $repoId" }
$q = Post "/repositories/$repoId/analyze" @{}
if ($q) {
    $runId = $q.runId; W "analiz kuyruğa alındı: run $runId"
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep 2
        $run = Invoke-RestMethod -Uri "$api/analysis-runs/$runId" -Headers $h
        if ($run.status -in "Completed", "Failed") { break }
    }
    W "run durumu: $($run.status) commits=$($run.commits) files=$($run.files) assessments=$($run.assessmentsCreated) error=$($run.error)"
}
$emps = Invoke-RestMethod -Uri "$api/employees" -Headers $h
foreach ($e in $emps) { W ("{0}: kalite={1} uyum={2} ai={3} bağımlılık={4} aiKodu={5} elle={6}" -f $e.fullName, $e.latest.codeQualityScore, $e.latest.benchmarkFit, $e.latest.aiUsageRatio, $e.latest.aiDependency, $e.latest.aiCodeScore, $e.latest.humanCodeScore)
    if ($e.latest) { $a = Invoke-RestMethod -Uri "$api/assessments/$($e.latest.id)" -Headers $h; W ("   AI: {0}" -f $a.ai.comparison.explanation); W ("   retention={0} aiOwned={1}/{2}" -f $a.ai.retentionRatio, $a.ai.aiOwnedLines, $a.ai.ownedLines)
        W ("   diller={0} platform={1} benchmark={2}" -f ($a.languages | ConvertTo-Json -Compress), ($a.frameworks | ConvertTo-Json -Compress), $a.benchmark.name)
        W ("   skorlar: {0}" -f (($a.skills | ForEach-Object { "$($_.skill)=$($_.score)" }) -join " "))
        W ("   bulgular: {0}" -f ((($a.evidence | Where-Object { -not $_.isPositive } | Group-Object ruleId | ForEach-Object { "$($_.Name)x$($_.Count)" })) -join " ")) } }
# Kaynak kod görüntüleyici uç noktası (uçtan uca kontrol)
$ahmet = $emps | Where-Object { $_.email -eq "ahmet@demo.dev" } | Select-Object -First 1
if ($ahmet.latest) {
    $a = Invoke-RestMethod -Uri "$api/assessments/$($ahmet.latest.id)" -Headers $h
    $ev = $a.evidence | Where-Object { -not $_.isPositive } | Select-Object -First 1
    try {
        $src = Invoke-RestMethod -Uri "$api/assessments/$($ahmet.latest.id)/source?path=$([uri]::EscapeDataString($ev.filePath))" -Headers $h
        W ("kaynak: {0} satır={1} aiSatır={2} çalışanSatır={3} bulgu={4}" -f $src.path, @($src.lines).Count, @($src.lines | Where-Object { $_.isAi }).Count, @($src.lines | Where-Object { $_.isEmployee }).Count, @($src.findings).Count)
        W ("gerekçe örneği ({0}): yoğunluk={1} k={2} ceza kalemleri={3}" -f $a.skills[0].skill, $a.skills[0].density, $a.skills[0].halfScoreDensity, @($a.skills[0].breakdown).Count)
    } catch { W "kaynak FAIL: $($_.Exception.Message) $($_.ErrorDetails.Message)" }
}
# Depo içgörüleri ve SARIF dışa aktarma (uçtan uca kontrol)
try {
    $ins = Invoke-RestMethod -Uri "$api/repositories/$repoId/insights" -Headers $h
    $i = $ins.insights
    W ("içgörü: sağlık={0} sağlıklıPay=%{1} busFactor={2} bilgiAdası={3} sahipsiz={4} satır={5} diller={6}" -f $i.averageHealth, $i.healthyShare, $i.busFactor, $i.knowledgeIslands, $i.orphanShare, $i.totalLines, ($i.languages | ConvertTo-Json -Compress))
    foreach ($f in @($i.hotspots | Select-Object -First 4)) { W ("   hotspot {0} sağlık={1} değişiklik={2} bulgu={3} skor={4}" -f $f.path, $f.health, $f.changes, $f.findings, $f.hotspotScore) }
    foreach ($c in @($i.churn)) { W ("   churn {0}: eklenen={1} churn={2} ai={3} elle={4}" -f $c.name, $c.codeLinesAdded, $c.churnRate, $c.aiChurnRate, $c.humanChurnRate) }
} catch { W "içgörü FAIL: $($_.Exception.Message) $($_.ErrorDetails.Message)" }
if ($ahmet.latest) {
    try {
        $s = Invoke-WebRequest -UseBasicParsing -Uri "$api/assessments/$($ahmet.latest.id)/sarif" -Headers $h
        $text = if ($s.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($s.Content) } else { [string]$s.Content }
        $sj = $text | ConvertFrom-Json
        W ("sarif: HTTP {0} sürüm={1} kural={2} sonuç={3}" -f $s.StatusCode, $sj.version, @($sj.runs[0].tool.driver.rules).Count, @($sj.runs[0].results).Count)
    } catch { W "sarif FAIL: $($_.Exception.Message)" }
}

# Yeni uç noktalar: Rater (EvalOps) değerlendirmesi durumu, AI hesabı kullanımı, entegrasyon ayarları
if ($ahmet.latest) {
    try {
        $cr = Invoke-RestMethod -Uri "$api/assessments/$($ahmet.latest.id)/code-review" -Headers $h
        W ("rater-review: açık={0} anahtar={1} onay={2} durum={3}" -f $cr.enabled, $cr.configured, $cr.consent, $(if ($cr.review) { $cr.review.status } else { "yok" }))
    } catch { W "rater-review FAIL $($_.Exception.Message)" }
    try {
        $u = Invoke-RestMethod -Uri "$api/employees/$($ahmet.id)/ai-usage" -Headers $h
        W ("ai-usage: aiTool={0} aiAccount={1} kaynak={2}" -f $u.accounts.aiTool, $u.accounts.aiAccount, @($u.sources).Count)
    } catch { W "ai-usage FAIL $($_.Exception.Message)" }
}
try {
    $st = Invoke-RestMethod -Uri "$api/settings" -Headers $h
    W ("settings: anthropic={0} model={1} codeReview={2} onaylı={3}" -f $st.anthropic.configured, $st.anthropic.model, $st.codeReview.enabled, $st.codeReview.consentedEmployees)
} catch { W "settings FAIL $($_.Exception.Message)" }
W "done"
