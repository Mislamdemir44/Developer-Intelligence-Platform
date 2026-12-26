# Sistem sağlık ve duman (smoke) testi: servisler, giriş, yetki, ana API uçları.
# Sonuç: logs\check.log — her satır OK / FAIL, en sonda özet. Token'lar hiçbir zaman loga yazılmaz.
$Root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $Root "logs\check.log"
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null
Set-Content -Path $out -Value "check $(Get-Date)" -Encoding UTF8
$script:ok = 0; $script:fail = 0
function W($m) { Add-Content -Path $out -Value $m -Encoding UTF8; Write-Host $m }
function Pass($name, $detail) { $script:ok++; W ("OK    {0,-34} {1}" -f $name, $detail) }
function Fail($name, $detail) { $script:fail++; W ("FAIL  {0,-34} {1}" -f $name, $detail) }

function Check($name, [int]$expect, $scriptBlock) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $r = & $scriptBlock
        $code = [int]$r.StatusCode
    } catch {
        $code = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { -1 }
        if ($code -eq -1) { Fail $name "$($_.Exception.Message)"; return $null }
    }
    if ($code -eq $expect) { Pass $name "HTTP $code ($($sw.ElapsedMilliseconds) ms)" } else { Fail $name "HTTP $code, beklenen $expect" }
    return $r
}

$api = "http://127.0.0.1:5080"
$body = '{"email":"admin@dip.local","password":"Admin123!"}'
W "--- servisler"
Check "api-health" 200 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 "$api/health" } | Out-Null
Check "analysis-service-health" 200 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 "http://127.0.0.1:8001/health" } | Out-Null
Check "web" 200 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 "http://localhost:5173/" } | Out-Null
try {
    $sw = Invoke-RestMethod -TimeoutSec 10 "$api/swagger/v1/swagger.json"
    $ops = @($sw.paths.PSObject.Properties | ForEach-Object { $_.Value.PSObject.Properties | ForEach-Object { $_.Value } })
    $missing = @($ops | Where-Object { -not $_.summary }).Count
    if ($ops.Count -ge 50 -and $missing -eq 0) { Pass "swagger" "$($ops.Count) uç nokta, hepsi açıklamalı" } else { Fail "swagger" "$($ops.Count) uç nokta, $missing açıklamasız" }
} catch { Fail "swagger" $_.Exception.Message }
$dock = docker ps --filter "name=db" --format '{{.Status}}' 2>&1
if ("$dock" -match "healthy") { Pass "postgresql" "$dock" } else { Fail "postgresql" "$dock" }

W "--- giriş ve yetki"
$login = Check "login" 200 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 -Method Post -ContentType "application/json" -Body $body "$api/api/auth/login" }
Check "login-via-web-proxy" 200 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 -Method Post -ContentType "application/json" -Body $body "http://localhost:5173/api/auth/login" } | Out-Null
Check "login-wrong-password (401)" 401 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Method Post -ContentType "application/json" -Body '{"email":"nobody@dip.local","password":"x"}' "$api/api/auth/login" } | Out-Null
Check "api-without-token (401)" 401 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 "$api/api/employees" } | Out-Null
Check "api-forged-token (401)" 401 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Headers @{ Authorization = "Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIiwicm9sZSI6IkFkbWluIn0.x" } "$api/api/employees" } | Out-Null
Check "analysis-service-without-key (401)" 401 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Method Post -ContentType "application/json" -Body '{"url":"https://github.com/a/b"}' "http://127.0.0.1:8001/git/analyze" } | Out-Null
try {
    $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 "$api/health"
    $h = "nosniff=$($r.Headers['X-Content-Type-Options']) frame=$($r.Headers['X-Frame-Options'])"
    if ($r.Headers['X-Content-Type-Options'] -eq 'nosniff' -and $r.Headers['X-Frame-Options'] -eq 'DENY') { Pass "security-headers" $h } else { Fail "security-headers" $h }
} catch { Fail "security-headers" $_.Exception.Message }

if ($login) {
    $token = ($login.Content | ConvertFrom-Json).token
    $H = @{ Authorization = "Bearer $token" }
    function GetJson($name, $path) {
        $r = Check $name 200 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Headers $H "$api/api$path" }
        if ($r) { return [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray()) | ConvertFrom-Json } else { return $null }
    }
    W "--- API uçları"
    GetJson "auth/me" "/auth/me" | Out-Null
    $dash = GetJson "dashboard" "/dashboard"
    $emps = GetJson "employees" "/employees"
    $repos = GetJson "repositories" "/repositories"
    GetJson "analysis-runs" "/analysis-runs?take=10" | Out-Null
    $rules = GetJson "rules" "/rules"
    # Açık kaynak (anonim) repolarda gerçek kişi adı görünmemeli: içe aktarılanlar ve içgörülerdeki dış yazarlar takma adlı olmalı
    $anonRepos = @($repos | Where-Object { $_.anonymizeAuthors })
    if ($anonRepos.Count -gt 0) {
        $alias = '^Katkıcı [0-9A-F]{4}$'
        $internal = @($emps | Where-Object { $_.position -notin "Dış katkıcı (anonim)", "(git'ten içe aktarıldı)" } | ForEach-Object { $_.fullName })
        $leaks = @($emps | Where-Object { ($_.position -eq "Dış katkıcı (anonim)" -and $_.fullName -notmatch $alias) -or $_.position -eq "(git'ten içe aktarıldı)" } | ForEach-Object { $_.fullName })
        foreach ($ar in $anonRepos) {
            $ins = [Text.Encoding]::UTF8.GetString((Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Headers $H "$api/api/repositories/$($ar.id)/insights").RawContentStream.ToArray()) | ConvertFrom-Json
            if ($ins.insights) { $leaks += @($ins.insights.topOwners | Where-Object { $_.name -notmatch $alias -and $_.name -notin $internal } | ForEach-Object { $_.name }) }
        }
        $leaks = @($leaks | Where-Object { $_ } | Select-Object -Unique)
        if ($leaks.Count -eq 0) { Pass "anonymized-repos" "$($anonRepos.Count) repo, gerçek kişi adı yok" } else { Fail "anonymized-repos" "takma adsız: $(($leaks | Select-Object -First 3) -join ', ')" }
    }
    GetJson "benchmarks" "/benchmarks" | Out-Null
    GetJson "departments" "/departments" | Out-Null
    GetJson "audit" "/audit?take=20" | Out-Null
    if ($rules) { if (@($rules).Count -ge 60) { Pass "rule-catalog" "$(@($rules).Count) kural" } else { Fail "rule-catalog" "$(@($rules).Count) kural" } }
    GetJson "settings" "/settings" | Out-Null
    GetJson "account-options" "/meta/account-options" | Out-Null
    $rc = GetJson "digest-recipients" "/settings/digest/recipients"
    if ($rc) { W "    haftalık özet: çalışan=$(@($rc.employees).Count) yönetici=$(@($rc.managers).Count) smtp=$($rc.smtp)" }
    $pv = GetJson "digest-preview-team" "/settings/digest/preview"
    if ($pv) { if ($pv.html -match '<html' -and $pv.subject) { Pass "digest-preview-html" $pv.subject } else { Fail "digest-preview-html" "boş" } }
    W "--- saldırı denemeleri (reddedilmeli)"
    foreach ($bad in @("file:///etc/passwd", "https://169.254.169.254/latest/meta-data", "https://user:pass@github.com/a/b.git", "--upload-pack=calc", "https://127.0.0.1/r.git")) {
        $body = (@{ name = "saldiri-testi"; url = $bad } | ConvertTo-Json)
        Check "repo-url-rejected (400): $($bad.Substring(0, [Math]::Min(28, $bad.Length)))" 400 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Method Post -Headers $H -ContentType "application/json" -Body $body "$api/api/repositories" } | Out-Null
    }
    $branchBody = (@{ name = "saldiri-testi"; url = "https://github.com/a/b"; branch = "--upload-pack=calc" } | ConvertTo-Json)
    Check "branch-injection-rejected (400)" 400 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Method Post -Headers $H -ContentType "application/json" -Body $branchBody "$api/api/repositories" } | Out-Null
    Check "source-path-traversal-rejected (400)" 400 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Headers $H "$api/api/assessments/1/source?path=..%2F..%2Fappsettings.json" } | Out-Null
    $big = "x" * (3 * 1024 * 1024)
    # Kestrel answers 413 and closes the connection while the client may still be uploading; the client then sees
    # "connection closed" instead of the status. In that case the API log is the evidence that 413 was returned.
    $apiLog = Join-Path $Root ("logs\api-" + (Get-Date -Format yyyyMMdd) + ".log")
    $before = if (Test-Path $apiLog) { @(Select-String -Path $apiLog -Pattern "413 Request body too large" -SimpleMatch).Count } else { 0 }
    try {
        Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 -Method Post -Headers $H -ContentType "application/json" -Body ("{""name"":""" + $big + """}") "$api/api/repositories" | Out-Null
        Fail "oversized-body-rejected (413)" "istek kabul edildi"
    } catch {
        $code = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { -1 }
        if ($code -eq 413) { Pass "oversized-body-rejected (413)" "HTTP 413" }
        else {
            Start-Sleep -Milliseconds 500
            $after = if (Test-Path $apiLog) { @(Select-String -Path $apiLog -Pattern "413 Request body too large" -SimpleMatch).Count } else { 0 }
            if ($code -eq -1 -and $after -gt $before) { Pass "oversized-body-rejected (413)" "HTTP 413 (sunucu bağlantıyı kapattı; API logunda doğrulandı)" }
            else { Fail "oversized-body-rejected (413)" "HTTP $code, beklenen 413" }
        }
    }
    if ($repos) { foreach ($rp in @($repos)) { GetJson "insights:$($rp.name)" "/repositories/$($rp.id)/insights" | Out-Null } }
    $scored = @($emps | Where-Object { $_.latest -and $_.latest.codeQualityScore -ne $null })
    W "    çalışan=$(@($emps).Count) puanlanan=$($scored.Count) depo=$(@($repos).Count)"
    foreach ($e in ($scored | Select-Object -First 3)) {
        $a = GetJson "report:$($e.fullName)" "/assessments/$($e.latest.id)"
        GetJson "coach:$($e.fullName)" "/assessments/$($e.latest.id)/coach" | Out-Null
        GetJson "history:$($e.fullName)" "/assessments/employee/$($e.id)" | Out-Null
        GetJson "rater-review:$($e.fullName)" "/assessments/$($e.latest.id)/code-review" | Out-Null
        $ch = GetJson "changes:$($e.fullName)" "/assessments/$($e.latest.id)/changes"
        if ($ch) { W "    değişim $($e.fullName): düzeltilen=$($ch.fixedCount) yeni=$($ch.addedCount) aynı=$($ch.unchanged)" }
        GetJson "ai-usage:$($e.fullName)" "/employees/$($e.id)/ai-usage" | Out-Null
        $s = Check "sarif:$($e.fullName)" 200 { Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Headers $H "$api/api/assessments/$($e.latest.id)/sarif" }
        if ($s) {
            $sj = [Text.Encoding]::UTF8.GetString($s.RawContentStream.ToArray()) | ConvertFrom-Json
            if ($sj.version -eq '2.1.0') { Pass "sarif-format:$($e.fullName)" "2.1.0, $(@($sj.runs[0].results).Count) sonuç" } else { Fail "sarif-format:$($e.fullName)" "$($sj.version)" }
        }
    }
}

W "--- portlar"
foreach ($p in 8001, 5080, 5173) {
    $c = Get-NetTCPConnection -LocalPort $p -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($c) { $proc = Get-Process -Id $c.OwningProcess -ErrorAction SilentlyContinue; W "    $p -> $($proc.ProcessName) (pid $($c.OwningProcess))" } else { W "    $p -> dinlemiyor" }
}
W ""
W "ÖZET: $($script:ok) başarılı, $($script:fail) başarısız"
W "done"
