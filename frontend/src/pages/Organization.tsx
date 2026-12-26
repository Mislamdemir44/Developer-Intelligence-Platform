import { useState } from 'react'
import { api, del, post, put, type Role } from '../api'
import { Card, ErrorBox, PageHeader, useLoad } from '../components/ui'
import { label, ROLE_LABELS } from '../labels'

interface Department { id: number; name: string; teams: { id: number; name: string; employeeCount: number }[] }
interface UserRow { id: number; email: string; role: Role; employeeId: number | null; createdAt: string }

export function OrganizationPage() {
  const depts = useLoad(() => api<Department[]>('/departments'))
  const users = useLoad(() => api<UserRow[]>('/users'))
  const employees = useLoad(() => api<{ id: number; fullName: string }[]>('/employees'))
  const [deptName, setDeptName] = useState('')
  const [team, setTeam] = useState({ name: '', departmentId: '' })
  const [user, setUser] = useState({ email: '', password: '', role: 'Manager' as Role })
  const [error, setError] = useState<unknown>(null)

  const run = async (fn: () => Promise<unknown>, after: () => void) => {
    setError(null)
    try {
      await fn()
      after()
    } catch (err) {
      setError(err)
    }
  }

  return (
    <div className="page">
      <PageHeader title="Organizasyon" subtitle="Departmanlar, takımlar ve sisteme giriş yapabilen kullanıcılar." />
      <ErrorBox error={error} />
      <div className="grid-2">
        <Card title="Departmanlar ve takımlar">
          {(depts.data ?? []).map((d) => (
            <div key={d.id} className="dept">
              <div className="dept-head">
                <strong>{d.name}</strong>
                <button className="link danger" onClick={() => run(() => del(`/departments/${d.id}`), depts.reload)}>Sil</button>
              </div>
              <ul className="plain">
                {d.teams.map((t) => (
                  <li key={t.id}>
                    {t.name} <span className="muted small">({t.employeeCount} kişi)</span>{' '}
                    <button className="link danger" onClick={() => run(() => del(`/teams/${t.id}`), depts.reload)}>Sil</button>
                  </li>
                ))}
              </ul>
            </div>
          ))}
          <div className="inline-form">
            <input placeholder="Yeni departman" value={deptName} onChange={(e) => setDeptName(e.target.value)} />
            <button onClick={() => run(() => post('/departments', { name: deptName }), () => { setDeptName(''); depts.reload() })}>Ekle</button>
          </div>
          <div className="inline-form">
            <input placeholder="Yeni takım" value={team.name} onChange={(e) => setTeam({ ...team, name: e.target.value })} />
            <select value={team.departmentId} onChange={(e) => setTeam({ ...team, departmentId: e.target.value })}>
              <option value="">Departman…</option>
              {(depts.data ?? []).map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}
            </select>
            <button onClick={() => run(() => post('/teams', { name: team.name, departmentId: Number(team.departmentId) }), () => { setTeam({ name: '', departmentId: '' }); depts.reload() })}>Ekle</button>
          </div>
        </Card>

        <Card title="Kullanıcılar">
          <table>
            <thead><tr><th>E-posta</th><th>Rol</th><th>Çalışan</th><th /></tr></thead>
            <tbody>
              {(users.data ?? []).map((u) => (
                <tr key={u.id}>
                  <td>{u.email}</td><td>{label(ROLE_LABELS, u.role)}</td>
                  <td>
                    {u.role === 'Employee' ? (
                      <select value={u.employeeId ?? ''} aria-label="Bağlı çalışan kaydı"
                        onChange={(e) => run(() => put(`/users/${u.id}/employee`, { employeeId: e.target.value ? Number(e.target.value) : null }), users.reload)}>
                        <option value="">— bağlı değil —</option>
                        {(employees.data ?? []).map((emp) => <option key={emp.id} value={emp.id}>{emp.fullName}</option>)}
                      </select>
                    ) : (u.employeeId ?? '—')}
                  </td>
                  <td><button className="link danger" onClick={() => run(() => del(`/users/${u.id}`), users.reload)}>Sil</button></td>
                </tr>
              ))}
            </tbody>
          </table>
          <div className="inline-form">
            <input placeholder="e-posta" value={user.email} onChange={(e) => setUser({ ...user, email: e.target.value })} />
            <input placeholder="parola (min 8)" type="password" value={user.password} onChange={(e) => setUser({ ...user, password: e.target.value })} />
            <select value={user.role} onChange={(e) => setUser({ ...user, role: e.target.value as Role })}>
              <option value="Manager">Yönetici</option><option value="Admin">Sistem yöneticisi</option><option value="Employee">Çalışan</option>
            </select>
            <button onClick={() => run(() => post('/users', user), () => { setUser({ email: '', password: '', role: 'Manager' }); users.reload() })}>Ekle</button>
          </div>
          <p className="muted small">
            Çalışan hesapları, çalışan eklenirken parola verilerek oluşturulur. Çalışan rolündeki bir hesabı yukarıdan bir çalışan kaydına
            bağlayabilirsiniz; çalışan yalnızca kendi raporunu (görüşler, hatalı satırlar, tavsiyeler) görür.
          </p>
        </Card>
      </div>
    </div>
  )
}
