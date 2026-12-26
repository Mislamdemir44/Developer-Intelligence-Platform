import { useMemo, useState, type FormEvent, type ReactNode } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api, del, LEVELS, num, pct, post, put, SKILL_LABELS, SPECIALTIES, type EmployeeRow } from '../api'
import { isAdmin, useAuth } from '../auth'
import { AccountsForm, accountsFrom, emptyAccounts, type AccountsValue } from '../components/AccountsForm'
import { Card, DependencyBadge, EmptyState, ErrorBox, Loading, Modal, PageHeader, scoreClass, useLoad } from '../components/ui'

interface Department { id: number; name: string; teams: { id: number; name: string }[] }

const empty = { fullName: '', email: '', gitEmails: '', position: '', level: 'Mid', specialty: 'auto', teamId: '', loginPassword: '' }

export function EmployeesPage() {
  const { user } = useAuth()
  const navigate = useNavigate()
  const list = useLoad(() => api<EmployeeRow[]>('/employees'))
  const depts = useLoad(() => api<Department[]>('/departments'))
  const [form, setForm] = useState(empty)
  const [accounts, setAccounts] = useState<AccountsValue>(emptyAccounts)
  const [editHasWaka, setEditHasWaka] = useState(false)
  const [editId, setEditId] = useState<number | null>(null)
  const [showForm, setShowForm] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const [filter, setFilter] = useState('')
  const [onlyAssessed, setOnlyAssessed] = useState(true)
  const [teamFilter, setTeamFilter] = useState('')
  const [sort, setSort] = useState<{ key: string; dir: 'asc' | 'desc' }>({ key: 'quality', dir: 'asc' })

  const teams = (depts.data ?? []).flatMap((d) => d.teams.map((t) => ({ ...t, label: `${d.name} / ${t.name}` })))

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    const body = {
      ...form, teamId: form.teamId ? Number(form.teamId) : null, loginPassword: form.loginPassword || null,
      gitHubUsername: accounts.gitHubUsername || null, aiTool: accounts.aiTool || null, aiAccount: accounts.aiAccount || null,
      editor: accounts.editor || null, editorAccount: accounts.editorAccount || null,
      wakaTimeApiKey: accounts.wakaTimeApiKey, aiReviewConsent: accounts.aiReviewConsent, weeklyDigest: accounts.weeklyDigest,
    }
    try {
      if (editId) await put(`/employees/${editId}`, body)
      else await post('/employees', body)
      setForm(empty)
      setEditId(null)
      setShowForm(false)
      list.reload()
    } catch (err) {
      setError(err)
    }
  }

  const edit = (e: EmployeeRow) => {
    setForm({ fullName: e.fullName, email: e.email, gitEmails: e.gitEmails, position: e.position, level: e.level, specialty: e.specialty, teamId: e.teamId ? String(e.teamId) : '', loginPassword: '' })
    setAccounts(accountsFrom(e))
    setEditHasWaka(!!e.hasWakaTimeKey)
    setEditId(e.id)
    setShowForm(true)
  }

  const remove = async (e: EmployeeRow) => {
    if (!window.confirm(`${e.fullName} ve tüm değerlendirmeleri silinsin mi?`)) return
    try {
      await del(`/employees/${e.id}`)
      list.reload()
    } catch (err) {
      setError(err)
    }
  }

  const rows = useMemo(() => {
    const base = (list.data ?? []).filter((e) =>
      `${e.fullName} ${e.email} ${e.team ?? ''}`.toLowerCase().includes(filter.toLowerCase()) &&
      (!onlyAssessed || (e.latest && e.latest.codeQualityScore !== null)) &&
      (!teamFilter || e.team === teamFilter))
    const val = (e: EmployeeRow): number | string => {
      switch (sort.key) {
        case 'name': return e.fullName.toLowerCase()
        case 'quality': return e.latest?.codeQualityScore ?? -1
        case 'fit': return e.latest?.benchmarkFit ?? -1
        case 'ai': return e.latest?.aiUsageRatio ?? -1
        case 'aiCode': return e.latest?.aiCodeScore ?? -1
        case 'confidence': return e.latest?.confidence ?? -1
        default: return 0
      }
    }
    return [...base].sort((a, b) => {
      const x = val(a), y = val(b)
      const c = x < y ? -1 : x > y ? 1 : 0
      return sort.dir === 'asc' ? c : -c
    })
  }, [list.data, filter, onlyAssessed, teamFilter, sort])

  const teamNames = [...new Set((list.data ?? []).map((e) => e.team).filter((t): t is string => !!t))]
  const hiddenCount = (list.data?.length ?? 0) - rows.length

  const Th = ({ k, children }: { k: string; children: ReactNode }) => (
    <th className="sortable" onClick={() => setSort({ key: k, dir: sort.key === k && sort.dir === 'desc' ? 'asc' : 'desc' })}>
      {children}{sort.key === k && <span className="sort">{sort.dir === 'desc' ? '▼' : '▲'}</span>}
    </th>
  )

  const exportCsv = () => {
    const header = ['Ad', 'E-posta', 'Seviye', 'Takım', 'Kod kalitesi', 'Seviye uyumu', 'Kanıta göre seviye', 'AI kullanımı', 'AI kodu', 'Elle yazılan', 'AI bağımlılığı', 'Güvenilirlik', 'Zayıf alanlar']
    const lines = rows.map((e) => [
      e.fullName, e.email, e.level, e.team ?? '', e.latest?.codeQualityScore ?? '', e.latest?.benchmarkFit ?? '', e.latest?.suggestedLevel ?? '',
      e.latest?.aiUsageRatio != null ? Math.round(e.latest.aiUsageRatio * 100) : '', e.latest?.aiCodeScore ?? '', e.latest?.humanCodeScore ?? '',
      e.latest?.aiDependency ?? '', e.latest ? Math.round(e.latest.confidence * 100) : '',
      (e.latest?.weakest ?? []).map((w) => `${SKILL_LABELS[w.skill] ?? w.skill} ${w.score}`).join(' | '),
    ])
    const csv = [header, ...lines].map((r) => r.map((v) => `"${String(v).replace(/"/g, '""')}"`).join(';')).join('\r\n')
    const blob = new Blob(['\ufeff' + csv], { type: 'text/csv;charset=utf-8' })
    const a = document.createElement('a')
    a.href = URL.createObjectURL(blob)
    a.download = `calisanlar-${new Date().toISOString().slice(0, 10)}.csv`
    a.click()
    URL.revokeObjectURL(a.href)
  }

  return (
    <div className="page">
      <PageHeader
        title="Çalışanlar"
        subtitle="Kanıta dayalı yetkinlik, eksik alanlar ve AI kullanımı. Sıralamak için sütun başlıklarına tıklayın."
        actions={isAdmin(user) && <button className="primary" onClick={() => { setForm(empty); setAccounts(emptyAccounts); setEditHasWaka(false); setEditId(null); setError(null); setShowForm(true) }}>+ Çalışan ekle</button>}
      />

      {showForm && (
        <Modal wide title={editId ? 'Çalışanı düzenle' : 'Yeni çalışan'} onClose={() => setShowForm(false)}
          footer={<><button onClick={() => setShowForm(false)}>Vazgeç</button><button className="primary" form="employee-form">{editId ? 'Kaydet' : 'Çalışanı ekle'}</button></>}>
          <form id="employee-form" className="form-grid" onSubmit={submit}>
            <label>Ad soyad<input autoFocus value={form.fullName} onChange={(e) => setForm({ ...form, fullName: e.target.value })} required /></label>
            <label>E-posta<input type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} required /></label>
            <label className="span-2">
              Ek git e-postaları

              <input value={form.gitEmails} onChange={(e) => setForm({ ...form, gitEmails: e.target.value })} placeholder="ahmet@users.noreply.github.com" />
              <span className="hint">Commit'lerde kullanılan diğer e-postalar, virgülle ayırın.</span>
            </label>
            <label>Pozisyon<input value={form.position} onChange={(e) => setForm({ ...form, position: e.target.value })} placeholder="Senior .NET Developer" /></label>
            <label>
              Seviye
              <select value={form.level} onChange={(e) => setForm({ ...form, level: e.target.value })}>
                {LEVELS.map((l) => <option key={l}>{l}</option>)}
              </select>
            </label>
            <label>Uzmanlık
              <select value={form.specialty} onChange={(e) => setForm({ ...form, specialty: e.target.value })}>
                {Object.entries(SPECIALTIES).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                {!(form.specialty in SPECIALTIES) && <option value={form.specialty}>{form.specialty}</option>}
              </select>
            </label>
            <label>
              Takım
              <select value={form.teamId} onChange={(e) => setForm({ ...form, teamId: e.target.value })}>
                <option value="">—</option>
                {teams.map((t) => <option key={t.id} value={t.id}>{t.label}</option>)}
              </select>
            </label>
            {!editId && (
              <label className="span-2">
                Giriş parolası (isteğe bağlı)
                <input type="password" minLength={8} value={form.loginPassword} onChange={(e) => setForm({ ...form, loginPassword: e.target.value })} />
                <span className="hint">Verilirse çalışan sisteme girip yalnızca kendi raporunu görebilir.</span>
              </label>
            )}
            <div className="span-2 form-section">
              <h4>Geliştirici hesapları</h4>
              <AccountsForm value={accounts} onChange={setAccounts} hasWakaKey={editHasWaka} />
            </div>
          </form>
          <ErrorBox error={error} />
        </Modal>
      )}

      <Card>
        <div className="table-toolbar">
          <input className="search" placeholder="Ad, e-posta veya takım ara…" value={filter} onChange={(e) => setFilter(e.target.value)} />
          <select value={teamFilter} onChange={(e) => setTeamFilter(e.target.value)}>
            <option value="">Tüm takımlar</option>
            {teamNames.map((t) => <option key={t}>{t}</option>)}
          </select>
          <label className="check small"><input type="checkbox" checked={onlyAssessed} onChange={(e) => setOnlyAssessed(e.target.checked)} /> yalnızca puanlanabilenler</label>
          <span className="spacer" />
          {hiddenCount > 0 && <span className="muted small">{hiddenCount} kişi gizli</span>}
          <button className="small" onClick={exportCsv}>CSV indir</button>
        </div>
        {list.loading && !list.data ? <Loading /> : <ErrorBox error={list.error} />}
        <table className="emp-table">
          <thead>
            <tr>
              <Th k="name">Çalışan</Th><th>Seviye</th><Th k="quality">Kod kalitesi</Th><Th k="fit">Seviye uyumu</Th>
              <th>Zayıf alanlar</th><Th k="ai">AI kullanımı</Th><Th k="aiCode">AI kodu / elle</Th><th>AI bağımlılığı</th><Th k="confidence">Güvenilirlik</Th><th />
            </tr>
          </thead>
          <tbody>
            {rows.map((e) => (
              <tr key={e.id} className="clickable" title="Raporu aç"
                onClick={(ev) => { if (!(ev.target as HTMLElement).closest('button, a')) navigate(`/employees/${e.id}`) }}>
                <td>
                  <Link to={`/employees/${e.id}`}><strong>{e.fullName}</strong></Link>
                  <div className="muted small">{[e.position || e.email, e.team].filter(Boolean).join(' · ')}</div>
                  {(e.gitHubUsername || e.aiTool) && (
                    <div className="acct-chips">
                      {e.gitHubUsername && <span className="chip" title="GitHub hesabı">@{e.gitHubUsername}</span>}
                      {e.aiTool && e.aiTool !== 'none' && <span className="chip ai" title={e.aiAccount ?? 'AI aracı'}>{e.aiTool}</span>}
                      {e.aiReviewConsent && <span className="chip lock" title="Rater (EvalOps) değerlendirmesine onay verdi">Rater ✓</span>}
                      {e.weeklyDigest && <span className="chip" title="Haftalık özet e-postası açık">Özet ✉</span>}
                    </div>
                  )}
                </td>
                <td>
                  {e.level}
                  {e.latest?.suggestedLevel && e.latest.suggestedLevel !== e.level && (
                    <div className="small muted">kanıt: {e.latest.suggestedLevel}</div>
                  )}
                </td>
                <td><span className={`score ${scoreClass(e.latest?.codeQualityScore)}`}>{num(e.latest?.codeQualityScore)}</span></td>
                <td><span className={`score ${scoreClass(e.latest?.benchmarkFit, 85)}`}>{num(e.latest?.benchmarkFit)}</span></td>
                <td className="small">
                  {(e.latest?.weakest ?? []).map((w) => (
                    <div key={w.skill}><span className={`score ${scoreClass(w.score)}`}>{w.score}</span> {SKILL_LABELS[w.skill] ?? w.skill}</div>
                  ))}
                  {!e.latest && '—'}
                </td>
                <td>{pct(e.latest?.aiUsageRatio)}</td>
                <td>
                  <span className={`score ${scoreClass(e.latest?.aiCodeScore)}`}>{num(e.latest?.aiCodeScore)}</span>
                  {' / '}
                  <span className={`score ${scoreClass(e.latest?.humanCodeScore)}`}>{num(e.latest?.humanCodeScore)}</span>
                </td>
                <td>{e.latest ? <DependencyBadge value={e.latest.aiDependency} /> : '—'}</td>
                <td>{e.latest ? pct(e.latest.confidence) : '—'}</td>
                <td>
                  <div className="row-actions end">
                    {isAdmin(user) && <button className="link" onClick={() => edit(e)}>Düzenle</button>}
                    {isAdmin(user) && <button className="link danger" onClick={() => remove(e)}>Sil</button>}
                  </div>
                </td>
              </tr>
            ))}
            
          </tbody>
        </table>
        {rows.length === 0 && !list.loading && (
          <EmptyState title={list.data?.length ? 'Filtreye uyan çalışan yok' : 'Henüz çalışan yok'}>
            {list.data?.length ? 'Arama veya filtreleri değiştirin; "yalnızca puanlanabilenler" seçeneğini kapatmayı deneyin.' : 'Çalışanları git e-postalarıyla ekleyin ya da bir analizden sonra yazarları toplu olarak içe aktarın.'}
          </EmptyState>
        )}
      </Card>
    </div>
  )
}
