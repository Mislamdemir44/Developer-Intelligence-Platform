import { useState } from 'react'
import { api, put, SKILL_LABELS, SKILLS, SPECIALTIES } from '../api'
import { isAdmin, useAuth } from '../auth'
import { Card, ErrorBox, Loading, PageHeader, Tabs, useLoad } from '../components/ui'

interface BenchmarkRow { id: number; name: string; specialty: string; level: string; targetScore: number; weights: Record<string, number> }

export function BenchmarksPage() {
  const { user } = useAuth()
  const { data, error, loading, reload } = useLoad(() => api<BenchmarkRow[]>('/benchmarks'))
  const specialties = [...new Set((data ?? []).map((b) => b.specialty))]
  const [active, setActive] = useState<string>('')
  const current = active || specialties[0] || ''
  if (loading && !data) return <Loading />
  return (
    <div className="page">
      <PageHeader title="Seviye kriterleri" subtitle="Her uzmanlık ve seviye için beklenen hedef puan ve alan ağırlıkları (benchmark)." />
      <div className="notice small">
        Uyum = Σ ağırlık × min(1, puan / hedef). Hedefi aşan bir alan başka bir alandaki açığı kapatmaz. Kanıtı olmayan alanlar hesaba
        katılmaz ve kapsamı düşürür; kapsam %50'nin altındaysa sonuç "yetersiz kanıt" olarak gösterilir.
      </div>
      <ErrorBox error={error} />
      <Tabs active={current} onChange={setActive} tabs={specialties.map((s) => ({ key: s, label: SPECIALTIES[s] ?? s }))} />
      <div className="grid-2">
        {(data ?? []).filter((b) => b.specialty === current).map((b) => <BenchmarkCard key={b.id} b={b} editable={isAdmin(user)} onSaved={reload} />)}
      </div>
    </div>
  )
}

function BenchmarkCard({ b, editable, onSaved }: { b: BenchmarkRow; editable: boolean; onSaved: () => void }) {
  const [name, setName] = useState(b.name)
  const [target, setTarget] = useState(b.targetScore)
  const [weights, setWeights] = useState<Record<string, number>>(() => Object.fromEntries(SKILLS.map((s) => [s, b.weights[s] ?? 0])))
  const [error, setError] = useState<unknown>(null)
  const [saved, setSaved] = useState(false)
  const total = Object.values(weights).reduce<number>((a, v) => a + (Number(v) || 0), 0)

  const save = async () => {
    setError(null)
    setSaved(false)
    try {
      await put(`/benchmarks/${b.id}`, { name, targetScore: target, weights })
      setSaved(true)
      onSaved()
    } catch (err) {
      setError(err)
    }
  }

  return (
    <Card title={`${b.level} · ${SPECIALTIES[b.specialty] ?? b.specialty}`}>
      <div className="form-grid">
        <label>Ad<input value={name} disabled={!editable} onChange={(e) => setName(e.target.value)} /></label>
        <label>Hedef skor<input type="number" min={1} max={100} value={target} disabled={!editable} onChange={(e) => setTarget(Number(e.target.value))} /></label>
      </div>
      <table>
        <thead><tr><th>Alan</th><th>Ağırlık</th><th>Pay</th></tr></thead>
        <tbody>
          {SKILLS.map((s) => (
            <tr key={s}>
              <td>{SKILL_LABELS[s]}</td>
              <td>
                <input type="number" min={0} max={100} className="narrow" value={weights[s]} disabled={!editable}
                  onChange={(e) => setWeights({ ...weights, [s]: Number(e.target.value) })} />
              </td>
              <td className="muted">%{total > 0 ? ((weights[s] / total) * 100).toFixed(0) : 0}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {editable && (
        <div className="row-actions">
          <button className="primary" onClick={save}>Kaydet</button>
          {saved && <span className="muted small">Kaydedildi. Yeni ağırlıklar sonraki analizlerde uygulanır.</span>}
        </div>
      )}
      <ErrorBox error={error} />
    </Card>
  )
}
