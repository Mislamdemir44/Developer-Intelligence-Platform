import { useEffect, useMemo, useState } from 'react'
import { Link, Navigate, useParams, useSearchParams } from 'react-router-dom'
import {
  CartesianGrid, Legend, Line, LineChart, PolarAngleAxis, PolarGrid, PolarRadiusAxis, Radar, RadarChart,
  ResponsiveContainer, Tooltip, XAxis, YAxis,
} from 'recharts'
import { api, downloadFile, fmtDate, num, pct, post, SKILL_LABELS, SPECIALTIES, type AssessmentReport, type HistoryItem } from '../api'
import {
  Badge, Card, EmptyState, ErrorBox, InsufficientBadge, Loading, PageHeader, ScoreBar, SeverityBadge, Stat, scoreClass, Tabs, useLoad,
} from '../components/ui'
import { DEPENDENCY_LABELS, INSUFFICIENT, label, PRIORITY_LABELS, PRIORITY_TONES, SEVERITY_LABELS } from '../labels'
import { CodeViewer } from '../components/CodeViewer'
import { ChangesCard, LearningLinks, useChanges } from '../components/Progress'
import { CoachCard, CommitsCard } from './ReportExtras'
import { AiAccountUsageCard, RaterReviewTab, RaterSummaryCard, EditorActivityCard } from './ReportRater'
import { isManager, useAuth } from '../auth'
import { MyReportPage } from './MyReport'

interface EmployeeInfo { id: number; fullName: string; email: string; position: string; level: string; specialty: string; team: string | null }
interface ClaudeSessionRow {
  id: number; sessionId: string; startedAt: string | null; project: string | null; gitBranch: string | null; prompts: number
  toolUses: number; editToolUses: number; aiLinesWritten: number; inputTokens: number; outputTokens: number
  filesTouched: string[]; promptPreviews: string[]
}


type TabKey = 'summary' | 'skills' | 'rater' | 'ai' | 'evidence' | 'plan' | 'activity'
const TAB_KEYS: TabKey[] = ['summary', 'skills', 'rater', 'ai', 'evidence', 'plan', 'activity']

/** Managers get the full report; an employee gets only their own, reduced report (MyReport). */
export function EmployeeReportPage() {
  const { id } = useParams()
  const { user } = useAuth()
  if (!isManager(user)) {
    // an employee can only open their own report
    if (!user?.employeeId) return <Navigate to="/account" replace />
    if (Number(id) !== user.employeeId) return <Navigate to={`/employees/${user.employeeId}`} replace />
    return <MyReportPage employeeId={user.employeeId} />
  }
  return <ManagerReportPage />
}

function ManagerReportPage() {
  const { id } = useParams()
  const employeeId = Number(id)
  const emp = useLoad(() => api<EmployeeInfo>(`/employees/${employeeId}`), [employeeId])
  const history = useLoad(() => api<HistoryItem[]>(`/assessments/employee/${employeeId}`), [employeeId])
  const [selected, setSelected] = useState<number | null>(null)
  const [printAll, setPrintAll] = useState(false)

  useEffect(() => {
    if (history.data && history.data.length > 0) setSelected(history.data[history.data.length - 1].id)
    else setSelected(null)
  }, [history.data])

  useEffect(() => {
    if (!printAll) return
    const t = setTimeout(() => { window.print(); setPrintAll(false) }, 400)
    return () => clearTimeout(t)
  }, [printAll])

  if (emp.loading && !emp.data) return <Loading />
  if (emp.error) return <ErrorBox error={emp.error} />
  if (!emp.data) return null
  const e = emp.data
  const hasHistory = !!history.data && history.data.length > 0

  return (
    <div className="page">
      <PageHeader
        breadcrumb={<><Link to="/employees">Çalışanlar</Link> / Rapor</>}
        title={e.fullName}
        subtitle={<>{e.position || '—'}{!e.position?.toLowerCase().includes(e.level.toLowerCase()) && ` · ${e.level}`} · {SPECIALTIES[e.specialty] ?? e.specialty}{e.team && ` · ${e.team}`}</>}
        actions={hasHistory && (
          <>
            <select value={selected ?? ''} onChange={(ev) => setSelected(Number(ev.target.value))} title="Değerlendirme seçin" aria-label="Değerlendirme">
              {[...history.data!].reverse().map((h, i) => (
                <option key={h.id} value={h.id}>{i === 0 ? 'Son değerlendirme · ' : ''}{fmtDate(h.createdAt)} · {h.repository}{h.commitSha ? ` @ ${h.commitSha.slice(0, 7)}` : ''}</option>
              ))}
            </select>
            {selected && (
              <button onClick={() => downloadFile(`/assessments/${selected}/sarif`, 'bulgular.sarif').catch(() => undefined)}
                title="Bulgular SARIF 2.1.0 formatında: GitHub Code Scanning, Azure DevOps ve IDE'lere aktarılabilir">SARIF indir</button>
            )}
            <button onClick={() => setPrintAll(true)} title="Tarayıcının yazdır penceresinden 'PDF olarak kaydet' seçebilirsiniz">Yazdır / PDF</button>
          </>
        )}
      />
      <div className="print-only small">Developer Intelligence Platform · rapor tarihi {new Date().toLocaleString('tr-TR')}</div>

      {history.loading && !history.data && <Loading />}
      {history.data && history.data.length === 0 && (
        <Card>
          <EmptyState title="Henüz değerlendirme yok">
            Çalışanın git e-postalarının doğru olduğundan emin olun ve <Link to="/repositories">Repolar</Link> sayfasından bir analiz başlatın.
          </EmptyState>
        </Card>
      )}

      {selected && <Report assessmentId={selected} employeeId={employeeId} history={history.data ?? []} printAll={printAll} />}
      {!hasHistory && history.data && <ActivitySection employeeId={employeeId} history={[]} />}
    </div>
  )
}

function ActivitySection({ employeeId, history }: { employeeId: number; history: HistoryItem[] }) {
  return (
    <>
      {history.length > 1 && <TrendCard history={history} />}
      <EditorActivityCard employeeId={employeeId} />
      <CommitsCard employeeId={employeeId} />
      <ClaudeLogsCard employeeId={employeeId} />
    </>
  )
}

function Report({ assessmentId, employeeId, history, printAll }: { assessmentId: number; employeeId: number; history: HistoryItem[]; printAll: boolean }) {
  const { data: r, error, loading, reload } = useLoad(() => api<AssessmentReport>(`/assessments/${assessmentId}`), [assessmentId])
  const [params, setParams] = useSearchParams()
  const tabParam = params.get('tab') as TabKey | null
  const tab: TabKey = tabParam && TAB_KEYS.includes(tabParam) ? tabParam : 'summary'
  const setTab = (t: string) => setParams((p) => { const n = new URLSearchParams(p); if (t === 'summary') n.delete('tab'); else n.set('tab', t); return n }, { replace: true })
  const [skillFilter, setSkillFilter] = useState<string>('')
  const [showPositive, setShowPositive] = useState(false)
  const [aiOnly, setAiOnly] = useState(false)
  const [viewer, setViewer] = useState<{ path: string; line: number; assessmentId?: number } | null>(null)
  const { user } = useAuth()
  const changes = useChanges(assessmentId)

  const showEvidence = (skill: string) => {
    setSkillFilter(skill)
    setShowPositive(false)
    setTab('evidence')
    window.scrollTo({ top: 0, behavior: 'smooth' })
  }

  const evidence = useMemo(
    () => (r?.evidence ?? []).filter((x) => (!skillFilter || x.skill === skillFilter) && x.isPositive === showPositive && (!aiOnly || x.isAiLine)),
    [r, skillFilter, showPositive, aiOnly],
  )

  if (loading && !r) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!r) return null

  const target = r.benchmark.target ?? 75
  const radar = r.skills.map((s) => ({ skill: SKILL_LABELS[s.skill] ?? s.skill, score: s.score ?? 0, target }))
  const findingCount = r.evidence.filter((x) => !x.isPositive).length
  const openRecs = r.recommendations.filter((x) => !x.completed).length
  const raterRecs = r.recommendations.filter((x) => x.source === 'rater').length
  const self = !isManager(user) && user?.employeeId === employeeId
  const show = (k: TabKey) => printAll || tab === k

  const toggleRec = async (id: number) => {
    await post(`/assessments/recommendations/${id}/toggle`)
    reload()
  }

  return (
    <>
      <div className="stats">
        <Stat label="Kod kalitesi" value={<span className={scoreClass(r.codeQualityScore)}>{num(r.codeQualityScore)}<small>/100</small></span>}
          hint="Tüm alanların kanıta dayalı ortalaması" />
        <Stat label={`${r.benchmark.level ?? ''} seviye uyumu`}
          value={<span className={scoreClass(r.benchmark.fit, 85)}>{r.benchmark.fit ?? '—'}{r.benchmark.fit !== null && <small>/100</small>}</span>}
          hint={r.benchmark.suggestedLevel ? `Kanıta göre seviye: ${r.benchmark.suggestedLevel}` : `Kapsam ${pct(r.benchmark.coverage)}`} />
        <Stat label="AI kullanımı" value={pct(r.ai.usageRatio)} hint="Ayrı boyut — puanlara dahil değil" />
        <Stat label="AI bağımlılığı" value={label(DEPENDENCY_LABELS, r.ai.dependency)} hint={`AI çıktısının incelenme oranı ${pct(r.ai.reviewRatio)}`}
          tone={r.ai.dependency === 'High' ? 'bad' : r.ai.dependency === 'Medium' ? 'warn' : ''} />
        <Stat label="Güvenilirlik" value={pct(r.confidence)} hint={`${r.productionLines} satır üretim · ${r.testLines} satır test kodu`} />
      </div>

      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'summary', label: 'Özet' },
        { key: 'skills', label: 'Yetkinlikler' },
        { key: 'rater', label: 'Rater (EvalOps)' },
        { key: 'ai', label: 'AI kullanımı' },
        { key: 'evidence', label: 'Kanıtlar', count: findingCount },
        { key: 'plan', label: 'Gelişim planı', count: openRecs || null },
        { key: 'activity', label: 'Aktivite' },
      ]} />

      {show('summary') && (
        <>
          <Card>
            <p className="summary">{r.summary}</p>
            <p className="muted small">
              {r.repository} {r.commitSha && `@ ${r.commitSha.slice(0, 8)}`} · {r.files} dosya · {r.methods} fonksiyon · {fmtDate(r.createdAt)}
            </p>
            <LanguageMix languages={r.languages} frameworks={r.frameworks} />
          </Card>
          <GapsCard report={r} target={target} onShowEvidence={showEvidence} onOpenCode={(path, line) => setViewer({ path, line })} />
          <ChangesCard data={changes.data} loading={changes.loading} self={false}
            onOpenCode={(path, line, inAssessment) => setViewer({ path, line, assessmentId: inAssessment })} />
          <RaterSummaryCard assessmentId={r.id} target={target} onOpen={() => setTab('rater')} />
          <CoachCard assessmentId={r.id} />
        </>
      )}

      {show('skills') && (
        <>
          <div className="grid-2">
            <Card title={`Yetkinlik profili — ${r.benchmark.name ?? 'seviye beklentisi'}`}>
              <ResponsiveContainer width="100%" height={320}>
                <RadarChart data={radar} outerRadius="75%">
                  <PolarGrid />
                  <PolarAngleAxis dataKey="skill" tick={{ fontSize: 12 }} />
                  <PolarRadiusAxis domain={[0, 100]} tick={false} axisLine={false} />
                  <Radar name={`Hedef (${target})`} dataKey="target" stroke="#16a34a" fill="#16a34a" fillOpacity={0.08} />
                  <Radar name="Puan" dataKey="score" stroke="#6366f1" fill="#6366f1" fillOpacity={0.35} />
                  <Legend />
                  <Tooltip />
                </RadarChart>
              </ResponsiveContainer>
            </Card>
            <Card title="Seviye beklentisine uyum">
              <p>{r.benchmark.explanation}</p>
              {r.benchmark.status === INSUFFICIENT && <InsufficientBadge />}
              <table className="mini" style={{ marginTop: 12 }}>
                <thead><tr><th>Alan</th><th>Ağırlık</th><th>Puan</th><th>Hedef</th></tr></thead>
                <tbody>
                  {r.skills.filter((s) => s.weight > 0).map((s) => (
                    <tr key={s.skill}>
                      <td>{SKILL_LABELS[s.skill] ?? s.skill}</td><td>%{s.weight}</td>
                      <td><span className={`score ${scoreClass(s.score, target)}`}>{s.score ?? '—'}</span></td><td>{target}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </Card>
          </div>

          <Card title="Alan bazında puanlar — gerekçe ve kanıt">
            <div className="skills">
              {r.skills.map((s) => (
                <div key={s.skill} className="skill">
                  <div className="skill-head">
                    <strong>{SKILL_LABELS[s.skill] ?? s.skill}</strong>
                    {s.weight > 0 && <span className="muted small">ağırlık %{s.weight}</span>}
                    <span className={`score ${scoreClass(s.score, target)}`}>{s.score ?? '—'}</span>
                  </div>
                  {s.status === INSUFFICIENT ? <InsufficientBadge /> : <ScoreBar score={s.score} target={target} />}
                  <p className="small">{s.explanation}</p>
                  <div className="muted small">Güvenilirlik {pct(s.confidence)} · {s.findingCount} bulgu · {s.positiveCount} olumlu sinyal</div>
                  {s.status !== INSUFFICIENT && (
                    <details className="why">
                      <summary>Bu puan nasıl hesaplandı?</summary>
                      <ScoreBreakdown s={s} />
                    </details>
                  )}
                  {(s.findingCount > 0 || s.positiveCount > 0) && (
                    <button className="link small" onClick={() => showEvidence(s.skill)}>Kanıtları ve kodu gör →</button>
                  )}
                </div>
              ))}
            </div>
          </Card>
        </>
      )}

      {show('rater') && (
        <RaterReviewTab assessmentId={r.id} skills={r.skills} target={target} onOpenCode={(path, line) => setViewer({ path, line })} />
      )}

      {show('ai') && <AiAccountUsageCard employeeId={employeeId} />}

      {show('ai') && (
        <Card title="AI ile üretilen kod ve elle yazılan kod">
          <div className="compare">
            <div className="compare-side">
              <div className="stat-label">AI commit'lerinden gelen kod</div>
              <div className={`compare-score ${scoreClass(r.ai.comparison.aiScore)}`}>{r.ai.comparison.aiScore ?? '—'}</div>
              <div className="muted small">{r.ai.aiOwnedLines} satır · {r.ai.comparison.aiDensity ?? '—'} ceza/KLOC</div>
              <ScoreBar score={r.ai.comparison.aiScore} />
            </div>
            <div className="compare-side">
              <div className="stat-label">Elle yazılan kod</div>
              <div className={`compare-score ${scoreClass(r.ai.comparison.humanScore)}`}>{r.ai.comparison.humanScore ?? '—'}</div>
              <div className="muted small">{Math.max(0, r.productionLines - r.ai.aiOwnedLines)} satır · {r.ai.comparison.humanDensity ?? '—'} ceza/KLOC</div>
              <ScoreBar score={r.ai.comparison.humanScore} />
            </div>
            <div className="compare-side">
              <div className="stat-label">Değiştirilmeden kalan AI kodu</div>
              <div className="compare-score">{pct(r.ai.retentionRatio)}</div>
              <div className="muted small">Yüksekse AI çıktısı olduğu gibi kabul edilmiş</div>
            </div>
            <div className="compare-side" title="Eklenen kodun 3 hafta içinde yeniden yazılan / silinen kısmı (GitClear tanımı)">
              <div className="stat-label">3 hafta içinde yeniden yazılan kod</div>
              <div className="compare-score">{pct(r.ai.churnRate, 1)}</div>
              <div className="muted small">AI kodunda {pct(r.ai.aiChurnRate, 1)} · elle yazılanda {pct(r.ai.humanChurnRate, 1)}</div>
            </div>
          </div>
          <p className="small">{r.ai.comparison.explanation}</p>
          {r.ai.comparison.status === INSUFFICIENT && <InsufficientBadge />}
          <h4>AI kullanımı nasıl ölçüldü?</h4>
          <p className="small">{r.ai.explanation}</p>
        </Card>
      )}

      {show('evidence') && (
        <Card
          title={`Kanıtlar${skillFilter ? ` — ${SKILL_LABELS[skillFilter] ?? skillFilter}` : ''} (${evidence.length})`}
          actions={
            <div className="toggle">
              <div className="segmented">
                <button className={!showPositive ? 'active' : ''} onClick={() => setShowPositive(false)}>Bulgular</button>
                <button className={showPositive ? 'active' : ''} onClick={() => setShowPositive(true)}>Olumlu sinyaller</button>
              </div>
              <select value={skillFilter} onChange={(e) => setSkillFilter(e.target.value)} aria-label="Alan filtresi">
                <option value="">Tüm alanlar</option>
                {r.skills.map((s) => <option key={s.skill} value={s.skill}>{SKILL_LABELS[s.skill] ?? s.skill}</option>)}
              </select>
              <label className="check small"><input type="checkbox" checked={aiOnly} onChange={() => setAiOnly(!aiOnly)} /> yalnızca AI kodu</label>
            </div>
          }
        >
          <table className="evidence">
            <thead><tr><th>Önem</th><th>Kural</th><th>Konum</th><th>Açıklama</th></tr></thead>
            <tbody>
              {evidence.slice(0, 300).map((x) => (
                <tr key={x.id}>
                  <td>
                    {x.isPositive ? <Badge tone="good">Olumlu</Badge> : <SeverityBadge severity={x.severity} />}
                    {x.isAiLine && <div style={{ marginTop: 4 }}><Badge tone="ai">AI</Badge></div>}
                  </td>
                  <td><code>{x.ruleId}</code><div className="small">{x.rule}</div></td>
                  <td className="mono small">
                    <button className="link code-link" onClick={() => setViewer({ path: x.filePath, line: x.line })} title="Kodu aç">
                      {x.filePath}:{x.line}
                    </button>
                  </td>
                  <td>{x.message}{x.snippet && <div className="mono small muted snippet">{x.snippet}</div>}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {evidence.length === 0 && <EmptyState title="Kayıt yok">Seçili filtrelere uyan kanıt bulunmuyor.</EmptyState>}
          {evidence.length > 300 && <p className="muted small">İlk 300 kayıt gösteriliyor. Tamamı için SARIF dosyasını indirin.</p>}
        </Card>
      )}

      {show('plan') && (
        <Card title="Gelişim planı" actions={<span className="muted small">{r.recommendations.length - openRecs}/{r.recommendations.length} tamamlandı</span>}>
          <p className="muted small" style={{ marginTop: 0 }}>
            {self ? 'Sizin için hazırlanan' : 'Çalışan için hazırlanan'} gelişim adımları: kod analizinin bulguları
            {raterRecs > 0 && <> ve <Badge tone="ai">Rater (EvalOps)</Badge> değerlendirmesinin önerdiği öğrenme konuları ({raterRecs})</>}.
            {' '}Bir adımı bitirdiğinizde "tamamlandı" olarak işaretleyin; aynı kod yeniden analiz edildiğinde işaretiniz korunur.
          </p>
          {r.recommendations.length === 0 && <EmptyState title="Öneri yok">Kanıtı olan tüm alanlar hedefin üzerinde.</EmptyState>}
          <ol className="recs">
            {r.recommendations.map((rec) => (
              <li key={rec.id} className={rec.completed ? 'done' : ''}>
                <div className="rec-head">
                  <Badge tone={PRIORITY_TONES[rec.priority]}>{label(PRIORITY_LABELS, rec.priority)}</Badge>
                  {rec.source === 'rater' && <Badge tone="ai">Rater (EvalOps)</Badge>}
                  <strong>{rec.title}</strong>
                  <span className="muted small">{SKILL_LABELS[rec.skill] ?? rec.skill}</span>
                  <label className="small check no-print"><input type="checkbox" checked={rec.completed} onChange={() => toggleRec(rec.id)} /> tamamlandı</label>
                </div>
                <p className="small">
                  {rec.detail}
                  {rec.filePath && (
                    <> <button className="link code-link no-print" onClick={() => setViewer({ path: rec.filePath!, line: rec.line ?? 1 })}>kodu göster</button></>
                  )}
                </p>
                <LearningLinks skill={rec.skill} />
              </li>
            ))}
          </ol>
        </Card>
      )}

      {show('activity') && <ActivitySection employeeId={employeeId} history={history} />}

      {viewer && <CodeViewer assessmentId={viewer.assessmentId ?? r.id} path={viewer.path} line={viewer.line} onClose={() => setViewer(null)} />}
    </>
  )
}

const LANG_COLORS: Record<string, string> = {
  'C#': '#8b5cf6', Java: '#f59e0b', Kotlin: '#a855f7', Python: '#3b82f6', JavaScript: '#eab308', TypeScript: '#0ea5e9',
  Go: '#06b6d4', Swift: '#f97316', Dart: '#14b8a6', PHP: '#6366f1',
}

function LanguageMix({ languages, frameworks }: { languages?: Record<string, number>; frameworks?: Record<string, number> }) {
  const entries = Object.entries(languages ?? {}).sort((a, b) => b[1] - a[1])
  const total = entries.reduce((a, [, v]) => a + v, 0)
  if (total === 0) return null
  const fw = Object.entries(frameworks ?? {}).sort((a, b) => b[1] - a[1])
  return (
    <div className="lang-mix">
      <div className="lang-bar">
        {entries.map(([k, v]) => (
          <span key={k} style={{ width: `${(100 * v) / total}%`, background: LANG_COLORS[k] ?? '#64748b' }} title={`${k}: ${v} satır`} />
        ))}
      </div>
      <div className="lang-legend small">
        {entries.map(([k, v]) => (
          <span key={k}><i style={{ background: LANG_COLORS[k] ?? '#64748b' }} />{k} <strong>%{Math.round((100 * v) / total)}</strong> <span className="muted">({v} satır)</span></span>
        ))}
        {fw.length > 0 && <span className="muted">· Platform: {fw.map(([k]) => k).join(', ')}</span>}
      </div>
    </div>
  )
}

function TrendCard({ history }: { history: HistoryItem[] }) {
  const data = history.map((h) => ({
    date: new Date(h.createdAt).toLocaleDateString('tr-TR'),
    quality: h.codeQualityScore,
    fit: h.benchmarkFit,
    ai: h.aiUsageRatio === null ? null : Math.round(h.aiUsageRatio * 100),
    ...Object.fromEntries(Object.entries(h.skills).map(([k, v]) => [k, v])),
  }))
  return (
    <Card title="Zaman içinde gelişim">
      <ResponsiveContainer width="100%" height={260}>
        <LineChart data={data}>
          <CartesianGrid strokeDasharray="3 3" />
          <XAxis dataKey="date" />
          <YAxis domain={[0, 100]} />
          <Tooltip />
          <Legend />
          <Line dataKey="quality" name="Kod kalitesi" stroke="#4f46e5" connectNulls />
          <Line dataKey="fit" name="Seviye uyumu" stroke="#16a34a" connectNulls />
          <Line dataKey="ai" name="AI kullanımı %" stroke="#f59e0b" connectNulls />
          <Line dataKey="Testing" name="Test" stroke="#dc2626" strokeDasharray="4 4" connectNulls />
          <Line dataKey="Architecture" name="Mimari" stroke="#0891b2" strokeDasharray="4 4" connectNulls />
        </LineChart>
      </ResponsiveContainer>
    </Card>
  )
}

function ClaudeLogsCard({ employeeId }: { employeeId: number }) {
  const sessions = useLoad(() => api<ClaudeSessionRow[]>(`/employees/${employeeId}/claude-sessions`), [employeeId])
  const [files, setFiles] = useState<FileList | null>(null)
  const [msg, setMsg] = useState<string | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [busy, setBusy] = useState(false)

  const upload = async () => {
    if (!files || files.length === 0) return
    const fd = new FormData()
    Array.from(files).forEach((f) => fd.append('files', f))
    setBusy(true)
    setError(null)
    try {
      const res = await api<{ added: number; updated: number; sessions: number }>(`/employees/${employeeId}/claude-logs`, { method: 'POST', body: fd })
      setMsg(`${res.sessions} oturum işlendi (${res.added} yeni, ${res.updated} güncellendi).`)
      sessions.reload()
    } catch (err) {
      setError(err)
    } finally {
      setBusy(false)
    }
  }

  const rows = sessions.data ?? []
  const totals = rows.reduce<{ prompts: number; lines: number; edits: number }>((a, s) => ({ prompts: a.prompts + s.prompts, lines: a.lines + s.aiLinesWritten, edits: a.edits + s.editToolUses }), { prompts: 0, lines: 0, edits: 0 })

  return (
    <Card title="Claude Code oturumları">
      <p className="muted small">
        <code>~/.claude/projects/&lt;proje&gt;/*.jsonl</code> dosyalarını yükleyin. Yalnızca özet metrikler ve maskelenmiş prompt önizlemeleri saklanır.
        Oturumun klasör adı repo adıyla aynıysa, o reponun analizinde AI kullanım oranına dahil edilir.
      </p>
      <div className="upload">
        <input type="file" multiple accept=".jsonl" onChange={(e) => setFiles(e.target.files)} />
        <button className="primary" disabled={busy || !files} onClick={upload}>{busy ? 'Yükleniyor…' : 'Yükle'}</button>
        {msg && <span className="muted small">{msg}</span>}
      </div>
      <ErrorBox error={error ?? sessions.error} />
      {rows.length > 0 && (
        <>
          <div className="muted small">{rows.length} oturum · {totals.prompts} prompt · {totals.edits} düzenleme · {totals.lines} AI satırı</div>
          <table>
            <thead><tr><th>Başlangıç</th><th>Proje</th><th>Prompt</th><th>Araç</th><th>Düzenleme</th><th>AI satırı</th><th>Token (in/out)</th><th>Örnek prompt</th></tr></thead>
            <tbody>
              {rows.map((s) => (
                <tr key={s.id}>
                  <td>{fmtDate(s.startedAt)}</td>
                  <td>{s.project ?? '—'}{s.gitBranch && <div className="muted small">{s.gitBranch}</div>}</td>
                  <td>{s.prompts}</td>
                  <td>{s.toolUses}</td>
                  <td>{s.editToolUses}</td>
                  <td>{s.aiLinesWritten}</td>
                  <td className="small">{s.inputTokens.toLocaleString('tr-TR')} / {s.outputTokens.toLocaleString('tr-TR')}</td>
                  <td className="small muted">{s.promptPreviews[0] ?? ''}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </Card>
  )
}

function ScoreBreakdown({ s }: { s: AssessmentReport['skills'][number] }) {
  if (s.skill === 'Testing') {
    return (
      <div className="small">
        <p>Test skoru = 20 + 70 × min(1, test satırı / üretim satırı ÷ 0,6) + 10 × (assertion'lı test oranı) − 3 × assertion'sız test (en fazla 30).</p>
        {(s.breakdown ?? []).length > 0 && <p>Ceza: {s.breakdown[0].count} assertion'sız test → −{s.breakdown[0].penalty}</p>}
      </div>
    )
  }
  const total = (s.breakdown ?? []).reduce<number>((a, b) => a + b.penalty, 0)
  return (
    <div className="small">
      <table className="mini">
        <thead><tr><th>Kural</th><th>Önem</th><th>Adet</th><th>Ceza</th></tr></thead>
        <tbody>
          {(s.breakdown ?? []).map((b) => (
            <tr key={b.ruleId + b.severity}><td><code>{b.ruleId}</code> {b.title}</td><td>{label(SEVERITY_LABELS, b.severity)}</td><td>{b.count}</td><td>{b.penalty}</td></tr>
          ))}
          {(s.breakdown ?? []).length === 0 && <tr><td colSpan={4} className="muted">Bu alanda ceza yok.</td></tr>}
          <tr className="total"><td colSpan={3}>Toplam ceza</td><td>{total.toFixed(1)}</td></tr>
        </tbody>
      </table>
      <p>
        Analiz edilen kod: <strong>{s.opportunityLines}</strong> satır → yoğunluk = {total.toFixed(1)} ÷ max({(s.opportunityLines / 1000).toFixed(2)}, 0,30) KLOC =
        <strong> {s.density ?? '—'}</strong> ceza/KLOC.
      </p>
      <p>
        Skor = 100 ÷ (1 + {s.density ?? 0} ÷ {s.halfScoreDensity ?? '—'}){s.bonus > 0 && <> + {s.bonus} (olumlu sinyal bonusu)</>} = <strong>{s.score}</strong>.
        <span className="muted"> ({s.halfScoreDensity} ceza/KLOC'da skor yarıya iner.)</span>
      </p>
      <p className="muted">Önem ağırlıkları: Bilgi 0,5 · Düşük 1 · Önemli 3 · Kritik 8</p>
    </div>
  )
}

function GapsCard({ report: r, target, onShowEvidence, onOpenCode }: {
  report: AssessmentReport
  target: number
  onShowEvidence: (skill: string) => void
  onOpenCode: (path: string, line: number) => void
}) {
  const gaps = r.skills
    .filter((s) => s.score !== null && s.score < target)
    .sort((a, b) => (b.weight || 1) * (target - (b.score ?? 0)) - (a.weight || 1) * (target - (a.score ?? 0)))
  const noEvidence = r.skills.filter((s) => s.status === 'INSUFFICIENT_EVIDENCE')
  return (
    <Card title={`Eksikler ve gelişim alanları (hedef ${target})`}>
      {gaps.length === 0 && <p className="muted">Kanıtı olan tüm alanlar hedefin üzerinde.</p>}
      <div className="gaps">
        {gaps.map((s) => {
          const examples = r.evidence.filter((e) => e.skill === s.skill && !e.isPositive).slice(0, 3)
          return (
            <div key={s.skill} className="gap">
              <div className="gap-head">
                <strong>{SKILL_LABELS[s.skill] ?? s.skill}</strong>
                <span className={`score ${scoreClass(s.score, target)}`}>{s.score}</span>
                <span className="muted small">/ {target} · fark {target - (s.score ?? 0)}</span>
              </div>
              <ScoreBar score={s.score} target={target} />
              {(s.breakdown ?? []).slice(0, 3).map((b) => (
                <div key={b.ruleId + b.severity} className="small gap-rule">
                  <SeverityBadge severity={b.severity} /> {b.title} <span className="muted">×{b.count}</span>
                  {r.ruleAdvice?.[b.ruleId] && <div className="muted">→ {r.ruleAdvice?.[b.ruleId]}</div>}
                </div>
              ))}
              {s.skill === 'Testing' && (s.breakdown ?? []).length === 0 && <div className="small muted">{s.explanation}</div>}
              {examples.length > 0 && (
                <div className="small gap-examples">
                  Örnek kod:{' '}
                  {examples.map((e) => (
                    <button key={e.id} className="link code-link" onClick={() => onOpenCode(e.filePath, e.line)}>
                      {e.filePath.split('/').pop()}:{e.line}
                    </button>
                  ))}
                </div>
              )}
              <button className="link small" onClick={() => onShowEvidence(s.skill)}>Tüm kanıtlar →</button>
            </div>
          )
        })}
      </div>
      {noEvidence.length > 0 && (
        <p className="small muted">
          Ölçülemeyen alanlar: {noEvidence.map((s) => SKILL_LABELS[s.skill] ?? s.skill).join(', ')}. Bu alanlarda yeterli kod yazılmamış;
          eksiklik değil, ölçülemedi anlamına gelir.
        </p>
      )}
    </Card>
  )
}
