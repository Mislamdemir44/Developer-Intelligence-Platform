import { useEffect, useMemo, useRef, useState } from 'react'
import { api, fmtDate } from '../api'
import { Badge, ErrorBox, Loading, SeverityBadge } from './ui'

interface SourceLine { n: number; text: string; email: string | null; sha: string | null; isAi: boolean; isEmployee: boolean }
interface CommitInfo { sha: string; authorName: string; authorEmail: string; date: string; title: string; aiTool: string | null }
interface FileFinding {
  id: number; ruleId: string; rule: string; advice: string; skill: string; severity: string
  isPositive: boolean; isAiLine: boolean; line: number; message: string
}
/** employee = true when the API returned the employee's reduced view (no AI markers, no other people's commits). */
interface SourceView { path: string; rev: string; lines: SourceLine[]; commits: CommitInfo[]; findings: FileFinding[]; employee?: boolean }


/** Modal that shows a file at the analysed commit, with blame, AI ownership and the findings of this assessment. */
export function CodeViewer({ assessmentId, path, line, onClose }: { assessmentId: number; path: string; line: number; onClose: () => void }) {
  const [data, setData] = useState<SourceView | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [active, setActive] = useState(line)
  const [onlyMine, setOnlyMine] = useState(false)
  const self = !!data?.employee
  const rowRefs = useRef<Record<number, HTMLTableRowElement | null>>({})

  useEffect(() => {
    setData(null)
    setError(null)
    api<SourceView>(`/assessments/${assessmentId}/source?path=${encodeURIComponent(path)}`).then(setData).catch(setError)
  }, [assessmentId, path])

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])

  useEffect(() => {
    rowRefs.current[active]?.scrollIntoView({ block: 'center' })
  }, [active, data])

  const commits = useMemo(() => new Map((data?.commits ?? []).map((c) => [c.sha, c])), [data])
  const findingsByLine = useMemo(() => {
    const m = new Map<number, FileFinding[]>()
    for (const f of data?.findings ?? []) m.set(f.line, [...(m.get(f.line) ?? []), f])
    return m
  }, [data])
  const activeFindings = findingsByLine.get(active) ?? []
  const stats = useMemo(() => {
    const lines = data?.lines ?? []
    return {
      total: lines.length,
      mine: lines.filter((l) => l.isEmployee).length,
      ai: lines.filter((l) => l.isAi).length,
    }
  }, [data])

  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="modal code-modal" onClick={(e) => e.stopPropagation()}>
        <header className="modal-header">
          <div>
            <div className="mono">{path}</div>
            {data && (
              <div className="muted small">
                commit {data.rev.slice(0, 8)} · {stats.total} satır · {self ? 'sizin yazdığınız' : 'bu çalışanın'} satırlar: {stats.mine}
                {!self && <> · AI commit'lerinden: {stats.ai}</>}
              </div>
            )}
          </div>
          <div className="row-actions">
            <label className="small check"><input type="checkbox" checked={onlyMine} onChange={(e) => setOnlyMine(e.target.checked)} /> yalnızca {self ? 'benim' : 'bu çalışanın'} satırlarını vurgula</label>
            <button onClick={onClose}>Kapat (Esc)</button>
          </div>
        </header>

        {!data && !error && <Loading />}
        <ErrorBox error={error} />

        {data && (
          <div className="code-layout">
            <div className="code-scroll">
              <table className="code">
                <tbody>
                  {data.lines.map((l) => {
                    const fs = findingsByLine.get(l.n)
                    const c = l.sha ? commits.get(l.sha) : undefined
                    const cls = [
                      l.n === active ? 'active' : '',
                      fs?.some((f) => !f.isPositive) ? 'has-finding' : fs ? 'has-positive' : '',
                      l.isEmployee ? 'mine' : onlyMine ? 'dim' : '',
                      l.isAi ? 'ai' : '',
                    ].join(' ')
                    return (
                      <tr key={l.n} ref={(el) => { rowRefs.current[l.n] = el }} className={cls} onClick={() => setActive(l.n)}
                        title={c ? `${c.authorName} · ${fmtDate(c.date)} · ${c.title}${c.aiTool ? ` · AI: ${c.aiTool}` : ''}` : ''}>
                        <td className="ln">{l.n}</td>
                        <td className="gut">
                          {l.isAi && <span className="ai-dot" title="AI destekli commit">AI</span>}
                          {fs && <span className={`marker ${fs.some((f) => !f.isPositive) ? 'bad' : 'good'}`}>●</span>}
                        </td>
                        <td className="src"><pre>{l.text || ' '}</pre></td>
                      </tr>
                    )
                  })}
                </tbody>
              </table>
            </div>

            <aside className="code-side">
              <h4>Satır {active}</h4>
              {(() => {
                const l = data.lines[active - 1]
                const c = l?.sha ? commits.get(l.sha) : undefined
                return c ? (
                  <div className="small">
                    <div><strong>{c.authorName}</strong> <span className="muted">{c.authorEmail}</span></div>
                    <div className="muted">{fmtDate(c.date)} · {c.sha.slice(0, 8)}</div>
                    <div>{c.title}</div>
                    {c.aiTool && <Badge tone="ai">AI: {c.aiTool}</Badge>}
                  </div>
                ) : <div className="muted small">Commit bilgisi yok.</div>
              })()}

              {activeFindings.length > 0 && (
                <>
                  <h4>Bu satırdaki bulgular</h4>
                  {activeFindings.map((f) => (
                    <div key={f.id} className="finding-card">
                      <div className="rec-head">
                        {f.isPositive ? <Badge tone="good">olumlu</Badge> : <SeverityBadge severity={f.severity} />}
                        <code>{f.ruleId}</code> <strong>{f.rule}</strong>
                      </div>
                      <p className="small">{f.message}</p>
                      {f.advice && <p className="small muted">Öneri: {f.advice}</p>}
                    </div>
                  ))}
                </>
              )}

              <h4>Dosyadaki tüm bulgular ({data.findings.length})</h4>
              <ul className="plain">
                {data.findings.map((f) => (
                  <li key={f.id}>
                    <button className={`link finding-link ${f.line === active ? 'current' : ''}`} onClick={() => setActive(f.line)}>
                      {f.isPositive ? '＋' : '●'} satır {f.line}: {f.rule}
                    </button>
                  </li>
                ))}
              </ul>
              <div className="legend small">
                <div><span className="swatch mine" /> {self ? 'sizin yazdığınız' : 'bu çalışanın yazdığı'} satır</div>
                {!self && <div><span className="swatch ai" /> AI destekli commit'ten gelen satır</div>}
                <div><span className="swatch finding" /> bulgu</div>
              </div>
            </aside>
          </div>
        )}
      </div>
    </div>
  )
}
