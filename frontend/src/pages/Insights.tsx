import { Link, useParams } from 'react-router-dom'
import { api, fmtDate, pct } from '../api'
import { Badge, Card, ErrorBox, Loading, PageHeader, Stat, useLoad } from '../components/ui'

interface FileInsight {
  path: string; language: string; lines: number; changes: number; authors: number; topOwner: string | null
  topOwnerIsEmployee: boolean; topOwnerShare: number; findings: number; penalty: number; maxComplexity: number
  health: number; hotspotScore: number
}
interface OwnerShare { name: string; isEmployee: boolean; lines: number; share: number }
interface ChurnRow {
  name: string; isEmployee: boolean; codeLinesAdded: number; churnedLines: number; churnRate: number | null
  aiCodeLinesAdded: number; aiChurnRate: number | null; humanChurnRate: number | null
}
interface Insights {
  totalLines: number; files: number; languages: Record<string, number>; busFactor: number | null; topOwners: OwnerShare[]
  orphanShare: number; knowledgeIslands: number; averageHealth: number; healthyShare: number
  hotspots: FileInsight[]; knowledgeRisks: FileInsight[]; lowestHealth: FileInsight[]; churn: ChurnRow[]; commitsAnalyzed: number
}
interface InsightsResponse {
  repository: { id: number; name: string; url: string | null; localPath: string | null; branch: string | null; anonymizeAuthors?: boolean }
  run: { id: number; completedAt: string | null; commitSha: string | null; commits: number; files: number; lines: number; authors: number } | null
  insights: Insights | null
}

const LANG_COLORS: Record<string, string> = {
  'C#': '#8b5cf6', Java: '#f59e0b', Kotlin: '#a855f7', Python: '#3b82f6', JavaScript: '#eab308', TypeScript: '#0ea5e9',
  Go: '#06b6d4', Swift: '#f97316', Dart: '#14b8a6', PHP: '#6366f1',
}

export function healthTone(h: number) {
  return h >= 8 ? 'good' : h >= 5 ? 'warn' : 'bad'
}

function Health({ value }: { value: number }) {
  return <span className={`health health-${healthTone(value)}`} title="Kod sağlığı (1–10)">{value.toLocaleString('tr-TR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })}</span>
}

function shortPath(p: string) {
  const parts = p.split('/')
  return parts.length > 3 ? `…/${parts.slice(-3).join('/')}` : p
}

export function InsightsPage() {
  const { id } = useParams()
  const { data, error, loading } = useLoad(() => api<InsightsResponse>(`/repositories/${id}/insights`), [id])
  if (loading && !data) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!data) return null
  const r = data.insights
  const langs = Object.entries(r?.languages ?? {})
  const langTotal = langs.reduce((a, [, v]) => a + v, 0)

  return (
    <div className="page">
      <PageHeader breadcrumb={<><Link to="/repositories">Repolar</Link> / İçgörüler</>} title={data.repository.name}
        subtitle={data.run ? <>Son analiz {fmtDate(data.run.completedAt)} · {data.run.commitSha?.slice(0, 8)} · {r?.commitsAnalyzed ?? data.run.commits} commit</> : 'Henüz tamamlanmış analiz yok'} />

      {!r && <div className="notice">Bu repo için içgörü yok. Repoyu (yeniden) analiz edin; içgörüler her analizde otomatik hesaplanır.</div>}
      {r && data.repository.anonymizeAuthors && (
        <div className="notice small">Dış / açık kaynak repo: şirket dışı geliştiriciler takma adla (ör. "Katkıcı 3F2A") gösterilir, gerçek adları ve e-postaları saklanmaz.</div>
      )}

      {r && (
        <>
          <div className="stats">
            <Stat label="Kod sağlığı (ort.)" value={<span className={healthTone(r.averageHealth)}>{r.averageHealth.toLocaleString('tr-TR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })}<small>/10</small></span>}
              hint={`Sağlıklı kod oranı %${r.healthyShare} (sağlık ≥ 8)`} />
            <Stat label="Bus factor (bilgi yayılımı)" value={r.busFactor ?? '—'} tone={r.busFactor != null && r.busFactor <= 1 ? 'bad' : r.busFactor === 2 ? 'warn' : ''}
              hint="Kodun yarısından fazlasını bilen kişi sayısı" />
            <Stat label="Bilgi adaları" value={r.knowledgeIslands} tone={r.knowledgeIslands > 0 ? 'warn' : ''} hint="Tek kişinin ≥ %80 sahip olduğu dosyalar" />
            <Stat label="Sahipsiz kod" value={pct(r.orphanShare)} tone={r.orphanShare > 0.3 ? 'warn' : ''} hint="Şirkette olmayan / eşleşmeyen yazarların kodu" />
            <Stat label="Kod tabanı" value={r.totalLines.toLocaleString('tr-TR')} hint={`${r.files} dosya · satır`} />
          </div>

          {langTotal > 0 && (
            <Card title="Diller">
              <div className="lang-mix" style={{ marginTop: 0 }}>
                <div className="lang-bar">
                  {langs.map(([k, v]) => <span key={k} style={{ width: `${(100 * v) / langTotal}%`, background: LANG_COLORS[k] ?? '#64748b' }} title={`${k}: ${v} satır`} />)}
                </div>
                <div className="lang-legend small">
                  {langs.map(([k, v]) => (
                    <span key={k}><i style={{ background: LANG_COLORS[k] ?? '#64748b' }} />{k} <strong>%{Math.round((100 * v) / langTotal)}</strong> <span className="muted">({v.toLocaleString('tr-TR')} satır)</span></span>
                  ))}
                </div>
              </div>
            </Card>
          )}

          <Card title="Sıcak noktalar (hotspots) — önce buradan başlayın">
            <p className="muted small">
              Hem sık değişen hem de sağlığı düşük dosyalar. Teknik borç en çok burada maliyet üretir; iyileştirme önceliği sıralamadadır.
              Skor = değişiklik sayısı × (10,5 − sağlık).
            </p>
            <FileTable rows={r.hotspots} empty="Sık değişen ve sağlığı düşük dosya yok." showScore />
          </Card>

          <div className="grid-2 insights-split">
            <Card title="Bilgi riski — tek kişiye bağımlı dosyalar">
              <p className="muted small">Bu dosyaları yalnızca bir kişi biliyor. Kod incelemesi, eşli çalışma veya dokümantasyon ile bilgi paylaşın. Sahibi şirkette olmayanlar önce listelenir.</p>
              <table>
                <thead><tr><th>Dosya</th><th>Satır</th><th>Sahibi</th><th>Pay</th></tr></thead>
                <tbody>
                  {r.knowledgeRisks.map((f) => (
                    <tr key={f.path}>
                      <td className="mono small" title={f.path}>{shortPath(f.path)}</td>
                      <td>{f.lines}</td>
                      <td>{f.topOwner} {!f.topOwnerIsEmployee && <Badge tone="warn">şirket dışı</Badge>}</td>
                      <td>{pct(f.topOwnerShare)}</td>
                    </tr>
                  ))}
                  {r.knowledgeRisks.length === 0 && <tr><td colSpan={4} className="muted">Bilgi adası yok.</td></tr>}
                </tbody>
              </table>
            </Card>
            <Card title="Kodun sahipleri">
              <p className="muted small">Bugün depoda duran satırların son yazarı (git blame).</p>
              <table>
                <thead><tr><th>Kişi</th><th>Satır</th><th>Pay</th></tr></thead>
                <tbody>
                  {r.topOwners.map((o) => (
                    <tr key={o.name}>
                      <td>{o.name} {!o.isEmployee && <Badge tone="muted">eşleşmedi</Badge>}</td>
                      <td>{o.lines.toLocaleString('tr-TR')}</td>
                      <td><div className="owner-bar"><i style={{ width: `${Math.round(o.share * 100)}%` }} /></div> {pct(o.share)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </Card>
          </div>

          <Card title="Kısa sürede yeniden yazılan kod (churn) — AI ve elle yazılan">
            <p className="muted small">
              Eklenen kaynak kodun 3 hafta içinde yeniden yazılan veya silinen oranı (GitClear tanımı). AI kodunda churn'ün elle yazılandan
              belirgin yüksek olması, AI çıktısının yeterince gözden geçirilmeden commit edildiğine işaret eder.
            </p>
            <table>
              <thead><tr><th>Kişi</th><th>Eklenen satır</th><th>Churn</th><th>AI kodu</th><th>AI churn</th><th>Elle churn</th></tr></thead>
              <tbody>
                {r.churn.map((c) => (
                  <tr key={c.name}>
                    <td>{c.name} {!c.isEmployee && <Badge tone="muted">eşleşmedi</Badge>}</td>
                    <td>{c.codeLinesAdded.toLocaleString('tr-TR')}</td>
                    <td><strong>{pct(c.churnRate, 1)}</strong></td>
                    <td>{c.aiCodeLinesAdded.toLocaleString('tr-TR')}</td>
                    <td className={c.aiChurnRate != null && c.humanChurnRate != null && c.aiChurnRate > c.humanChurnRate + 0.1 ? 'bad' : ''}>{pct(c.aiChurnRate, 1)}</td>
                    <td>{pct(c.humanChurnRate, 1)}</td>
                  </tr>
                ))}
                {r.churn.length === 0 && <tr><td colSpan={6} className="muted">Yeterli veri yok (kişi başı en az 50 satır).</td></tr>}
              </tbody>
            </table>
          </Card>

          <Card title="En düşük kod sağlığı">
            <FileTable rows={r.lowestHealth} empty="Sağlığı 8'in altında dosya yok." />
          </Card>
        </>
      )}
    </div>
  )
}

function FileTable({ rows, empty, showScore }: { rows: FileInsight[]; empty: string; showScore?: boolean }) {
  return (
    <table>
      <thead>
        <tr>
          <th>Dosya</th><th>Dil</th><th>Sağlık</th><th>Değişiklik</th><th>Kişi</th><th>Bulgu</th><th>Maks. karmaşıklık</th><th>Satır</th><th>Sahibi</th>
          {showScore && <th>Skor</th>}
        </tr>
      </thead>
      <tbody>
        {rows.map((f) => (
          <tr key={f.path}>
            <td className="mono small" title={f.path}>{shortPath(f.path)}</td>
            <td className="small">{f.language}</td>
            <td><Health value={f.health} /></td>
            <td>{f.changes}</td>
            <td>{f.authors}</td>
            <td>{f.findings}</td>
            <td>{f.maxComplexity || '—'}</td>
            <td>{f.lines}</td>
            <td className="small">{f.topOwner} <span className="muted">{pct(f.topOwnerShare)}</span></td>
            {showScore && <td><strong>{f.hotspotScore.toFixed(0)}</strong></td>}
          </tr>
        ))}
        {rows.length === 0 && <tr><td colSpan={showScore ? 10 : 9} className="muted">{empty}</td></tr>}
      </tbody>
    </table>
  )
}
