import { useMemo, useState } from 'react'
import { api, put, SKILL_LABELS } from '../api'
import { isAdmin, useAuth } from '../auth'
import { Badge, Card, ErrorBox, Loading, PageHeader, useLoad } from '../components/ui'
import { useToast } from '../components/toast'
import { SEVERITY_LABELS } from '../labels'

interface RuleRow {
  id: string; skill: string; title: string; advice: string; languages: string; isPositive: boolean; enabled: boolean
  severityOverride: string | null; updatedBy: string | null; updatedAt: string | null; findings: number; employees: number
}

const SEVERITIES = ['', 'Info', 'Minor', 'Major', 'Critical']

export function RulesPage() {
  const { user } = useAuth()
  const toast = useToast()
  const { data, error, loading, reload } = useLoad(() => api<RuleRow[]>('/rules'))
  const [filter, setFilter] = useState('')
  const editable = isAdmin(user)

  const grouped = useMemo(() => {
    const m = new Map<string, RuleRow[]>()
    for (const r of data ?? []) {
      if (filter && !`${r.id} ${r.title} ${r.advice} ${r.languages}`.toLowerCase().includes(filter.toLowerCase())) continue
      m.set(r.skill, [...(m.get(r.skill) ?? []), r])
    }
    return [...m.entries()]
  }, [data, filter])

  const save = async (r: RuleRow, patch: Partial<Pick<RuleRow, 'enabled' | 'severityOverride'>>) => {
    try {
      await put(`/rules/${r.id}`, { enabled: patch.enabled ?? r.enabled, severityOverride: patch.severityOverride !== undefined ? patch.severityOverride || null : r.severityOverride })
      toast(`${r.id} güncellendi. Değişiklik bir sonraki analizde uygulanır.`)
      reload()
    } catch (e) {
      toast(e instanceof Error ? e.message : String(e), 'error')
    }
  }

  if (loading && !data) return <Loading />
  return (
    <div className="page">
      <PageHeader title="Kurallar" subtitle={`${data?.length ?? 0} analiz kuralı. Şirket standardına göre açıp kapatabilir, önem derecesini değiştirebilirsiniz. Değişiklikler bir sonraki analizde uygulanır.`}
        actions={<input className="search" placeholder="Kural veya dil ara (ör. Kotlin)…" value={filter} onChange={(e) => setFilter(e.target.value)} />} />
      <ErrorBox error={error} />
      {grouped.map(([skill, rules]) => (
        <Card key={skill} title={SKILL_LABELS[skill] ?? skill}>
          <table>
            <thead>
              <tr><th>Kural</th><th>Diller</th><th>Açıklama / öneri</th><th>Bulgu</th><th>Kişi</th><th>Önem</th><th>Aktif</th></tr>
            </thead>
            <tbody>
              {rules.map((r) => (
                <tr key={r.id} style={{ opacity: r.enabled ? 1 : 0.5 }}>
                  <td style={{ whiteSpace: 'nowrap' }}>
                    <code>{r.id}</code> {r.isPositive && <Badge tone="good">olumlu</Badge>}
                    <div><strong>{r.title}</strong></div>
                  </td>
                  <td className="small" style={{ maxWidth: 170 }}>{r.languages}</td>
                  <td className="small muted" style={{ maxWidth: 480 }}>{r.advice || 'İyi pratiği tespit eder; skora bonus olarak yansır.'}</td>
                  <td>{r.findings}</td>
                  <td>{r.employees}</td>
                  <td>
                    {r.isPositive ? <span className="muted">—</span> : (
                      <select value={r.severityOverride ?? ''} disabled={!editable} onChange={(e) => save(r, { severityOverride: e.target.value })}>
                        {SEVERITIES.map((s) => <option key={s} value={s}>{s ? SEVERITY_LABELS[s] : 'Varsayılan'}</option>)}
                      </select>
                    )}
                  </td>
                  <td>
                    <label className="switch" title={editable ? '' : 'Yalnızca sistem yöneticisi değiştirebilir'}>
                      <input type="checkbox" checked={r.enabled} disabled={!editable} onChange={(e) => save(r, { enabled: e.target.checked })} />
                      <span />
                    </label>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      ))}
    </div>
  )
}
