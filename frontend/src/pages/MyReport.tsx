import { useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api, fmtDate, post, SKILL_LABELS, type EvidenceItem, type RecommendationItem } from '../api'
import { Badge, Card, EmptyState, ErrorBox, Loading, PageHeader, SeverityBadge, Tabs, useLoad } from '../components/ui'
import { CodeViewer } from '../components/CodeViewer'
import { ChangesCard, LearningLinks, MistakeTrend, useChanges } from '../components/Progress'
import { label, PRIORITY_LABELS, PRIORITY_TONES } from '../labels'

/*
 * The employee's own report. An employee only sees what concerns them:
 *  - the opinions about their code (Görüşler),
 *  - the places where they made mistakes, down to the code line (Hatalarım),
 *  - the recommendations given to them (Tavsiyeler).
 * No level / criteria / target / AI-usage information; the API does not return it to employees either.
 */

interface MyHistoryItem { id: number; createdAt: string; repository: string | null; commitSha?: string | null; mistakes?: number }
interface MyReport {
  id: number
  createdAt: string
  repository: string | null
  commitSha: string | null
  summary: string
  skills: { skill: string; findingCount: number; positiveCount: number }[]
  ruleAdvice: Record<string, string>
  evidence: EvidenceItem[]
  recommendations: RecommendationItem[]
}
interface Note { text: string; file: string | null; line: number | null; severity: string | null; skill?: string | null; learn?: string | null }
interface MyReview {
  active: boolean
  requireConsent: boolean
  consent: boolean
  review: null | { status: string; completedAt: string | null; snippetCount: number; linesSent: number; redactions: number }
  result: null | { summary: string; skills: { skill: string; rationale: string }[]; strengths: Note[]; improvements: Note[] }
}

type MyTab = 'opinions' | 'mistakes' | 'advice'
const MY_TABS: MyTab[] = ['opinions', 'mistakes', 'advice']

export function MyReportPage({ employeeId }: { employeeId: number }) {
  const history = useLoad(() => api<MyHistoryItem[]>(`/assessments/employee/${employeeId}`), [employeeId])
  const [selected, setSelected] = useState<number | null>(null)

  useEffect(() => {
    if (history.data && history.data.length > 0) setSelected(history.data[history.data.length - 1].id)
    else setSelected(null)
  }, [history.data])

  return (
    <div className="page">
      <PageHeader
        title="Raporum"
        subtitle="Kodunuz hakkındaki görüşler, hata yaptığınız yerler ve size özel tavsiyeler."
        actions={history.data && history.data.length > 1 && (
          <select value={selected ?? ''} onChange={(ev) => setSelected(Number(ev.target.value))} aria-label="Değerlendirme">
            {[...history.data].reverse().map((h, i) => (
              <option key={h.id} value={h.id}>{i === 0 ? 'Son değerlendirme · ' : ''}{fmtDate(h.createdAt)}{h.repository ? ` · ${h.repository}` : ''}</option>
            ))}
          </select>
        )}
      />
      {history.loading && !history.data && <Loading />}
      {history.error ? <ErrorBox error={history.error} /> : null}
      {history.data && history.data.length === 0 && (
        <Card>
          <EmptyState title="Henüz değerlendirmeniz yok">
            Kodunuz analiz edildiğinde hakkınızdaki görüşler, hata yaptığınız yerler ve tavsiyeler burada görünecek.
          </EmptyState>
        </Card>
      )}
      {selected && <MyReportBody assessmentId={selected} history={history.data ?? []} />}
    </div>
  )
}

function MyReportBody({ assessmentId, history }: { assessmentId: number; history: MyHistoryItem[] }) {
  const { data: r, error, loading, reload } = useLoad(() => api<MyReport>(`/assessments/${assessmentId}`), [assessmentId])
  const review = useLoad(() => api<MyReview>(`/assessments/${assessmentId}/code-review`), [assessmentId])
  const changes = useChanges(assessmentId)
  const [params, setParams] = useSearchParams()
  const tabParam = params.get('tab') as MyTab | null
  const tab: MyTab = tabParam && MY_TABS.includes(tabParam) ? tabParam : 'opinions'
  const setTab = (t: string) => setParams((p) => { const n = new URLSearchParams(p); if (t === 'opinions') n.delete('tab'); else n.set('tab', t); return n }, { replace: true })
  const [viewer, setViewer] = useState<{ path: string; line: number; assessmentId?: number } | null>(null)
  const [skill, setSkill] = useState('')
  const [positive, setPositive] = useState(false)

  const evidence = useMemo(
    () => (r?.evidence ?? []).filter((x) => x.isPositive === positive && (!skill || x.skill === skill)),
    [r, skill, positive],
  )

  if (loading && !r) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!r) return null

  const mistakes = r.evidence.filter((x) => !x.isPositive).length
  const open = r.recommendations.filter((x) => !x.completed).length
  const openCode = (path: string, line: number, inAssessment?: number) => setViewer({ path, line, assessmentId: inAssessment })
  const newIds = new Set((changes.data?.added ?? []).map((x) => x.id))
  // trend of the same repository, oldest → newest, up to the selected analysis
  const repoHistory = history.filter((h) => h.repository === r.repository && h.mistakes != null && h.createdAt <= r.createdAt)
  const toggle = async (id: number) => {
    await post(`/assessments/recommendations/${id}/toggle`)
    reload()
  }

  return (
    <>
      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'opinions', label: 'Görüşler' },
        { key: 'mistakes', label: 'Hatalarım', count: mistakes || null },
        { key: 'advice', label: 'Tavsiyeler', count: open || null },
      ]} />

      {tab === 'opinions' && (
        <>
          <Card>
            <p className="summary" style={{ marginTop: 0 }}>{r.summary}</p>
            <p className="muted small" style={{ marginBottom: 0 }}>
              {r.repository}{r.commitSha && ` @ ${r.commitSha.slice(0, 8)}`} · {fmtDate(r.createdAt)}
            </p>
          </Card>
          <ChangesCard data={changes.data} loading={changes.loading} self onOpenCode={openCode} />
          {repoHistory.length > 1 && (
            <Card title="Hata sayınızın gelişimi">
              <MistakeTrend points={repoHistory.map((h) => ({ createdAt: h.createdAt, mistakes: h.mistakes ?? 0 }))} />
            </Card>
          )}
          <RaterOpinions data={review.data} loading={review.loading} onOpenCode={openCode} />
        </>
      )}

      {tab === 'mistakes' && (
        <Card
          title={positive ? `İyi yaptığınız yerler (${evidence.length})` : `Hata yaptığınız yerler (${evidence.length})`}
          actions={
            <div className="toggle">
              <div className="segmented">
                <button className={!positive ? 'active' : ''} onClick={() => setPositive(false)}>Hatalar</button>
                <button className={positive ? 'active' : ''} onClick={() => setPositive(true)}>İyi yaptıklarım</button>
              </div>
              <select value={skill} onChange={(e) => setSkill(e.target.value)} aria-label="Alan filtresi">
                <option value="">Tüm alanlar</option>
                {r.skills.map((s) => <option key={s.skill} value={s.skill}>{SKILL_LABELS[s.skill] ?? s.skill}</option>)}
              </select>
            </div>
          }
        >
          {!positive && <p className="muted small" style={{ marginTop: 0 }}>Konuma tıklayınca ilgili kod, hatalı satır işaretli olarak açılır.</p>}
          <table className="evidence my-evidence">
            <thead><tr><th>Önem</th><th>Sorun</th><th>Konum</th><th>Açıklama ve nasıl düzeltilir</th></tr></thead>
            <tbody>
              {evidence.slice(0, 300).map((x) => (
                <tr key={x.id}>
                  <td>
                    {x.isPositive ? <Badge tone="good">İyi</Badge> : <SeverityBadge severity={x.severity} />}
                    {newIds.has(x.id) && <div style={{ marginTop: 4 }}><Badge tone="warn">yeni</Badge></div>}
                  </td>
                  <td><strong>{x.rule}</strong><div className="small muted">{SKILL_LABELS[x.skill] ?? x.skill}</div></td>
                  <td className="mono small">
                    <button className="link code-link" onClick={() => openCode(x.filePath, x.line)} title="Kodu aç">{x.filePath}:{x.line}</button>
                  </td>
                  <td>
                    {x.message}
                    {x.snippet && <div className="mono small muted snippet">{x.snippet}</div>}
                    {!x.isPositive && r.ruleAdvice[x.ruleId] && <div className="small advice">Nasıl düzeltilir: {r.ruleAdvice[x.ruleId]}</div>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          {evidence.length === 0 && (
            <EmptyState title={positive ? 'Kayıt yok' : 'Bu filtrede hata yok'}>
              {positive ? 'Seçili alanda kayıt bulunmuyor.' : 'Seçili alanda hatalı bir yer bulunmadı.'}
            </EmptyState>
          )}
          {evidence.length > 300 && <p className="muted small">İlk 300 kayıt gösteriliyor.</p>}
        </Card>
      )}

      {tab === 'advice' && (
        <Card title="Size özel tavsiyeler" actions={<span className="muted small">{r.recommendations.length - open}/{r.recommendations.length} tamamlandı</span>}>
          <p className="muted small" style={{ marginTop: 0 }}>
            Bitirdiğiniz adımı "tamamlandı" olarak işaretleyin; aynı kod yeniden analiz edildiğinde işaretiniz korunur.
          </p>
          {r.recommendations.length === 0 && <EmptyState title="Şu an tavsiye yok">Kodunuzda öncelikli bir gelişim alanı bulunmadı.</EmptyState>}
          <ol className="recs">
            {r.recommendations.map((rec) => (
              <li key={rec.id} className={rec.completed ? 'done' : ''}>
                <div className="rec-head">
                  <Badge tone={PRIORITY_TONES[rec.priority]}>{label(PRIORITY_LABELS, rec.priority)}</Badge>
                  {rec.source === 'rater' && <Badge tone="ai">Rater (EvalOps)</Badge>}
                  <strong>{rec.title}</strong>
                  <span className="muted small">{SKILL_LABELS[rec.skill] ?? rec.skill}</span>
                  <label className="small check"><input type="checkbox" checked={rec.completed} onChange={() => toggle(rec.id)} /> tamamlandı</label>
                </div>
                <p className="small">
                  {rec.detail}
                  {rec.filePath && <> <button className="link code-link" onClick={() => openCode(rec.filePath!, rec.line ?? 1)}>kodu göster</button></>}
                </p>
                <LearningLinks skill={rec.skill} />
              </li>
            ))}
          </ol>
        </Card>
      )}

      {viewer && <CodeViewer assessmentId={viewer.assessmentId ?? r.id} path={viewer.path} line={viewer.line} onClose={() => setViewer(null)} />}
    </>
  )
}

function RaterOpinions({ data, loading, onOpenCode }: { data: MyReview | null; loading: boolean; onOpenCode: (path: string, line: number) => void }) {
  if (loading && !data) return <Card title="Rater (EvalOps) görüşü"><Loading /></Card>
  if (!data) return null
  const res = data.result
  if (!res) {
    const pending = data.review && (data.review.status === 'Pending' || data.review.status === 'Running')
    return (
      <Card title="Rater (EvalOps) görüşü">
        <p className="muted" style={{ margin: 0 }}>
          {pending ? 'Kodunuz değerlendiriliyor; görüş birkaç dakika içinde burada olacak.'
            : data.requireConsent && !data.consent ? <>Rater (EvalOps) değerlendirmesine onay vermediğiniz için kodunuz değerlendirilmedi. İsterseniz <Link to="/account">Hesabım</Link> sayfasından onay verebilirsiniz.</>
              : 'Bu analiz için henüz Rater (EvalOps) görüşü yok.'}
        </p>
      </Card>
    )
  }
  return (
    <>
      <Card title="Rater (EvalOps) görüşü">
        <p style={{ marginTop: 0, lineHeight: 1.6 }}>{res.summary}</p>
        {data.review && (
          <p className="muted small" style={{ marginBottom: 0 }}>
            Sizin yazdığınız {data.review.snippetCount} kod parçası ({data.review.linesSent} satır) incelendi
            {data.review.redactions > 0 ? `; ${data.review.redactions} gizli bilgi gönderilmeden önce maskelendi` : ''}
            {data.review.completedAt && ` · ${fmtDate(data.review.completedAt)}`}.
          </p>
        )}
      </Card>
      <div className="grid-2">
        <Card title="Güçlü yönleriniz"><Notes notes={res.strengths} onOpenCode={onOpenCode} /></Card>
        <Card title="Gelişim alanlarınız ve öğrenmeniz gerekenler"><Notes notes={res.improvements} onOpenCode={onOpenCode} /></Card>
      </div>
      {res.skills.length > 0 && (
        <Card title="Alanlara göre görüşler">
          <ul className="note-list">
            {res.skills.map((s) => <li key={s.skill}><strong>{SKILL_LABELS[s.skill] ?? s.skill}:</strong> {s.rationale}</li>)}
          </ul>
        </Card>
      )}
    </>
  )
}

function Notes({ notes, onOpenCode }: { notes: Note[]; onOpenCode: (path: string, line: number) => void }) {
  if (notes.length === 0) return <p className="muted">Belirtilmedi.</p>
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
