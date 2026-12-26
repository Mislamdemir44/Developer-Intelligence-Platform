import { Link, useNavigate } from 'react-router-dom'
import {
  Bar, BarChart, CartesianGrid, Legend, Line, LineChart, ReferenceLine, ResponsiveContainer, Scatter, ScatterChart,
  Tooltip, XAxis, YAxis, ZAxis,
} from 'recharts'
import { api, num, pct, SKILL_LABELS, SKILLS } from '../api'
import { Card, EmptyState, ErrorBox, Loading, PageHeader, SeverityBadge, Badge, Stat, useLoad } from '../components/ui'
import { DEPENDENCY_LABELS, label } from '../labels'

interface DashboardData {
  totals: {
    employees: number
    externalEmployees?: number
    repositories: number
    assessed: number
    avgQuality: number | null
    avgFit: number | null
    avgAiUsage: number | null
    highAiDependency: number
    avgAiCodeScore: number | null
    avgHumanCodeScore: number | null
  }
  aiVsCompetence: {
    employeeId: number
    name: string
    level: string
    aiUsage: number | null
    competence: number | null
    benchmarkFit: number | null
    aiDependency: string
    confidence: number
  }[]
  skillAverages: { skill: string; average: number; count: number }[]
  teams: { team: string; employees: number; avgQuality: number | null; avgFit: number | null; avgAiUsage: number | null; weakest: string | null }[]
  risks: { ruleId: string; rule: string; severity: string; count: number }[]
  trainingNeeds: { skill: string; count: number; high: number }[]
  trend: { period: string; avgQuality: number | null; avgFit: number | null; avgAiUsage: number | null }[]
  heatmap: { employeeId: number; name: string; level: string; team: string | null; language?: string | null; codeQualityScore: number | null; benchmarkFit: number | null; skills: Record<string, number | null> }[]
}

function heatColor(v: number | null | undefined) {
  if (v === null || v === undefined) return 'transparent'
  const hue = Math.round((Math.max(0, Math.min(100, v)) / 100) * 125) // 0 red -> 125 green
  return `hsla(${hue}, 70%, 45%, 0.28)`
}

function Heatmap({ rows, onOpen }: { rows: DashboardData['heatmap']; onOpen: (id: number) => void }) {
  const skills = SKILLS as readonly string[]
  if (rows.length === 0) return null
  return (
    <Card title="Yetkinlik ısı haritası">
      <p className="muted small">Her hücre son değerlendirmedeki alan skorudur. Satıra tıklayarak rapora gidin; boş hücre = yetersiz kanıt.</p>
      <table className="heatmap">
        <thead>
          <tr>
            <th>Çalışan</th>
            {skills.map((s) => <th key={s}>{SKILL_LABELS[s] ?? s}</th>)}
            <th>Kalite</th><th>Seviye uyumu</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.employeeId} className="clickable" onClick={() => onOpen(r.employeeId)}>
              <td><strong>{r.name}</strong><div className="muted small">{r.level}{r.team ? ` · ${r.team}` : ''}{r.language ? ` · ${r.language}` : ''}</div></td>
              {skills.map((s) => (
                <td key={s} className="heat" style={{ background: heatColor(r.skills[s]) }}>{r.skills[s] ?? ''}</td>
              ))}
              <td className="heat strong" style={{ background: heatColor(r.codeQualityScore) }}>{r.codeQualityScore ?? ''}</td>
              <td className="heat strong" style={{ background: heatColor(r.benchmarkFit) }}>{r.benchmarkFit ?? ''}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </Card>
  )
}

export function DashboardPage() {
  const { data, error, loading } = useLoad(() => api<DashboardData>('/dashboard'))
  const navigate = useNavigate()
  if (loading && !data) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!data) return null
  const t = data.totals

  const scatter = data.aiVsCompetence
    .filter((p) => p.aiUsage !== null && p.competence !== null)
    .map((p) => ({ ...p, x: Math.round((p.aiUsage ?? 0) * 100), y: p.competence }))

  return (
    <div className="page">
      <PageHeader title="Genel bakış" subtitle="Şirket genelinde kanıta dayalı yetkinlik ve AI kullanımı. Bir kişiye tıklayarak raporunu açın." />
      {t.assessed === 0 && (
        <Card>
          <EmptyState title="Henüz değerlendirme yok">
            Başlamak için <Link to="/employees">çalışanları</Link> git e-postalarıyla ekleyin, ardından <Link to="/repositories">bir repo</Link> ekleyip analizi başlatın.
          </EmptyState>
        </Card>
      )}
      <div className="stats">
        <Stat label="Çalışan" value={t.employees}
          hint={`${t.assessed} değerlendirilmiş${t.externalEmployees ? ` · ${t.externalEmployees} dış katkıcı ayrı tutuldu` : ''}`} />
        <Stat label="Repo" value={t.repositories} />
        <Stat label="Ort. kod kalitesi" value={num(t.avgQuality)} hint="0–100" />
        <Stat label="Ort. seviye uyumu" value={num(t.avgFit)} hint="Seviye beklentisine göre" />
        <Stat label="Ort. AI kullanımı" value={pct(t.avgAiUsage)} />
        <Stat label="Yüksek AI bağımlılığı" value={t.highAiDependency} tone={t.highAiDependency > 0 ? 'warn' : ''} hint="AI çıktısını incelemeden kullanan kişi" />
        <Stat label="AI kodu / elle yazılan kod" value={`${num(t.avgAiCodeScore)} / ${num(t.avgHumanCodeScore)}`} hint="Aynı kurallarla ölçülen kalite" />
      </div>

      <div className="grid-2">
        <Card title="AI kullanımı × teknik yetkinlik">
          <p className="muted small">
            İki boyut bağımsız ölçülür: yüksek AI kullanımı tek başına düşük yetkinlik anlamına gelmez. Noktaya tıklayarak rapora gidin.
          </p>
          <ResponsiveContainer width="100%" height={300}>
            <ScatterChart margin={{ top: 10, right: 20, bottom: 20, left: 0 }}>
              <CartesianGrid strokeDasharray="3 3" />
              <XAxis type="number" dataKey="x" name="AI kullanımı" unit="%" domain={[0, 100]} label={{ value: 'AI kullanımı %', position: 'insideBottom', offset: -10 }} />
              <YAxis type="number" dataKey="y" name="Yetkinlik" domain={[0, 100]} />
              <ZAxis range={[80, 80]} />
              <ReferenceLine x={50} stroke="#94a3b8" strokeDasharray="4 4" />
              <ReferenceLine y={60} stroke="#94a3b8" strokeDasharray="4 4" />
              <Tooltip
                cursor={{ strokeDasharray: '3 3' }}
                content={({ payload }) => {
                  const p = payload?.[0]?.payload as (typeof scatter)[number] | undefined
                  if (!p) return null
                  return (
                    <div className="tooltip">
                      <strong>{p.name}</strong> ({p.level})<br />
                      AI kullanımı: %{p.x} · Yetkinlik: {p.y}<br />
                      Seviye uyumu: {num(p.benchmarkFit)} · AI bağımlılığı: {label(DEPENDENCY_LABELS, p.aiDependency)}
                    </div>
                  )
                }}
              />
              <Scatter data={scatter} fill="#4f46e5" onClick={(p: { employeeId?: number }) => p.employeeId && navigate(`/employees/${p.employeeId}`)} />
            </ScatterChart>
          </ResponsiveContainer>
        </Card>

        <Card title="Alanlara göre ortalama yetkinlik">
          <ResponsiveContainer width="100%" height={320}>
            <BarChart data={data.skillAverages.map((s) => ({ ...s, label: SKILL_LABELS[s.skill] ?? s.skill }))} layout="vertical" margin={{ left: 30 }}>
              <CartesianGrid strokeDasharray="3 3" />
              <XAxis type="number" domain={[0, 100]} />
              <YAxis type="category" dataKey="label" width={110} />
              <Tooltip />
              <ReferenceLine x={75} stroke="#16a34a" strokeDasharray="4 4" label="Hedef" />
              <Bar dataKey="average" name="Ortalama" fill="#4f46e5" radius={[0, 4, 4, 0]} />
            </BarChart>
          </ResponsiveContainer>
        </Card>
      </div>

      <div className="grid-2">
        <Card title="Takımlar">
          <table>
            <thead>
              <tr><th>Takım</th><th>Kişi</th><th>Kalite</th><th>Seviye uyumu</th><th>AI</th><th>En zayıf alan</th></tr>
            </thead>
            <tbody>
              {data.teams.map((tm) => (
                <tr key={tm.team}>
                  <td>{tm.team}</td>
                  <td>{tm.employees}</td>
                  <td>{num(tm.avgQuality)}</td>
                  <td>{num(tm.avgFit)}</td>
                  <td>{pct(tm.avgAiUsage)}</td>
                  <td>{tm.weakest ? SKILL_LABELS[tm.weakest] ?? tm.weakest : '—'}</td>
                </tr>
              ))}
              {data.teams.length === 0 && <tr><td colSpan={6} className="muted">Takım tanımlı değil.</td></tr>}
            </tbody>
          </table>
        </Card>

        <Card title="Teknik riskler ve eğitim ihtiyaçları">
          <div className="two-col">
            <div>
              <h4>En sık kritik / önemli bulgular</h4>
              <ul className="plain">
                {data.risks.map((r) => (
                  <li key={r.ruleId + r.severity}>
                    <SeverityBadge severity={r.severity} /> {r.rule} <span className="muted">×{r.count}</span>
                  </li>
                ))}
                {data.risks.length === 0 && <li className="muted">Bulgu yok</li>}
              </ul>
            </div>
            <div>
              <h4>Açık gelişim önerileri</h4>
              <ul className="plain">
                {data.trainingNeeds.map((n) => (
                  <li key={n.skill}>
                    {SKILL_LABELS[n.skill] ?? n.skill}: <strong>{n.count}</strong> kişi {n.high > 0 && <Badge tone="bad">{n.high} yüksek öncelik</Badge>}
                  </li>
                ))}
                {data.trainingNeeds.length === 0 && <li className="muted">Öneri yok</li>}
              </ul>
            </div>
          </div>
        </Card>
      </div>

      <Heatmap rows={data.heatmap ?? []} onOpen={(id) => navigate(`/employees/${id}`)} />

      {data.trend.length > 0 && (
        <Card title="Zaman içinde gelişim">
          <ResponsiveContainer width="100%" height={260}>
            <LineChart data={data.trend.map((d) => ({ ...d, ai: d.avgAiUsage === null ? null : Math.round(d.avgAiUsage * 100) }))}>
              <CartesianGrid strokeDasharray="3 3" />
              <XAxis dataKey="period" />
              <YAxis domain={[0, 100]} />
              <Tooltip />
              <Legend />
              <Line type="monotone" dataKey="avgQuality" name="Kod kalitesi" stroke="#4f46e5" />
              <Line type="monotone" dataKey="avgFit" name="Seviye uyumu" stroke="#16a34a" />
              <Line type="monotone" dataKey="ai" name="AI kullanımı %" stroke="#f59e0b" />
            </LineChart>
          </ResponsiveContainer>
        </Card>
      )}
    </div>
  )
}
