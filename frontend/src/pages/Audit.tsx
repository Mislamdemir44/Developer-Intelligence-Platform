import { api, fmtDate } from '../api'
import { useMemo, useState } from 'react'
import { Badge, Card, EmptyState, ErrorBox, Loading, PageHeader, useLoad } from '../components/ui'
import { AUDIT_ACTION_LABELS, AUDIT_RESOURCE_LABELS, label } from '../labels'

interface AuditRow { id: number; timestamp: string; userEmail: string; action: string; resource: string; resourceId: string | null; ip: string | null }

export function AuditPage() {
  const { data, error, loading } = useLoad(() => api<AuditRow[]>('/audit?take=500'))
  const [q, setQ] = useState('')
  const rows = useMemo(() => (data ?? []).filter((a) =>
    !q || `${a.userEmail} ${label(AUDIT_ACTION_LABELS, a.action)} ${a.resource.startsWith('Setting:') ? `Ayar (${a.resource.slice(8)})` : label(AUDIT_RESOURCE_LABELS, a.resource)} ${a.ip ?? ''}`.toLowerCase().includes(q.toLowerCase())), [data, q])
  return (
    <div className="page">
      <PageHeader title="Denetim kaydı" subtitle="Kim, hangi çalışanın hangi verisine ne zaman erişti. Son 500 kayıt."
        actions={<input className="search" placeholder="Kullanıcı, işlem veya IP ara…" value={q} onChange={(e) => setQ(e.target.value)} />} />
      <ErrorBox error={error} />
      {loading && !data ? <Loading /> : (
        <Card>
          <table>
            <thead><tr><th>Zaman</th><th>Kullanıcı</th><th>İşlem</th><th>Kaynak</th><th>IP</th></tr></thead>
            <tbody>
              {rows.map((a) => (
                <tr key={a.id}>
                  <td className="small">{fmtDate(a.timestamp)}</td><td>{a.userEmail}</td>
                  <td>{a.action.startsWith('Login') ? <Badge tone="bad">{label(AUDIT_ACTION_LABELS, a.action)}</Badge> : label(AUDIT_ACTION_LABELS, a.action)}</td>
                  <td className="small">{a.resource.startsWith('Setting:') ? `Ayar (${a.resource.slice(8)})` : label(AUDIT_RESOURCE_LABELS, a.resource)}{a.resourceId && ` #${a.resourceId}`}</td><td className="mono small">{a.ip}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {rows.length === 0 && <EmptyState title="Kayıt yok" />}
        </Card>
      )}
    </div>
  )
}
