import { useEffect, useState } from 'react'
import { api, fmtDate, post, put } from '../api'
import { Badge, Card, ErrorBox, Loading, Modal, PageHeader, useLoad } from '../components/ui'
import { useToast } from '../components/toast'

interface SettingsData {
  anthropic: { configured: boolean; model: string }
  codeReview: {
    enabled: boolean; requireConsent: boolean; maxSnippets: number; dailyLimit: number
    pending: number; completedToday: number; failed: number; consentedEmployees: number
  }
  claudeAnalytics: { configured: boolean }
  gitHub: { configured: boolean; copilotOrg: string | null }
  sync: { lastRun: string | null; lastResult: string | null; records: number; linked: number }
  mail: { host: string | null; port: number; user: string | null; passwordConfigured: boolean; from: string | null; fromName: string | null; ssl: boolean }
  digest: { enabled: boolean; day: number; hour: number; managers: boolean; baseUrl: string; lastRun: string | null; lastResult: string | null; optedIn: number }
}
interface Recipients { employees: string[]; managers: string[]; smtp: boolean; transport: string }
interface Preview { to: string; subject: string; html: string }
const DAYS = ['Pazar', 'Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma', 'Cumartesi']
interface TestResult { ok: boolean; message: string; models?: { id: string; displayName: string | null }[] }

export function SettingsPage() {
  const toast = useToast()
  const { data, error, loading, reload } = useLoad(() => api<SettingsData>('/settings'))
  const [tests, setTests] = useState<Record<string, TestResult | 'busy'>>({})
  const [models, setModels] = useState<{ id: string; displayName: string | null }[]>([])

  const save = async (values: Record<string, string | null>, message = 'Kaydedildi.') => {
    try {
      await put('/settings', values)
      toast(message)
      reload()
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    }
  }

  const test = async (name: string) => {
    setTests((t) => ({ ...t, [name]: 'busy' }))
    try {
      const res = await post<TestResult>(`/settings/test/${name}`)
      setTests((t) => ({ ...t, [name]: res }))
      if (res.models) setModels(res.models)
    } catch (err) {
      setTests((t) => ({ ...t, [name]: { ok: false, message: err instanceof Error ? err.message : String(err) } }))
    }
  }

  const sync = async () => {
    try {
      const res = await post<{ message: string }>('/settings/sync')
      toast(res.message)
      setTimeout(reload, 8000)
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    }
  }

  if (loading && !data) return <Loading />
  if (error) return <ErrorBox error={error} />
  if (!data) return null
  const cr = data.codeReview

  return (
    <div className="page">
      <PageHeader title="Entegrasyonlar"
        subtitle="Rater (EvalOps) kod değerlendirmesi, AI aracı kullanım verileri ve GitHub bağlantısı. Anahtarlar şifrelenerek saklanır ve bir daha gösterilmez." />

      <div className="settings-grid">
        <Card title="Değerlendirme motoru (Anthropic API)" actions={<Badge tone={data.anthropic.configured ? 'good' : 'muted'}>{data.anthropic.configured ? 'anahtar kayıtlı' : 'anahtar yok'}</Badge>}>
          <p className="muted small" style={{ marginTop: 0 }}>
            Arka planda her geliştiricinin kendi yazdığı kod örnekleri Rater (EvalOps) tarafından değerlendirilir. AI Koç
            metinleri de bu anahtarla yazılır. Anahtar: console.anthropic.com → API Keys.
          </p>
          <SecretField label="Anthropic API anahtarı" placeholder="sk-ant-…" configured={data.anthropic.configured}
            onSave={(v) => save({ 'anthropic.apiKey': v }, v ? 'API anahtarı şifrelenerek kaydedildi.' : 'API anahtarı silindi.')} />
          <div className="form-grid" style={{ marginTop: 12 }}>
            <label>Model
              {models.length > 0 ? (
                <select value={data.anthropic.model} onChange={(e) => save({ 'anthropic.model': e.target.value })}>
                  {!models.some((m) => m.id === data.anthropic.model) && <option value={data.anthropic.model}>{data.anthropic.model}</option>}
                  {models.map((m) => <option key={m.id} value={m.id}>{m.displayName ? `${m.displayName} (${m.id})` : m.id}</option>)}
                </select>
              ) : (
                <ModelInput value={data.anthropic.model} onSave={(v) => save({ 'anthropic.model': v })} />
              )}
              <span className="hint">"Bağlantıyı test et" erişilebilir modelleri listeler.</span>
            </label>
            <div style={{ alignSelf: 'end' }}>
              <button onClick={() => test('anthropic')} disabled={!data.anthropic.configured || tests.anthropic === 'busy'}>
                {tests.anthropic === 'busy' ? 'Test ediliyor…' : 'Bağlantıyı test et'}
              </button>
            </div>
          </div>
          <TestMessage result={tests.anthropic} />
        </Card>

        <Card title="Rater (EvalOps) kod değerlendirmesi" actions={<Badge tone={cr.enabled && data.anthropic.configured ? 'good' : 'muted'}>{cr.enabled ? (data.anthropic.configured ? 'açık' : 'açık — anahtar bekleniyor') : 'kapalı'}</Badge>}>
          <label className="check">
            <input type="checkbox" checked={cr.enabled} onChange={(e) => save({ 'codeReview.enabled': String(e.target.checked) })} />
            Her analizden sonra geliştiricilerin kodunu arka planda Rater (EvalOps) ile değerlendir
          </label>
          <label className="check" style={{ marginTop: 8 }}>
            <input type="checkbox" checked={cr.requireConsent} onChange={(e) => save({ 'codeReview.requireConsent': String(e.target.checked) })} />
            Yalnızca onay veren çalışanlar (KVKK — önerilir)
          </label>
          <div className="form-grid" style={{ marginTop: 12 }}>
            <label>Kişi başı kod parçası
              <NumberField value={cr.maxSnippets} min={2} max={20} onSave={(v) => save({ 'codeReview.maxSnippets': String(v) })} />
            </label>
            <label>Günlük en fazla değerlendirme
              <NumberField value={cr.dailyLimit} min={1} max={5000} onSave={(v) => save({ 'codeReview.dailyLimit': String(v) })} />
            </label>
          </div>
          <div className="kv" style={{ maxWidth: 420 }}>
            <span>Onay veren çalışan</span><span>{cr.consentedEmployees}</span>
            <span>Sırada / çalışıyor</span><span>{cr.pending}</span>
            <span>Bugün tamamlanan</span><span>{cr.completedToday}</span>
            <span>Başarısız</span><span>{cr.failed}</span>
          </div>
          <div className="notice small" style={{ marginTop: 12 }}>
            Gönderilmeden önce parolalar, anahtarlar, token'lar, bağlantı dizeleri ve e-postalar maskelenir. Kodun içindeki "talimatlar"
            veri olarak değerlendirilir; sonuç doğrulanır ve kural tabanlı puanlarla yan yana gösterilir.
          </div>
        </Card>

        <Card title="Claude Code Analytics (organizasyon)" actions={<Badge tone={data.claudeAnalytics.configured ? 'good' : 'muted'}>{data.claudeAnalytics.configured ? 'bağlı' : 'bağlı değil'}</Badge>}>
          <p className="muted small" style={{ marginTop: 0 }}>
            Organizasyondaki herkesin Claude Code kullanımı (oturum, eklenen satır, commit, öneri kabul oranı) günlük olarak alınır
            ve çalışanların AI hesabı e-postasıyla eşleştirilir. Admin API anahtarı gerekir (sk-ant-admin…).
          </p>
          <SecretField label="Admin API anahtarı" placeholder="sk-ant-admin…" configured={data.claudeAnalytics.configured}
            onSave={(v) => save({ 'claudeAnalytics.adminKey': v }, v ? 'Admin anahtarı kaydedildi.' : 'Admin anahtarı silindi.')} />
          <button style={{ marginTop: 10 }} onClick={() => test('claude-analytics')} disabled={!data.claudeAnalytics.configured || tests['claude-analytics'] === 'busy'}>
            {tests['claude-analytics'] === 'busy' ? 'Test ediliyor…' : 'Bağlantıyı test et'}
          </button>
          <TestMessage result={tests['claude-analytics']} />
        </Card>

        <Card title="GitHub ve Copilot" actions={<Badge tone={data.gitHub.configured ? 'good' : 'muted'}>{data.gitHub.configured ? 'token kayıtlı' : 'token yok'}</Badge>}>
          <p className="muted small" style={{ marginTop: 0 }}>
            GitHub kullanıcı adlarının doğrulanması, commit e-postalarının bulunması ve (organizasyon girilirse) Copilot koltuk
            etkinliği için. Token olmadan da çalışır ancak saatte 60 istekle sınırlıdır. Copilot için "manage_billing:copilot" / "read:org" yetkisi gerekir.
          </p>
          <SecretField label="GitHub token" placeholder="ghp_… / github_pat_…" configured={data.gitHub.configured}
            onSave={(v) => save({ 'github.token': v }, v ? 'GitHub token kaydedildi.' : 'GitHub token silindi.')} />
          <div className="form-grid" style={{ marginTop: 12 }}>
            <label>Copilot organizasyonu
              <TextField value={data.gitHub.copilotOrg ?? ''} placeholder="sirket-org" onSave={(v) => save({ 'copilot.org': v || null })} />
            </label>
            <div style={{ alignSelf: 'end' }}>
              <button onClick={() => test('github')} disabled={tests.github === 'busy'}>{tests.github === 'busy' ? 'Test ediliyor…' : 'Bağlantıyı test et'}</button>
            </div>
          </div>
          <TestMessage result={tests.github} />
        </Card>
      </div>

      <div className="settings-grid">
        <MailCard mail={data.mail} save={save} />
        <DigestCard digest={data.digest} save={save} />
      </div>

      <Card title="Kullanım verisi senkronizasyonu" actions={<button className="primary small" onClick={sync}>Şimdi senkronize et</button>}>
        <div className="kv" style={{ maxWidth: 640 }}>
          <span>Son çalışma</span><span>{fmtDate(data.sync.lastRun)}</span>
          <span>Sonuç</span><span>{data.sync.lastResult ?? '—'}</span>
          <span>Kayıt / çalışanla eşleşen</span><span>{data.sync.records} / {data.sync.linked}</span>
        </div>
        <p className="muted small" style={{ marginBottom: 0 }}>Otomatik olarak 6 saatte bir çalışır. WakaTime verileri çalışanların kendi anahtarlarıyla alınır.</p>
      </Card>
    </div>
  )
}

function SecretField({ label, placeholder, configured, onSave }: { label: string; placeholder: string; configured: boolean; onSave: (v: string) => void }) {
  const [value, setValue] = useState('')
  return (
    <div>
      <label>{label}
        <div className="input-with-button">
          <input type="password" autoComplete="new-password" value={value} maxLength={500} onChange={(e) => setValue(e.target.value)}
            placeholder={configured ? 'Kayıtlı — değiştirmek için yenisini yazın' : placeholder} />
          <button className="primary" type="button" disabled={!value.trim()} onClick={() => { onSave(value.trim()); setValue('') }}>Kaydet</button>
          {configured && <button type="button" className="danger-btn" onClick={() => { if (window.confirm('Kayıtlı anahtar silinsin mi?')) onSave('') }}>Sil</button>}
        </div>
      </label>
    </div>
  )
}

function ModelInput({ value, onSave }: { value: string; onSave: (v: string) => void }) {
  return <TextField value={value} placeholder="claude-…" onSave={onSave} />
}

function TextField({ value, placeholder, onSave }: { value: string; placeholder?: string; onSave: (v: string) => void }) {
  const [v, setV] = useState(value)
  useEffect(() => setV(value), [value])
  return (
    <div className="input-with-button">
      <input value={v} placeholder={placeholder} maxLength={100} onChange={(e) => setV(e.target.value)} />
      <button type="button" disabled={v === value} onClick={() => onSave(v.trim())}>Kaydet</button>
    </div>
  )
}

function NumberField({ value, min, max, onSave }: { value: number; min: number; max: number; onSave: (v: number) => void }) {
  const [v, setV] = useState(String(value))
  useEffect(() => setV(String(value)), [value])
  const n = Number(v)
  const valid = Number.isInteger(n) && n >= min && n <= max
  return (
    <div className="input-with-button">
      <input type="number" min={min} max={max} value={v} onChange={(e) => setV(e.target.value)} />
      <button type="button" disabled={!valid || n === value} onClick={() => onSave(n)}>Kaydet</button>
    </div>
  )
}

function TestMessage({ result }: { result?: TestResult | 'busy' }) {
  if (!result || result === 'busy') return null
  return <div className={`test-result ${result.ok ? 'notice' : 'error'} small`}>{result.message}</div>
}

type Save = (values: Record<string, string | null>, message?: string) => Promise<void>

function MailCard({ mail, save }: { mail: SettingsData['mail']; save: Save }) {
  const [result, setResult] = useState<TestResult | 'busy'>()
  const test = async () => {
    setResult('busy')
    try {
      setResult(await post<TestResult>('/settings/test-mail'))
    } catch (err) {
      setResult({ ok: false, message: err instanceof Error ? err.message : String(err) })
    }
  }
  return (
    <Card title="E-posta (SMTP)" actions={<Badge tone={mail.host ? 'good' : 'muted'}>{mail.host ? 'SMTP tanımlı' : 'önizleme modu'}</Badge>}>
      <p className="muted small" style={{ marginTop: 0 }}>
        Haftalık özetler bu sunucu üzerinden gönderilir (STARTTLS, genelde port 587). Sunucu girilmezse e-postalar gönderilmez;
        proje klasöründeki <code>mail-outbox</code> içine .eml dosyası olarak yazılır. Gmail için hesabınızda oluşturduğunuz
        "uygulama şifresi" kullanılır (smtp.gmail.com, 587).
      </p>
      <div className="form-grid">
        <label>SMTP sunucusu<TextField value={mail.host ?? ''} placeholder="smtp.sirket.com" onSave={(v) => save({ 'mail.host': v || null })} /></label>
        <label>Port<NumberField value={mail.port} min={1} max={65535} onSave={(v) => save({ 'mail.port': String(v) })} /></label>
        <label>Kullanıcı adı<TextField value={mail.user ?? ''} placeholder="kullanici@sirket.com" onSave={(v) => save({ 'mail.user': v || null })} /></label>
        <label>Gönderen adresi<TextField value={mail.from ?? ''} placeholder="dip@sirket.com" onSave={(v) => save({ 'mail.from': v || null })} /></label>
        <label>Gönderen adı<TextField value={mail.fromName ?? ''} placeholder="Developer Intelligence" onSave={(v) => save({ 'mail.fromName': v || null })} /></label>
        <label className="check" style={{ alignSelf: 'end' }}>
          <input type="checkbox" checked={mail.ssl} onChange={(e) => save({ 'mail.ssl': String(e.target.checked) })} /> Şifreli bağlantı (STARTTLS)
        </label>
      </div>
      <div style={{ marginTop: 12 }}>
        <SecretField label="SMTP parolası" placeholder="parola / uygulama şifresi" configured={mail.passwordConfigured}
          onSave={(v) => save({ 'mail.password': v }, v ? 'SMTP parolası şifrelenerek kaydedildi.' : 'SMTP parolası silindi.')} />
      </div>
      <button style={{ marginTop: 10 }} onClick={test} disabled={result === 'busy'}>{result === 'busy' ? 'Gönderiliyor…' : 'Kendime test e-postası gönder'}</button>
      <TestMessage result={result} />
    </Card>
  )
}

function DigestCard({ digest, save }: { digest: SettingsData['digest']; save: Save }) {
  const toast = useToast()
  const recipients = useLoad(() => api<Recipients>('/settings/digest/recipients'), [digest.optedIn, digest.managers])
  const employees = useLoad(() => api<{ id: number; fullName: string; latest: unknown }[]>('/employees'))
  const [who, setWho] = useState('')
  const [preview, setPreview] = useState<Preview | null>(null)
  const [busy, setBusy] = useState<'' | 'preview' | 'send'>('')

  const showPreview = async () => {
    setBusy('preview')
    try {
      setPreview(await api<Preview>(`/settings/digest/preview${who ? `?employeeId=${who}` : ''}`))
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    } finally {
      setBusy('')
    }
  }
  const sendNow = async () => {
    const r = recipients.data
    const count = (r?.employees.length ?? 0) + (r?.managers.length ?? 0)
    if (!window.confirm(r?.smtp ? `Haftalık özet şimdi ${count} alıcıya gönderilsin mi?` : `SMTP tanımlı değil; ${count} e-posta outbox klasörüne yazılacak. Devam edilsin mi?`)) return
    setBusy('send')
    try {
      const res = await post<{ message: string }>('/settings/digest/send')
      toast(res.message)
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    } finally {
      setBusy('')
    }
  }

  return (
    <Card title="Haftalık özet e-postası" actions={<Badge tone={digest.enabled ? 'good' : 'muted'}>{digest.enabled ? 'otomatik' : 'kapalı'}</Badge>}>
      <label className="check">
        <input type="checkbox" checked={digest.enabled} onChange={(e) => save({ 'digest.enabled': String(e.target.checked) })} />
        Her hafta otomatik gönder
      </label>
      <label className="check" style={{ marginTop: 8 }}>
        <input type="checkbox" checked={digest.managers} onChange={(e) => save({ 'digest.managers': String(e.target.checked) })} />
        Yöneticilere ekip özeti gönder
      </label>
      <div className="form-grid" style={{ marginTop: 12 }}>
        <label>Gün
          <select value={digest.day} onChange={(e) => save({ 'digest.day': e.target.value })}>
            {DAYS.map((d, i) => <option key={i} value={i}>{d}</option>)}
          </select>
        </label>
        <label>Saat (Türkiye)
          <select value={digest.hour} onChange={(e) => save({ 'digest.hour': e.target.value })}>
            {Array.from({ length: 24 }, (_, h) => <option key={h} value={h}>{String(h).padStart(2, '0')}:00</option>)}
          </select>
        </label>
        <label className="span-2">E-postalardaki bağlantı adresi
          <TextField value={digest.baseUrl} placeholder="https://dip.sirket.com" onSave={(v) => save({ 'digest.baseUrl': v || null })} />
        </label>
      </div>
      <div className="kv kv-wide">
        <span>Alacak çalışanlar</span>
        <span>{recipients.data ? (recipients.data.employees.length ? recipients.data.employees.join(', ') : 'yok — çalışan kaydından veya çalışanın Hesabım sayfasından açılır') : '…'}</span>
        <span>Alacak yöneticiler</span>
        <span>{recipients.data ? (recipients.data.managers.length ? recipients.data.managers.join(', ') : 'yok') : '…'}</span>
        <span>Son gönderim</span><span>{fmtDate(digest.lastRun)}</span>
        <span>Sonuç</span><span>{digest.lastResult ?? '—'}</span>
      </div>
      {recipients.data && <p className="muted small">{recipients.data.transport}</p>}
      <div className="row-actions" style={{ marginTop: 8, flexWrap: 'wrap' }}>
        <select value={who} onChange={(e) => setWho(e.target.value)} aria-label="Önizlenecek e-posta">
          <option value="">Ekip özeti (yönetici)</option>
          {(employees.data ?? []).filter((e) => e.latest).map((e) => <option key={e.id} value={e.id}>{e.fullName} — kişisel özet</option>)}
        </select>
        <button onClick={showPreview} disabled={busy !== ''}>{busy === 'preview' ? 'Hazırlanıyor…' : 'Önizle'}</button>
        <button className="primary" onClick={sendNow} disabled={busy !== ''}>{busy === 'send' ? 'Gönderiliyor…' : 'Şimdi gönder'}</button>
      </div>
      <p className="muted small" style={{ marginBottom: 0 }}>
        Git geçmişinden içe aktarılan kişilere e-posta gitmez: kişisel özet yalnızca tercihi açık olan çalışanlara gönderilir.
      </p>
      {preview && (
        <Modal title={preview.subject} onClose={() => setPreview(null)} wide>
          <p className="muted small" style={{ marginTop: 0 }}>Alıcı: {preview.to}</p>
          <iframe className="mail-preview" title="E-posta önizlemesi" sandbox="" srcDoc={preview.html} />
        </Modal>
      )}
    </Card>
  )
}
