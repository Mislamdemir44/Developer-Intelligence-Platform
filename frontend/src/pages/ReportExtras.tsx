import { useState } from 'react'
import { Bar, BarChart, CartesianGrid, Legend, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { api, fmtDate } from '../api'
import { Badge, Card, ErrorBox, Loading, Stat, useLoad } from '../components/ui'
import { Icons } from '../components/icons'

interface CoachSection { title: string; items: string[] }
interface CoachResponse { source: 'template' | 'claude'; sections: CoachSection[]; note: string | null; llmAvailable: boolean }

export function CoachCard({ assessmentId }: { assessmentId: number }) {
  const [llm, setLlm] = useState(false)
  const { data, error, loading } = useLoad(() => api<CoachResponse>(`/assessments/${assessmentId}/coach?llm=${llm}`), [assessmentId, llm])
  return (
    <Card
      title={<span style={{ display: 'inline-flex', gap: 8, alignItems: 'center' }}><span style={{ width: 18, height: 18, color: 'var(--ai)', display: 'inline-flex' }}><Icons.ai /></span>AI Koç — kişisel gelişim yorumu</span>}
      actions={
        <div className="row-actions no-print">
          {data?.source === 'claude' ? <Badge tone="ai">Claude ile yazıldı</Badge> : <Badge>Kanıt tabanlı şablon</Badge>}
          {data?.llmAvailable && (
            <button className="small" disabled={loading} onClick={() => setLlm(!llm)}>
              {llm ? 'Şablona dön' : 'Claude ile yeniden yaz'}
            </button>
          )}
        </div>
      }
    >
      {loading && !data && <Loading />}
      <ErrorBox error={error} />
      {data && (
        <>
          <div className="coach-sections">
            {data.sections.map((s) => (
              <div key={s.title} className="coach-section">
                <h4>{s.title}</h4>
                <ul>{s.items.map((i, n) => <li key={n}>{i}</li>)}</ul>
              </div>
            ))}
          </div>
          {data.note && <p className="muted small">{data.note}</p>}
          {!data.llmAvailable && (
            <p className="muted small no-print">
              İpucu: API ayarlarına <code>Coach:AnthropicApiKey</code> eklenirse bu yorum Claude ile daha doğal bir dille yeniden yazılabilir
              (yalnızca skorlar ve kural özetleri gönderilir, kaynak kod gönderilmez).
            </p>
          )}
        </>
      )}
    </Card>
  )
}

interface CommitRow { sha: string; date: string; title: string; aiTool: string | null; linesAdded: number; linesDeleted: number; filesChanged: number; testFilesChanged: number; repository: string | null }
interface CommitsResponse { total: number; aiCommits: number; testTouching: number; weeks: { week: string; ai: number; manual: number; linesAdded: number }[]; commits: CommitRow[] }

export function CommitsCard({ employeeId }: { employeeId: number }) {
  const { data, error, loading } = useLoad(() => api<CommitsResponse>(`/employees/${employeeId}/commits?take=40`), [employeeId])
  if (loading && !data) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!data || data.total === 0) return null
  return (
    <Card title="Commit geçmişi ve AI kullanımı">
      <div className="stats" style={{ marginBottom: 14 }}>
        <Stat label="Toplam commit" value={data.total} />
        <Stat label="AI destekli commit" value={data.aiCommits} hint={`%${Math.round((100 * data.aiCommits) / data.total)}`} />
        <Stat label="Test dosyasına dokunan" value={data.testTouching} hint={`%${Math.round((100 * data.testTouching) / data.total)}`} />
      </div>
      {data.weeks.length > 1 && (
        <ResponsiveContainer width="100%" height={200}>
          <BarChart data={data.weeks}>
            <CartesianGrid strokeDasharray="3 3" />
            <XAxis dataKey="week" tick={{ fontSize: 11 }} />
            <YAxis allowDecimals={false} />
            <Tooltip />
            <Legend />
            <Bar dataKey="manual" name="Manuel" stackId="c" fill="#6366f1" />
            <Bar dataKey="ai" name="AI destekli" stackId="c" fill="#a78bfa" />
          </BarChart>
        </ResponsiveContainer>
      )}
      <div className="commit-list">
        {data.commits.map((c) => (
          <div key={c.sha + (c.repository ?? '')} className="commit">
            <span className="sha">{c.sha.slice(0, 8)}</span>
            <span>
              {c.title} {c.aiTool && <Badge tone="ai">AI: {c.aiTool}</Badge>} {c.testFilesChanged > 0 && <Badge tone="good">test</Badge>}
              <div className="muted small">{c.repository} · {c.filesChanged} dosya</div>
            </span>
            <span className="meta"><span className="plus">+{c.linesAdded}</span> <span className="minus">−{c.linesDeleted}</span> · {fmtDate(c.date)}</span>
          </div>
        ))}
      </div>
    </Card>
  )
}
