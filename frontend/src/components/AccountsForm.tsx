import { useState } from 'react'
import { api, type AccountOptions, type DeveloperAccounts } from '../api'
import { Badge, useLoad } from './ui'

/** Editable developer accounts; wakaTimeApiKey is write-only (null = unchanged, '' = remove). */
export interface AccountsValue {
  gitHubUsername: string
  aiTool: string
  aiAccount: string
  editor: string
  editorAccount: string
  wakaTimeApiKey: string | null
  aiReviewConsent: boolean
  weeklyDigest: boolean
}

export const emptyAccounts: AccountsValue = {
  gitHubUsername: '', aiTool: '', aiAccount: '', editor: '', editorAccount: '', wakaTimeApiKey: null, aiReviewConsent: false, weeklyDigest: false,
}

export function accountsFrom(a?: Partial<DeveloperAccounts> | null): AccountsValue {
  return {
    gitHubUsername: a?.gitHubUsername ?? '',
    aiTool: a?.aiTool ?? '',
    aiAccount: a?.aiAccount ?? '',
    editor: a?.editor ?? '',
    editorAccount: a?.editorAccount ?? '',
    wakaTimeApiKey: null,
    aiReviewConsent: a?.aiReviewConsent ?? false,
    weeklyDigest: a?.weeklyDigest ?? false,
  }
}

interface GitHubUser { id: number; login: string; name: string | null; avatarUrl: string | null; publicRepos: number; htmlUrl: string }

export function useAccountOptions() {
  return useLoad(() => api<AccountOptions>('/meta/account-options'))
}

export function AccountsForm({ value, onChange, hasWakaKey, self = false }: {
  value: AccountsValue
  onChange: (v: AccountsValue) => void
  hasWakaKey?: boolean
  /** true when the employee edits their own accounts */
  self?: boolean
}) {
  const options = useAccountOptions()
  const [gh, setGh] = useState<{ state: 'idle' | 'busy' | 'ok' | 'error'; user?: GitHubUser; message?: string }>({ state: 'idle' })
  const set = (patch: Partial<AccountsValue>) => onChange({ ...value, ...patch })

  const verify = async () => {
    const login = value.gitHubUsername.trim().replace(/^@/, '')
    if (!login) return
    setGh({ state: 'busy' })
    try {
      const user = await api<GitHubUser>(`/employees/github-lookup?username=${encodeURIComponent(login)}`)
      setGh({ state: 'ok', user })
      set({ gitHubUsername: user.login })
    } catch (err) {
      setGh({ state: 'error', message: err instanceof Error ? err.message : String(err) })
    }
  }

  const ai = options.data?.aiTools ?? {}
  const editors = options.data?.editors ?? {}

  return (
    <div className="accounts-form">
      <div className="accounts-row">
        <label className="grow">GitHub kullanıcı adı
          <div className="input-with-button">
            <input value={value.gitHubUsername} onChange={(e) => { set({ gitHubUsername: e.target.value }); setGh({ state: 'idle' }) }}
              placeholder="ornek-kullanici" autoComplete="off" maxLength={39} />
            <button type="button" onClick={verify} disabled={!value.gitHubUsername.trim() || gh.state === 'busy'}>
              {gh.state === 'busy' ? 'Kontrol…' : 'Doğrula'}
            </button>
          </div>
          <span className="hint">Commit'ler GitHub no-reply adresleri ve GitHub API üzerinden bu hesapla eşleştirilir.</span>
        </label>
      </div>
      {gh.state === 'ok' && gh.user && (
        <div className="gh-card">
          {gh.user.avatarUrl && <img src={gh.user.avatarUrl} alt="" width={36} height={36} referrerPolicy="no-referrer" />}
          <div>
            <strong>{gh.user.name || gh.user.login}</strong> <span className="muted">@{gh.user.login}</span>
            <div className="muted small">{gh.user.publicRepos} açık repo · GitHub kimliği {gh.user.id}</div>
          </div>
          <Badge tone="good">doğrulandı</Badge>
        </div>
      )}
      {gh.state === 'error' && <div className="error small">{gh.message}</div>}

      <div className="form-grid">
        <label>Kullandığı AI aracı
          <select value={value.aiTool} onChange={(e) => set({ aiTool: e.target.value })}>
            <option value="">—</option>
            {Object.entries(ai).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        <label>AI hesabı (e-posta / kullanıcı adı)
          <input value={value.aiAccount} onChange={(e) => set({ aiAccount: e.target.value })} placeholder="ad.soyad@sirket.com" autoComplete="off" maxLength={200} />
          <span className="hint">Claude Code / Copilot kullanım verileri bu hesapla eşleşir.</span>
        </label>
        <label>Kod yazdığı editör / IDE
          <select value={value.editor} onChange={(e) => set({ editor: e.target.value })}>
            <option value="">—</option>
            {Object.entries(editors).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        <label>Editör hesabı (WakaTime / JetBrains / Microsoft)
          <input value={value.editorAccount} onChange={(e) => set({ editorAccount: e.target.value })} placeholder="kullanıcı adı veya e-posta" autoComplete="off" maxLength={200} />
        </label>
        <label className="span-2">WakaTime API anahtarı <span className="muted">(isteğe bağlı — editördeki kodlama süresi ve diller için)</span>
          <input type="password" autoComplete="new-password" maxLength={200}
            value={value.wakaTimeApiKey ?? ''} onChange={(e) => set({ wakaTimeApiKey: e.target.value })}
            placeholder={hasWakaKey ? 'Kayıtlı (değiştirmek için yeni anahtarı yazın)' : 'waka_…'} />
          <span className="hint">
            Şifrelenerek saklanır ve bir daha gösterilmez.
            {hasWakaKey && <> <button type="button" className="link small" onClick={() => set({ wakaTimeApiKey: '' })}>Kayıtlı anahtarı sil</button></>}
            {value.wakaTimeApiKey === '' && hasWakaKey && <> — kaydettiğinizde silinecek.</>}
          </span>
        </label>
      </div>
      <label className="check consent">
        <input type="checkbox" checked={value.aiReviewConsent} onChange={(e) => set({ aiReviewConsent: e.target.checked })} />
        <span>
          {self ? 'Kendi yazdığım kod örneklerinin' : 'Çalışanın kendi yazdığı kod örneklerinin'} Rater (EvalOps) ile değerlendirilmesine onay
          {self ? ' veriyorum' : ' verildi'}.
          <span className="hint"> Parolalar, anahtarlar ve e-postalar gönderilmeden önce maskelenir; sonuç yalnızca yetkili kişilerce görülür (KVKK).</span>
        </span>
      </label>
      <label className="check consent">
        <input type="checkbox" checked={value.weeklyDigest} onChange={(e) => set({ weeklyDigest: e.target.checked })} />
        <span>
          Haftalık özet e-postası gönderilsin
          <span className="hint"> Düzeltilen / yeni hatalar ve açık tavsiyeler; seviye veya puan içermez. Giriş hesabı bağlıysa o e-postaya gider.</span>
        </span>
      </label>
    </div>
  )
}
