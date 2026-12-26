import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api, fmtDate, post, put, type User } from '../api'
import { useToast } from '../components/toast'
import { useAuth } from '../auth'
import { Card, ErrorBox, Loading, PageHeader, useLoad } from '../components/ui'
import { label, ROLE_LABELS } from '../labels'

export function AccountPage({ forced = false }: { forced?: boolean }) {
  const { user, setSession, logout } = useAuth()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [repeat, setRepeat] = useState('')
  const [error, setError] = useState<unknown>(null)
  const [done, setDone] = useState(false)
  const [busy, setBusy] = useState(false)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    setDone(false)
    if (next !== repeat) {
      setError(new Error('Yeni parolalar eşleşmiyor.'))
      return
    }
    setBusy(true)
    try {
      const res = await post<{ token: string; user: User }>('/auth/change-password', { currentPassword: current, newPassword: next })
      setSession(res.token, res.user)
      setDone(true)
      setCurrent('')
      setNext('')
      setRepeat('')
    } catch (err) {
      setError(err)
    } finally {
      setBusy(false)
    }
  }

  const form = (
    <form className="form-grid single" onSubmit={submit}>
      <label>Mevcut parola<input type="password" value={current} onChange={(e) => setCurrent(e.target.value)} required autoComplete="current-password" /></label>
      <label>Yeni parola<input type="password" value={next} onChange={(e) => setNext(e.target.value)} required minLength={10} autoComplete="new-password" /></label>
      <label>Yeni parola (tekrar)<input type="password" value={repeat} onChange={(e) => setRepeat(e.target.value)} required minLength={10} autoComplete="new-password" /></label>
      <p className="muted small">En az 10 karakter; büyük harf, küçük harf, rakam ve sembolden en az üçü.</p>
      <ErrorBox error={error} />
      {done && <div className="notice">Parola güncellendi.</div>}
      <div className="row-actions">
        <button className="primary" disabled={busy}>{busy ? 'Kaydediliyor…' : 'Parolayı değiştir'}</button>
        {forced && <button type="button" className="link" onClick={logout}>Çıkış yap</button>}
      </div>
    </form>
  )

  if (forced) {
    return (
      <div className="login">
        <div className="login-card">
          <div className="brand login-brand">
            <span className="brand-mark">DIP</span>
            <span className="brand-text">Parolanızı değiştirin</span>
          </div>
          <p className="muted">{user?.email} hesabı için ilk girişte parola değişikliği zorunludur.</p>
          {form}
        </div>
      </div>
    )
  }

  return (
    <div className="page">
      <PageHeader title="Hesabım" subtitle={`${user?.email} · ${label(ROLE_LABELS, user?.role)}`} />
      {user?.role === 'Employee' && !user.employeeId && (
        <Card title="Raporunuz henüz görünmüyor">
          <p style={{ margin: 0 }} className="muted">
            Giriş hesabınız henüz bir çalışan kaydına bağlı değil. Sistem yöneticiniz hesabınızı kaydınıza bağladığında, bir sonraki
            girişinizde raporunuz (hakkınızdaki görüşler, hata yaptığınız yerler ve tavsiyeler) görünür.
          </p>
        </Card>
      )}
      {user?.employeeId && <MyConsentCard employeeId={user.employeeId} />}
      <Card title="Parola değiştir">{form}</Card>
    </div>
  )
}

interface MyData {
  rater: { active: boolean; requireConsent: boolean; consent: boolean; consentAt: string | null; weeklyDigest: boolean }
}

/** The employee's own choice: whether their code may be evaluated by Rater (EvalOps). */
function MyConsentCard({ employeeId }: { employeeId: number }) {
  const toast = useToast()
  const { data, error, loading, reload } = useLoad(() => api<MyData>('/employees/me/data'))
  const [busy, setBusy] = useState(false)
  if (loading && !data) return <Card title="Rater (EvalOps) değerlendirmesi"><Loading /></Card>
  if (error || !data) return null
  const r = data.rater

  const change = async (consent: boolean) => {
    setBusy(true)
    try {
      await put('/employees/me/consent', { consent })
      toast(consent ? 'Onayınız kaydedildi. Bir sonraki analizde kodunuz değerlendirilecek.' : 'Onayınız geri alındı. Kodunuz değerlendirmeye gönderilmeyecek.')
      reload()
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    } finally {
      setBusy(false)
    }
  }

  const changeDigest = async (enabled: boolean) => {
    setBusy(true)
    try {
      await put('/employees/me/digest', { enabled })
      toast(enabled ? 'Haftalık özet e-postası açıldı.' : 'Haftalık özet e-postası kapatıldı.')
      reload()
    } catch (err) {
      toast(err instanceof Error ? err.message : String(err), 'error')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card title="Tercihlerim" actions={<Link to={`/employees/${employeeId}`} className="button-link secondary">Raporumu aç</Link>}>
      <p className="muted small" style={{ marginTop: 0 }}>
        Her analizden sonra yalnızca sizin yazdığınız birkaç kod parçası incelenir; parolalar, anahtarlar ve e-postalar gönderilmeden önce
        maskelenir. Sonuçta güçlü yönleriniz, gelişim alanlarınız ve öğrenmeniz önerilen konular raporunuzda görünür. Raporunuzu siz ve
        yöneticileriniz görebilir.
      </p>
      <label className="check consent">
        <input type="checkbox" checked={r.consent} disabled={busy} onChange={(e) => change(e.target.checked)} />
        <span>
          Kendi yazdığım kod örneklerinin Rater (EvalOps) ile değerlendirilmesine onay veriyorum.
          {r.consent && r.consentAt && <span className="hint"> Onay tarihi: {fmtDate(r.consentAt)}. İstediğiniz zaman geri alabilirsiniz.</span>}
        </span>
      </label>
      <label className="check consent">
        <input type="checkbox" checked={r.weeklyDigest} disabled={busy} onChange={(e) => changeDigest(e.target.checked)} />
        <span>
          Her hafta raporumun özetini e-posta ile almak istiyorum.
          <span className="hint"> Düzelttiğiniz ve yeni çıkan hatalar, açık tavsiyeleriniz ve öğrenme konularınız.</span>
        </span>
      </label>
    </Card>
  )
}
