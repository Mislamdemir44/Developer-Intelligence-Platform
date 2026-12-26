import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api, del, fmtDate, post, put } from '../api'
import { useToast } from '../components/toast'
import { isAdmin, useAuth } from '../auth'
import { Badge, Card, EmptyState, ErrorBox, Loading, Modal, PageHeader, RunStatusBadge, Stat, Tabs, useLoad } from '../components/ui'

interface RepoRow {
  id: number; name: string; url: string | null; localPath: string | null; branch: string | null
  lastAnalyzedAt: string | null; lastCommitSha: string | null
  lastRun: { id: number; status: string; queuedAt: string; completedAt: string | null; error: string | null; assessmentsCreated: number } | null
  autoAnalyzeHours: number | null
  nextAutoRunAt: string | null
  hasAccessToken?: boolean
  anonymizeAuthors?: boolean
}

const SCHEDULES: [number, string][] = [[0, 'Manuel'], [6, '6 saatte bir'], [12, '12 saatte bir'], [24, 'Günlük'], [168, 'Haftalık']]
interface RunRow {
  id: number; repository: string; status: string; queuedAt: string; startedAt: string | null; completedAt: string | null
  error: string | null; commits: number; files: number; lines: number; authors: number; assessmentsCreated: number; requestedBy: string | null
}
interface RunDetail extends RunRow {
  unmatchedAuthors: { Email: string; Name: string; Commits: number; LinesAdded: number }[]
  authorStats: { email: string; name: string; employeeId: number | null; commits: number; aiCommits: number; linesAdded: number; aiLinesAdded: number; testLinesAdded: number; aiCommitsFollowedUp: number }[]
}


export function RepositoriesPage() {
  const { user } = useAuth()
  const toast = useToast()
  const repos = useLoad(() => api<RepoRow[]>('/repositories'))
  const runs = useLoad(() => api<RunRow[]>('/analysis-runs?take=30'))
  const [form, setForm] = useState({ name: '', url: '', localPath: '', branch: '', accessToken: '', anonymize: false })
  const [error, setError] = useState<unknown>(null)
  const [detail, setDetail] = useState<RunDetail | null>(null)
  const [importMsg, setImportMsg] = useState<string | null>(null)
  const [tab, setTab] = useState<'repos' | 'runs'>('repos')
  const [adding, setAdding] = useState(false)
  const [tokenFor, setTokenFor] = useState<RepoRow | null>(null)
  const [tokenValue, setTokenValue] = useState('')

  const active = (runs.data ?? []).some((r) => r.status === 'Queued' || r.status === 'Running')
  useEffect(() => {
    if (!active) return
    const t = setInterval(() => { runs.reload(); repos.reload() }, 3000)
    return () => clearInterval(t)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [active])

  const create = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    try {
      await post('/repositories', { name: form.name, url: form.url || null, localPath: form.localPath || null, branch: form.branch || null,
        accessToken: form.accessToken || null, anonymizeAuthors: form.anonymize })
      setForm({ name: '', url: '', localPath: '', branch: '', accessToken: '', anonymize: false })
      setAdding(false)
      toast('Repo eklendi. "Analiz et" ile ilk analizi başlatabilirsiniz.')
      repos.reload()
    } catch (err) {
      setError(err)
    }
  }

  const analyze = async (id: number) => {
    setError(null)
    try {
      await post(`/repositories/${id}/analyze`)
      toast('Analiz kuyruğa alındı.')
      runs.reload()
      repos.reload()
    } catch (err) {
      setError(err)
    }
  }

  const schedule = async (id: number, hours: number) => {
    try {
      await put(`/repositories/${id}/schedule`, { hours })
      toast(hours ? 'Otomatik analiz planlandı.' : 'Otomatik analiz kapatıldı.')
      repos.reload()
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    }
  }

  const saveToken = async (token: string | null) => {
    if (!tokenFor) return
    try {
      await put(`/repositories/${tokenFor.id}/token`, { accessToken: token })
      toast(token ? 'Erişim anahtarı şifrelenerek kaydedildi.' : 'Erişim anahtarı silindi.')
      setTokenFor(null)
      setTokenValue('')
      repos.reload()
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    }
  }

  const anonymize = async (r: RepoRow) => {
    if (!window.confirm(`"${r.name}" dış (açık kaynak) repo olarak işaretlensin mi?\n\nBu repodan içe aktarılan kişiler ve analizlerdeki adlar ` +
      `kalıcı olarak takma adla ("Katkıcı 3F2A") gösterilir, e-posta adresleri gizlenir. Bu işlem geri alınamaz.`)) return
    try {
      const res = await put<{ employees: number }>(`/repositories/${r.id}/privacy`, { anonymizeAuthors: true })
      toast(`Anonimleştirildi: ${res?.employees ?? 0} kişi takma adla gösteriliyor.`)
      repos.reload()
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    }
  }

  const remove = async (r: RepoRow) => {
    if (!window.confirm(`"${r.name}" reposu silinsin mi?`)) return
    try {
      await del(`/repositories/${r.id}`)
      toast('Repo silindi.')
      repos.reload()
    } catch (err) {
      setError(err)
    }
  }

  const openRun = async (id: number) => {
    setImportMsg(null)
    setDetail(await api<RunDetail>(`/analysis-runs/${id}`))
  }

  const importAuthors = async (runId: number) => {
    try {
      const res = await post<{ created: number }>(`/analysis-runs/${runId}/import-authors`)
      setImportMsg(`${res.created} çalışan eklendi. Değerlendirme için repoyu tekrar analiz edin.`)
    } catch (err) {
      setError(err)
    }
  }

  const rows = repos.data ?? []
  const sourceLabel = (r: RepoRow) => {
    if (r.url) {
      try { const u = new URL(r.url); return { host: u.host, path: u.pathname.replace(/^\//, '').replace(/\.git$/, '') } } catch { return { host: '', path: r.url } }
    }
    const parts = (r.localPath ?? '').split(/[\\/]/).filter(Boolean)
    return { host: 'yerel klasör', path: parts.length > 3 ? `…/${parts.slice(-3).join('/')}` : r.localPath ?? '' }
  }

  return (
    <div className="page">
      <PageHeader
        title="Repolar"
        subtitle="Analiz edilen git repoları, otomatik analiz planı ve repo içgörüleri."
        actions={<button className="primary" onClick={() => { setError(null); setAdding(true) }}>+ Repo ekle</button>}
      />

      <Tabs active={tab} onChange={(t) => setTab(t as 'repos' | 'runs')} tabs={[
        { key: 'repos', label: 'Repolar', count: rows.length },
        { key: 'runs', label: 'Analiz geçmişi', count: runs.data?.length ?? null },
      ]} />

      {tab === 'repos' && (
        <Card>
          {repos.loading && !repos.data && <Loading />}
          <ErrorBox error={error ?? repos.error} />
          {rows.length > 0 && (
            <table>
              <thead><tr><th>Repo</th><th>Son analiz</th><th>Durum</th><th>Otomatik analiz</th><th style={{ textAlign: 'right' }}>İşlemler</th></tr></thead>
              <tbody>
                {rows.map((r) => {
                  const src = sourceLabel(r)
                  const busy = r.lastRun?.status === 'Queued' || r.lastRun?.status === 'Running'
                  return (
                    <tr key={r.id}>
                      <td>
                        <div className="repo-name">
                          <strong>{r.name}</strong>
                          {r.branch && <span className="chip">{r.branch}</span>}
                          {r.hasAccessToken && <span className="chip lock" title="Özel repo: erişim anahtarı şifreli olarak kayıtlı">özel</span>}
                          {r.anonymizeAuthors && <span className="chip" title="Dış / açık kaynak repo: kişiler takma adla gösterilir, e-postalar gizlidir">anonim</span>}
                        </div>
                        <div className="muted small mono ellipsis" title={r.url ?? r.localPath ?? ''}>{src.host && `${src.host} · `}{src.path}</div>
                      </td>
                      <td>
                        {r.lastAnalyzedAt ? fmtDate(r.lastAnalyzedAt) : <span className="muted">Henüz yok</span>}
                        {r.lastCommitSha && <div className="mono small muted">{r.lastCommitSha.slice(0, 8)}</div>}
                      </td>
                      <td>
                        {r.lastRun ? <RunStatusBadge status={r.lastRun.status} /> : <span className="muted">—</span>}
                        {r.lastRun?.status === 'Completed' && <div className="muted small">{r.lastRun.assessmentsCreated} değerlendirme</div>}
                        {r.lastRun?.error && <div className="error-text small" title={r.lastRun.error}>{r.lastRun.error.slice(0, 80)}</div>}
                      </td>
                      <td>
                        <select value={r.autoAnalyzeHours ?? 0} onChange={(e) => schedule(r.id, Number(e.target.value))} aria-label="Otomatik analiz sıklığı">
                          {SCHEDULES.map(([h, text]) => <option key={h} value={h}>{text}</option>)}
                        </select>
                        {r.nextAutoRunAt && <div className="muted small">sonraki: {fmtDate(r.nextAutoRunAt)}</div>}
                      </td>
                      <td>
                        <div className="row-actions end">
                          <button className="primary small" onClick={() => analyze(r.id)} disabled={busy}>{busy ? 'Analiz ediliyor…' : 'Analiz et'}</button>
                          <Link className="button-link secondary" to={`/repositories/${r.id}/insights`}>İçgörüler</Link>
                          {isAdmin(user) && r.url?.startsWith('https://') && (
                            <button className="small ghost" onClick={() => setTokenFor(r)}>{r.hasAccessToken ? 'Anahtarı değiştir' : 'Anahtar ekle'}</button>
                          )}
                          {isAdmin(user) && !r.anonymizeAuthors && r.url && (
                            <button className="small ghost" onClick={() => anonymize(r)} title="Açık kaynak / dış repo: kişileri takma adla göster">Anonimleştir</button>
                          )}
                          {isAdmin(user) && <button className="small ghost danger-text" onClick={() => remove(r)} title="Repoyu sil">Sil</button>}
                        </div>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          )}
          {repos.data && rows.length === 0 && (
            <EmptyState title="Henüz repo eklenmedi" action={<button className="primary" onClick={() => setAdding(true)}>+ İlk repoyu ekle</button>}>
              Git URL'si veya analiz servisinin erişebildiği bir klasör yolu ile repo ekleyin.
            </EmptyState>
          )}
        </Card>
      )}

      {tab === 'runs' && (
        <Card>
          <p className="muted small" style={{ marginTop: 0 }}>Ayrıntıları (yazar istatistikleri, eşleşmeyen yazarlar) görmek için bir satıra tıklayın.</p>
          <table>
            <thead><tr><th>#</th><th>Repo</th><th>Durum</th><th>Başlatan</th><th>Başlangıç</th><th>Bitiş</th><th>Commit</th><th>Dosya</th><th>Yazar</th><th>Değerlendirme</th></tr></thead>
            <tbody>
              {(runs.data ?? []).map((r) => (
                <tr key={r.id} className="clickable" onClick={() => openRun(r.id)}>
                  <td className="muted">{r.id}</td>
                  <td><strong>{r.repository}</strong></td>
                  <td><RunStatusBadge status={r.status} />{r.error && <div className="error-text small">{r.error.slice(0, 80)}</div>}</td>
                  <td className="small">{r.requestedBy ?? '—'}</td>
                  <td className="small">{fmtDate(r.queuedAt)}</td>
                  <td className="small">{fmtDate(r.completedAt)}</td>
                  <td>{r.commits}</td>
                  <td>{r.files}</td>
                  <td>{r.authors}</td>
                  <td>{r.assessmentsCreated}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {runs.data?.length === 0 && <EmptyState title="Henüz analiz çalıştırılmadı" />}
        </Card>
      )}

      {adding && (
        <Modal title="Yeni repo" onClose={() => setAdding(false)}
          footer={<><button onClick={() => setAdding(false)}>Vazgeç</button><button className="primary" form="repo-form">Repoyu ekle</button></>}>
          <form id="repo-form" className="form-grid" onSubmit={create}>
            <label className="span-2">Repo adı
              <input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required autoFocus placeholder="payment-gateway" />
              <span className="hint">AI asistanı proje klasör adıyla aynı olursa oturumlar otomatik eşleşir.</span>
            </label>
            <label className="span-2">Git URL
              <input value={form.url} onChange={(e) => setForm({ ...form, url: e.target.value })} placeholder="https://github.com/sirket/repo.git" />
            </label>
            <label>veya yerel klasör yolu
              <input value={form.localPath} onChange={(e) => setForm({ ...form, localPath: e.target.value })} placeholder="/repos/my-project" />
              <span className="hint">Analiz servisinin erişebildiği yol.</span>
            </label>
            <label>Branch
              <input value={form.branch} onChange={(e) => setForm({ ...form, branch: e.target.value })} placeholder="varsayılan" />
            </label>
            <label className="span-2">Erişim anahtarı (yalnızca özel repolar için)
              <input type="password" autoComplete="off" value={form.accessToken} onChange={(e) => setForm({ ...form, accessToken: e.target.value })}
                placeholder="ghp_… / glpat-… / Azure DevOps PAT" />
              <span className="hint">Yalnızca okuma yetkisi yeterlidir. Şifreli saklanır ve bir daha gösterilmez.</span>
            </label>
            <label className="span-2 check consent">
              <input type="checkbox" checked={form.anonymize} onChange={(e) => setForm({ ...form, anonymize: e.target.checked })} />
              <span>
                Dış / açık kaynak repo — kişileri takma adla göster
                <span className="hint"> Şirket dışı geliştiricilerin gerçek adları ve e-postaları hiçbir ekranda görünmez; karşılaştırma grubu olarak kullanılırlar.</span>
              </span>
            </label>
          </form>
          <ErrorBox error={error} />
        </Modal>
      )}

      {tokenFor && (
        <Modal title={`Erişim anahtarı — ${tokenFor.name}`} onClose={() => setTokenFor(null)}
          footer={<>
            {tokenFor.hasAccessToken && <button className="danger-btn" onClick={() => saveToken(null)}>Anahtarı sil</button>}
            <span style={{ flex: 1 }} />
            <button onClick={() => setTokenFor(null)}>Vazgeç</button>
            <button className="primary" disabled={!tokenValue.trim()} onClick={() => saveToken(tokenValue.trim())}>Kaydet</button>
          </>}>
          <p className="muted small" style={{ marginTop: 0 }}>
            GitHub, GitLab, Azure DevOps veya Bitbucket kişisel erişim anahtarı. Yalnızca okuma yetkisi yeterlidir; anahtar şifrelenerek saklanır,
            ekranlarda ve kayıtlarda görünmez.
          </p>
          <input type="password" autoComplete="off" autoFocus style={{ width: '100%' }} value={tokenValue} onChange={(e) => setTokenValue(e.target.value)}
            placeholder={tokenFor.hasAccessToken ? 'Yeni anahtar' : 'ghp_… / glpat-…'} />
        </Modal>
      )}

      {detail && (
        <Modal wide title={`Analiz #${detail.id} — ${detail.repository}`} onClose={() => setDetail(null)}>
          <div className="stats compact">
            <Stat label="Durum" value={<RunStatusBadge status={detail.status} />} />
            <Stat label="Commit" value={detail.commits} />
            <Stat label="Dosya" value={detail.files} />
            <Stat label="Satır" value={detail.lines.toLocaleString('tr-TR')} />
            <Stat label="Değerlendirme" value={detail.assessmentsCreated} />
          </div>
          {detail.unmatchedAuthors.length > 0 && (
            <div className="notice small" style={{ margin: '14px 0' }}>
              <strong>{detail.unmatchedAuthors.length} git yazarı hiçbir çalışanla eşleşmedi.</strong> Bir çalışanın farklı e-postasıysa çalışan
              kaydına "ek git e-postası" olarak ekleyin; yeni kişilerse toplu olarak çalışan oluşturup analizi tekrar çalıştırın.
              <div className="row-actions" style={{ marginTop: 8 }}>
                <button className="primary small" onClick={() => importAuthors(detail.id)}>Eşleşmeyenleri çalışan olarak ekle</button>
                {importMsg && <span>{importMsg}</span>}
              </div>
            </div>
          )}
          <h4>Git yazar istatistikleri</h4>
          <table>
            <thead><tr><th>Yazar</th><th>Eşleşme</th><th>Commit</th><th>AI commit</th><th>Eklenen satır</th><th>AI satırı</th><th>Test satırı</th><th>AI sonrası düzeltme</th></tr></thead>
            <tbody>
              {detail.authorStats.map((a) => (
                <tr key={a.email}>
                  <td>{a.name}<div className="muted small">{a.email}</div></td>
                  <td>{a.employeeId ? <Link to={`/employees/${a.employeeId}`}><Badge tone="good">çalışan</Badge></Link> : <Badge tone="warn">eşleşmedi</Badge>}</td>
                  <td>{a.commits}</td><td>{a.aiCommits}</td><td>{a.linesAdded}</td><td>{a.aiLinesAdded}</td><td>{a.testLinesAdded}</td><td>{a.aiCommitsFollowedUp}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </Modal>
      )}
    </div>
  )
}
