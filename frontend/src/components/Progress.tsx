import { api, fmtDate } from '../api'
import { learningFor } from '../learning'
import { Badge, Card, Loading, SeverityBadge, useLoad } from './ui'

export interface ChangeRow { id: number; ruleId: string; rule: string; filePath: string; line: number; message: string; severity: string }
export interface ChangesResponse {
  previous: null | { id: number; createdAt: string; commitSha: string | null }
  fixed: ChangeRow[]
  added: ChangeRow[]
  fixedCount: number
  addedCount: number
  unchanged: number
}

export const useChanges = (assessmentId: number) =>
  useLoad(() => api<ChangesResponse>(`/assessments/${assessmentId}/changes`), [assessmentId])

/**
 * "Neler değişti": fixed and new findings since the previous analysis of the same repository.
 * `onOpenCode` gets the assessment to open the file in (fixed findings live in the previous analysis).
 */
export function ChangesCard({ data, loading, self, onOpenCode }: {
  data: ChangesResponse | null
  loading: boolean
  self: boolean
  onOpenCode: (path: string, line: number, assessmentId?: number) => void
}) {
  const title = self ? 'İlerlemeniz' : 'Önceki analize göre değişim'
  if (loading && !data) return <Card title={title}><Loading /></Card>
  if (!data) return null
  if (!data.previous) {
    return (
      <Card title={title}>
        <p className="muted" style={{ margin: 0 }}>
          Karşılaştırılacak önceki bir analiz yok. Kod yeniden analiz edildiğinde düzeltilen ve yeni çıkan hatalar burada görünecek.
        </p>
      </Card>
    )
  }
  const prevId = data.previous.id
  const net = data.fixedCount - data.addedCount
  return (
    <Card title={title} actions={<span className="muted small">{fmtDate(data.previous.createdAt)} analizine göre</span>}>
      <div className="change-summary">
        <div className="change-stat good"><strong>{data.fixedCount}</strong><span>{self ? 'düzelttiğiniz hata' : 'düzeltilen hata'}</span></div>
        <div className={`change-stat ${data.addedCount > 0 ? 'bad' : ''}`}><strong>{data.addedCount}</strong><span>yeni hata</span></div>
        <div className="change-stat"><strong>{data.unchanged}</strong><span>devam eden</span></div>
        <p className="small muted" style={{ margin: 0, alignSelf: 'center' }}>
          {net > 0 ? (self ? 'Güzel ilerleme: hata sayınız azaldı.' : 'Hata sayısı azaldı.')
            : net < 0 ? (self ? 'Yeni hatalar düzeltilenlerden fazla; aşağıdaki yeni hatalara öncelik verin.' : 'Yeni hatalar düzeltilenlerden fazla.')
              : 'Hata sayısı değişmedi.'}
        </p>
      </div>
      {(data.fixed.length > 0 || data.added.length > 0) && (
        <div className="grid-2" style={{ marginTop: 12 }}>
          <ChangeList title={self ? 'Düzelttikleriniz' : 'Düzeltilenler'} rows={data.fixed} tone="good"
            onOpen={(r) => onOpenCode(r.filePath, r.line, prevId)} empty="Bu aralıkta düzeltilen hata yok." />
          <ChangeList title="Yeni çıkanlar" rows={data.added} tone="bad"
            onOpen={(r) => onOpenCode(r.filePath, r.line)} empty="Yeni hata yok." />
        </div>
      )}
    </Card>
  )
}

function ChangeList({ title, rows, tone, onOpen, empty }: { title: string; rows: ChangeRow[]; tone: string; onOpen: (r: ChangeRow) => void; empty: string }) {
  return (
    <div>
      <h4 style={{ margin: '0 0 8px' }}>{title}</h4>
      {rows.length === 0 ? <p className="muted small">{empty}</p> : (
        <ul className="note-list compact">
          {rows.slice(0, 12).map((r) => (
            <li key={r.id}>
              <Badge tone={tone}>{tone === 'good' ? '✓' : '+'}</Badge> <SeverityBadge severity={r.severity} /> {r.rule}
              <button className="link code-link" onClick={() => onOpen(r)}>{r.filePath.split('/').pop()}:{r.line}</button>
            </li>
          ))}
          {rows.length > 12 && <li className="muted small">… ve {rows.length - 12} tane daha</li>}
        </ul>
      )}
    </div>
  )
}

/** Small sparkline of the number of mistakes per analysis (oldest → newest). */
export function MistakeTrend({ points }: { points: { createdAt: string; mistakes: number }[] }) {
  if (points.length < 2) return null
  const w = 220, h = 44, pad = 4
  const max = Math.max(...points.map((p) => p.mistakes), 1)
  const xy = points.map((p, i) => [pad + (i * (w - 2 * pad)) / (points.length - 1), h - pad - (p.mistakes / max) * (h - 2 * pad)])
  const first = points[0].mistakes
  const last = points[points.length - 1].mistakes
  return (
    <div className="trend">
      <svg width={w} height={h} viewBox={`0 0 ${w} ${h}`} role="img" aria-label={`Hata sayısı ${first} → ${last}`}>
        <polyline fill="none" stroke="currentColor" strokeWidth="2" points={xy.map(([x, y]) => `${x},${y}`).join(' ')} />
        {xy.map(([x, y], i) => <circle key={i} cx={x} cy={y} r={i === xy.length - 1 ? 3.5 : 2} fill="currentColor" />)}
      </svg>
      <div className="small">
        <strong>{first} → {last}</strong>
        <div className="muted">{points.length} analizde hata sayısı</div>
      </div>
    </div>
  )
}

/** Learning resources for a competence area (opens in a new tab). */
export function LearningLinks({ skill }: { skill: string }) {
  const links = learningFor(skill)
  if (links.length === 0) return null
  return (
    <div className="learning small">
      <span className="muted">Öğrenme kaynakları:</span>{' '}
      {links.map((l, i) => (
        <span key={l.url}>
          {i > 0 && ' · '}
          <a href={l.url} target="_blank" rel="noopener noreferrer">{l.title}</a>
        </span>
      ))}
    </div>
  )
}
