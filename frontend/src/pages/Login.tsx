import { useState, type FormEvent } from 'react'
import { useAuth } from '../auth'
import { ErrorBox } from '../components/ui'
import { Icons } from '../components/icons'

export function LoginPage() {
  const { login } = useAuth()
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<unknown>(null)
  const [busy, setBusy] = useState(false)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await login(email, password)
    } catch (err) {
      setError(err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="login">
      <form className="login-card" onSubmit={submit}>
        <div className="brand login-brand">
          <span className="brand-mark">DIP</span>
          <span className="brand-text">Developer Intelligence Platform</span>
        </div>
        <div className="login-features">
          <div><Icons.check />Kod, commit ve testlerden kanıta dayalı yetkinlik skoru</div>
          <div><Icons.ai />AI ile üretilen kod ile elle yazılan kodun ayrı ölçülmesi</div>
          <div><Icons.code />Her skorun arkasındaki kod satırı ve gerekçe</div>
        </div>
        <label>
          E-posta
          <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} required autoFocus autoComplete="username" />
        </label>
        <label>
          Parola
          <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} required autoComplete="current-password" />
        </label>
        <ErrorBox error={error} />
        <button className="primary" disabled={busy}>{busy ? 'Giriş yapılıyor…' : 'Giriş yap'}</button>
      </form>
    </div>
  )
}
