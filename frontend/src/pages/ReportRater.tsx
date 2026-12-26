import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, fmtDate, pct, post, SKILL_LABELS, type DeveloperAccounts, type SkillResult } from '../api'
import { isManager, useAuth } from '../auth'
import { Badge, Card, EmptyState, ErrorBox, Loading, scoreClass, ScoreBar, SeverityBadge, useLoad } from '../components/ui'
import { useToast } from '../components/toast'

interface ReviewNote { text: string; file: string | null; line: number | null; severity: string | null; skill?: string | null; learn?: string | null }
interface ReviewResult {
  overallScore: number
  estimatedLevel: string
  confidence: number
  summary: string
  aiUsageObservation: string
  skills: { skill: string; score: number; rationale: string }[]
  strengths: ReviewNote[]
  improvements: ReviewNote[]
}
interface CodeReviewResponse {
  enabled: boolean
  configured: boolean
  requireConsent: boolean
  consent: boolean
  review: null | {
    id: number; status: string; error: string | null; createdAt: string; completedAt: string | null
    snippetCount: number; linesSent: number; redactions: number; reused: boolean; inputTokens: number; outputTokens: number
    snippets: { path: string; language: string; startLine: number; endLine: number; reason: string; aiLines: number; ownedLines: number; isTest: boolean }[]
  }
  result: ReviewResult | null
  agreement: { meanDifference: number | null; disagreements: string[] }
}

const STATUS: Record<string, [string, string]> = {
  Pending: ['Sırada', 'muted'], Running: ['Rater inceliyor…', 'warn'], Completed: ['Tamamlandı', 'good'], Failed: ['Başarısız', 'bad'],
}

/** "Rater (EvalOps) değerlendirmesi" tab: an evidence-based second opinion on samples of the person's own code, next to the rule-based scores. */
export function RaterReviewTab({ assessmentId, skills, target, onOpenCode }: {
  assessmentId: number
  skills: SkillResult[]
  target: number
  onOpenCode: (path: string, line: number) => void
}) {
  const { user } = useAuth()
  const manager = isManager(user)
  const toast = useToast()
  const { data, error, loading, reload } = useLoad(() => api<CodeReviewResponse>(`/assessments/${assessmentId}/code-review`), [assessmentId])
  const [busy, setBusy] = useState(false)
  const status = data?.review?.status

  // poll while the review is queued / running
  useEffect(() => {
    if (status !== 'Pending' && status !== 'Running') return
    const t = setInterval(reload, 5000)
    return () => clearInterval(t)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [status])

  const request = async () => {
    setBusy(true)
    try {
      await post(`/assessments/${assessmentId}/code-review`)
      toast('Rater (EvalOps) değerlendirmesi sıraya alındı.')
      reload()
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    } finally {
      setBusy(false)
    }
  }

  if (loading && !data) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!data) return null

  if (!data.review) {
    return (
      <Card>
        <EmptyState title="Bu değerlendirme için Rater (EvalOps) incelemesi yok">
          {manager ? (
            !data.configured ? 'Değerlendirme motoru anahtarı tanımlı değil. Sistem yöneticisi Entegrasyonlar sayfasından ekleyebilir.'
              : !data.enabled ? 'Rater (EvalOps) değerlendirmesi kapalı. Entegrasyonlar sayfasından açılabilir.'
                : data.requireConsent && !data.consent ? "Çalışanın onayı yok. Onay, çalışan kaydındaki 'Geliştirici hesapları' bölümünden veya çalışanın Hesabım sayfasından verilir."
                  : 'Rater (EvalOps) incelemesi her analizde otomatik hazırlanır. Depoyu yeniden analiz edin.'
          ) : data.requireConsent && !data.consent ? (
            <>Rater (EvalOps) değerlendirmesi için onayınız yok, bu yüzden kodunuz değerlendirmeye gönderilmedi.
              İsterseniz <Link to="/account">Hesabım</Link> sayfasından onay verebilirsiniz; sonraki analizden itibaren hazırlanır.</>
          ) : 'Bu analiz için henüz Rater (EvalOps) değerlendirmesi hazırlanmadı. Bir sonraki analizde otomatik olarak oluşturulur.'}
        </EmptyState>
      </Card>
    )
  }

  const r = data.review
  const res = data.result
  const ruleScores = Object.fromEntries(skills.map((s) => [s.skill, s.score]))
  const [statusText, statusTone] = STATUS[r.status] ?? [r.status, '']

  return (
    <>
      <Card
        title="Rater (EvalOps) kod değerlendirmesi"
        actions={
          <div className="status-line">
            <Badge tone={statusTone}>{statusText}</Badge>
            {r.reused && <Badge tone="muted">aynı kod — önceki değerlendirme kullanıldı</Badge>}
            {isManager(user) && (r.status === 'Completed' || r.status === 'Failed') && (
              <button className="small" disabled={busy} onClick={request}>{busy ? '…' : 'Yeniden değerlendir'}</button>
            )}
          </div>
        }
      >
        <p className="muted small" style={{ marginTop: 0 }}>
          {manager ? 'Kişinin' : 'Sizin'} git blame'e göre kendi yazdığı{manager ? '' : 'nız'} {r.snippetCount} kod parçası ({r.linesSent} satır) Rater (EvalOps) ile değerlendirildi
          {r.redactions > 0 ? `; ${r.redactions} gizli bilgi gönderilmeden önce maskelendi` : ''}. Bu bir ikinci görüştür ve kural tabanlı puanlara karışmaz.
          {' '}Gelişim alanları <strong>Gelişim planı</strong> sekmesine de eklenir.
          {r.completedAt && <> · {fmtDate(r.completedAt)}</>}
        </p>
        {r.status === 'Failed' && <div className="error">{r.error}</div>}
        {(r.status === 'Pending' || r.status === 'Running') && (
          <div className="notice">Değerlendirme arka planda yapılıyor; bu sayfa birkaç saniyede bir yenilenir.{r.error ? ` Son deneme: ${r.error}` : ''}</div>
        )}
        {res && (
          <div className="review-head">
            <div className="stat review-score">
              <div className="stat-label">Rater'a göre genel yetkinlik</div>
              <div className="stat-value"><span className={scoreClass(res.overallScore, target)}>{res.overallScore}</span><small>/100</small></div>
              <div className="stat-hint">Tahmini seviye: <strong>{res.estimatedLevel || '—'}</strong> · güven {pct(res.confidence)}</div>
            </div>
            <div className="stat review-score">
              <div className="stat-label">Kural tabanlı analizle uyum</div>
              <div className="stat-value">{data.agreement.meanDifference == null ? '—' : `±${data.agreement.meanDifference.toLocaleString('tr-TR')}`}</div>
              <div className="stat-hint">
                {data.agreement.disagreements.length === 0 ? 'Alanlar arasında büyük fark yok' :
                  `Belirgin fark: ${data.agreement.disagreements.map((s) => SKILL_LABELS[s] ?? s).join(', ')}${manager ? ' — elle gözden geçirin' : ''}`}
              </div>
            </div>
            <div className="card" style={{ flex: 2, minWidth: 280, boxShadow: 'none' }}>
              <h4 style={{ marginTop: 0 }}>Özet</h4>
              <p style={{ margin: 0, lineHeight: 1.55 }}>{res.summary}</p>
              {res.aiUsageObservation && <p className="small muted" style={{ marginBottom: 0 }}><Badge tone="ai">AI</Badge> {res.aiUsageObservation}</p>}
            </div>
          </div>
        )}
      </Card>

      {res && (
        <>
          <Card title="Alan bazında: Rater (EvalOps) ve kural tabanlı analiz">
            <table className="review-table">
              <thead><tr><th>Alan</th><th>Rater</th><th>Kural tabanlı</th><th>Fark</th><th>Rater'ın gerekçesi</th></tr></thead>
              <tbody>
                {res.skills.map((s) => {
                  const rule = ruleScores[s.skill]
                  const diff = rule == null ? null : s.score - rule
                  return (
                    <tr key={s.skill}>
                      <td><strong>{SKILL_LABELS[s.skill] ?? s.skill}</strong></td>
                      <td style={{ minWidth: 120 }}><span className={`score ${scoreClass(s.score, target)}`}>{s.score}</span><ScoreBar score={s.score} target={target} /></td>
                      <td><span className={`score ${scoreClass(rule, target)}`}>{rule ?? '—'}</span></td>
                      <td>{diff == null ? '—' : <span className={`diff-pill ${Math.abs(diff) >= 30 ? 'bad' : Math.abs(diff) <= 10 ? 'good' : ''}`}>{diff > 0 ? '+' : ''}{diff}</span>}</td>
                      <td className="small">{s.rationale}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </Card>

          <div className="grid-2">
            <Card title="Güçlü yönler">
              <Notes notes={res.strengths} onOpenCode={onOpenCode} empty="Belirtilmedi." />
            </Card>
            <Card title={manager ? 'Gelişim alanları ve öğrenmesi gerekenler' : 'Gelişim alanlarınız ve öğrenmeniz gerekenler'}>
              <Notes notes={res.improvements} onOpenCode={onOpenCode} empty="Belirtilmedi." />
            </Card>
          </div>
        </>
      )}

      <Card title={`Gönderilen kod parçaları (${r.snippets.length})`}>
        <table className="snippet-list">
          <thead><tr><th>Dosya</th><th>Satırlar</th><th>Dil</th><th>Seçilme nedeni</th><th>AI satırı</th></tr></thead>
          <tbody>
            {r.snippets.map((s) => (
              <tr key={s.path + s.startLine}>
                <td className="mono"><button className="link code-link" onClick={() => onOpenCode(s.path, s.startLine)}>{s.path}</button>{s.isTest && <> <Badge>test</Badge></>}</td>
                <td>{s.startLine}–{s.endLine}</td>
                <td>{s.language}</td>
                <td>{s.reason}</td>
                <td>{s.aiLines > 0 ? <Badge tone="ai">{s.aiLines}/{s.ownedLines}</Badge> : <span className="muted">0</span>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </Card>
    </>
  )
}

/** Compact Rater (EvalOps) result on the summary tab: score, short summary and the top learning topics. */
export function RaterSummaryCard({ assessmentId, target, onOpen }: { assessmentId: number; target: number; onOpen: () => void }) {
  const { data } = useLoad(() => api<CodeReviewResponse>(`/assessments/${assessmentId}/code-review`), [assessmentId])
  const res = data?.result
  if (!res) return null
  const topics = res.improvements.map((n) => n.learn || n.text).slice(0, 3)
  return (
    <Card title="Rater (EvalOps) değerlendirmesi" actions={<button className="small" onClick={onOpen}>Ayrıntılar</button>}>
      <div className="rater-summary">
        <div className="stat review-score">
          <div className="stat-label">Genel yetkinlik</div>
          <div className="stat-value"><span className={scoreClass(res.overallScore, target)}>{res.overallScore}</span><small>/100</small></div>
          <div className="stat-hint">Tahmini seviye: <strong>{res.estimatedLevel || '—'}</strong></div>
        </div>
        <div style={{ flex: 1, minWidth: 240 }}>
          <p style={{ marginTop: 0, lineHeight: 1.55 }}>{res.summary}</p>
          {topics.length > 0 && (
            <>
              <div className="small muted">Öncelikli öğrenme konuları</div>
              <ul className="note-list compact">{topics.map((t, i) => <li key={i}>{t}</li>)}</ul>
            </>
          )}
        </div>
      </div>
    </Card>
  )
}

function Notes({ notes, onOpenCode, empty }: { notes: ReviewNote[]; onOpenCode: (path: string, line: number) => void; empty: string }) {
  if (notes.length === 0) return <p className="muted">{empty}</p>
  return (
    <ul className="note-list">
      {notes.map((n, i) => (
        <li key={i}>
          {n.severity && <><SeverityBadge severity={n.severity} />{' '}</>}
          {n.skill && <span className="muted small">{SKILL_LABELS[n.skill] ?? n.skill} · </span>}
          {n.text}
          {n.file && (
            <button className="link code-link" onClick={() => onOpenCode(n.file!, n.line ?? 1)}>
              {n.file.split('/').pop()}{n.line ? `:${n.line}` : ''}
            </button>
          )}
          {n.learn && <div className="small learn">Öğrenilecek konu: <strong>{n.learn}</strong></div>}
        </li>
      ))}
    </ul>
  )
}

interface AiUsageResponse {
  days: number
  accounts: DeveloperAccounts
  sources: {
    source: string; activeDays: number; sessions: number; linesAdded: number; linesRemoved: number; commits: number; pullRequests: number
    accepted: number; rejected: number; acceptRate: number | null; tokens: number; lastActivityAt: string | null; editor: string | null
  }[]
  editorActivity: null | {
    totalSeconds: number; activeDays: number; dailyAverageSeconds: number
    languages: { name: string; seconds: number }[]; editors: { name: string; seconds: number }[]
  }
  lastSync: string | null
}

const SOURCE_LABELS: Record<string, string> = { 'claude-code': 'Claude Code (organizasyon verisi)', copilot: 'GitHub Copilot' }
const hours = (s: number) => `${(s / 3600).toLocaleString('tr-TR', { maximumFractionDigits: 1 })} sa`

export function useAiUsage(employeeId: number) {
  return useLoad(() => api<AiUsageResponse>(`/employees/${employeeId}/ai-usage?days=30`), [employeeId])
}

/** AI tool accounts: usage imported from the vendors' admin APIs (last 30 days). */
export function AiAccountUsageCard({ employeeId }: { employeeId: number }) {
  const { data, error, loading } = useAiUsage(employeeId)
  if (loading && !data) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!data) return null
  const a = data.accounts
  return (
    <Card title="AI hesabı kullanım verileri (son 30 gün)">
      <div className="kv" style={{ maxWidth: 520, marginBottom: 12 }}>
        <span>AI aracı / hesabı</span><span>{a.aiTool ?? '—'}{a.aiAccount ? ` · ${a.aiAccount}` : ''}</span>
        <span>GitHub</span><span>{a.gitHubUsername ? `@${a.gitHubUsername}` : '—'}{a.gitHubVerifiedAt ? ' ✓' : ''}</span>
        <span>Son senkronizasyon</span><span>{fmtDate(data.lastSync)}</span>
      </div>
      {data.sources.length === 0 ? (
        <p className="muted small">
          Bu kişi için içe aktarılmış AI aracı verisi yok. Claude Code Analytics veya GitHub Copilot bağlantısı Entegrasyonlar
          sayfasından yapılır; eşleşme için çalışan kaydına AI hesabı e-postası / GitHub kullanıcı adı girilmelidir.
        </p>
      ) : (
        <div className="usage-grid">
          {data.sources.map((s) => (
            <div key={s.source} className="usage-card">
              <h4>{SOURCE_LABELS[s.source] ?? s.source}</h4>
              <div className="kv">
                {s.source === 'copilot' ? (
                  <>
                    <span>Son etkinlik</span><span>{fmtDate(s.lastActivityAt)}</span>
                    <span>Editör</span><span>{s.editor ?? '—'}</span>
                  </>
                ) : (
                  <>
                    <span>Aktif gün</span><span>{s.activeDays}</span>
                    <span>Oturum</span><span>{s.sessions}</span>
                    <span>AI'ın eklediği / sildiği satır</span><span>+{s.linesAdded} / −{s.linesRemoved}</span>
                    <span>Claude Code commit / PR</span><span>{s.commits} / {s.pullRequests}</span>
                    <span>Öneri kabul oranı</span><span>{pct(s.acceptRate)} ({s.accepted}/{s.accepted + s.rejected})</span>
                    <span>Token</span><span>{s.tokens.toLocaleString('tr-TR')}</span>
                  </>
                )}
              </div>
              {s.acceptRate != null && s.acceptRate > 0.95 && s.accepted >= 50 && (
                <p className="small" style={{ marginBottom: 0 }}><Badge tone="warn">dikkat</Badge> Önerilerin neredeyse tamamı reddedilmeden kabul edilmiş.</p>
              )}
            </div>
          ))}
        </div>
      )}
    </Card>
  )
}

/** Editor account (WakaTime): coding time, languages and editors of the last 14 days. */
export function EditorActivityCard({ employeeId }: { employeeId: number }) {
  const { data } = useAiUsage(employeeId)
  if (!data) return null
  const e = data.editorActivity
  return (
    <Card title="Editör aktivitesi (WakaTime, son 14 gün)">
      {!e ? (
        <p className="muted small" style={{ margin: 0 }}>
          {data.accounts.editor ? `Editör: ${data.accounts.editor}${data.accounts.editorAccount ? ` (${data.accounts.editorAccount})` : ''}. ` : ''}
          WakaTime anahtarı girilirse editördeki kodlama süresi ve dil dağılımı burada görünür.
        </p>
      ) : (
        <div className="usage-grid">
          <div className="usage-card">
            <div className="kv">
              <span>Toplam kodlama</span><span>{hours(e.totalSeconds)}</span>
              <span>Aktif gün</span><span>{e.activeDays}</span>
              <span>Günlük ortalama</span><span>{hours(e.dailyAverageSeconds)}</span>
            </div>
          </div>
          <div className="usage-card">
            <h4>Diller</h4>
            <Bars items={e.languages} />
          </div>
          <div className="usage-card">
            <h4>Editörler</h4>
            <Bars items={e.editors} />
          </div>
        </div>
      )}
    </Card>
  )
}

function Bars({ items }: { items: { name: string; seconds: number }[] }) {
  const max = Math.max(1, ...items.map((i) => i.seconds))
  return (
    <div className="bar-list">
      {items.map((i) => (
        <div key={i.name} className="row">
          <span>{i.name}</span>
          <span className="track"><i style={{ width: `${(100 * i.seconds) / max}%` }} /></span>
          <span className="muted">{hours(i.seconds)}</span>
        </div>
      ))}
    </div>
  )
}
