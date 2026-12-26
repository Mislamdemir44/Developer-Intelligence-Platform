import { Suspense, useState } from 'react'
import { NavLink, Outlet, useLocation } from 'react-router-dom'
import { ErrorBoundary } from './ErrorBoundary'
import { isAdmin, isManager, useAuth } from '../auth'
import { Icons } from './icons'
import { Loading } from './ui'
import { applyTheme, getTheme, type Theme } from './theme'
import { label, ROLE_LABELS } from '../labels'

export function Layout() {
  const { user, logout } = useAuth()
  const location = useLocation()
  const [theme, setTheme] = useState<Theme>(getTheme())
  const toggleTheme = () => {
    const next = theme === 'dark' ? 'light' : 'dark'
    applyTheme(next)
    setTheme(next)
  }
  const initials = (user?.email ?? '?').slice(0, 2).toUpperCase()

  return (
    <div className="shell">
      <aside className="sidebar">
        <div className="brand">
          <span className="brand-mark">DIP</span>
          <span className="brand-text">Developer Intelligence<span className="brand-sub">AI çağında mühendislik yetkinliği</span></span>
        </div>
        <nav>
          {isManager(user) && <div className="nav-section">Analiz</div>}
          {isManager(user) && <NavLink to="/" end><Icons.dashboard />Genel bakış</NavLink>}
          {isManager(user) && <NavLink to="/employees"><Icons.users />Çalışanlar</NavLink>}
          {user?.employeeId && <NavLink to={`/employees/${user.employeeId}`}><Icons.report />Raporum</NavLink>}
          {isManager(user) && <NavLink to="/repositories"><Icons.repo />Repolar</NavLink>}
          {isManager(user) && <div className="nav-section">Ayarlar</div>}
          {isManager(user) && <NavLink to="/benchmarks"><Icons.target />Seviye kriterleri</NavLink>}
          {isManager(user) && <NavLink to="/rules"><Icons.rules />Kurallar</NavLink>}
          {isAdmin(user) && <NavLink to="/organization"><Icons.org />Organizasyon</NavLink>}
          {isAdmin(user) && <NavLink to="/settings"><Icons.ai />Entegrasyonlar</NavLink>}
          {isAdmin(user) && <NavLink to="/audit"><Icons.audit />Denetim kaydı</NavLink>}
        </nav>
        <div className="sidebar-footer">
          <NavLink to="/account" className="user-chip" title="Hesabım">
            <span className="avatar">{initials}</span>
            <div style={{ minWidth: 0 }}>
              <div className="user-email">{user?.email}</div>
              <div className="user-role">{label(ROLE_LABELS, user?.role)}</div>
            </div>
          </NavLink>
          <div className="sidebar-actions">
            <button onClick={toggleTheme} title={theme === 'dark' ? 'Açık temaya geç' : 'Koyu temaya geç'}>
              {theme === 'dark' ? <Icons.sun /> : <Icons.moon />}{theme === 'dark' ? 'Açık tema' : 'Koyu tema'}
            </button>
            <button onClick={logout} title="Oturumu kapat"><Icons.logout />Çıkış</button>
          </div>
        </div>
      </aside>
      <main className="content">
        <Suspense fallback={<Loading />}>
          {/* a new page starts with a fresh boundary */}
          <ErrorBoundary key={location.pathname}><Outlet /></ErrorBoundary>
        </Suspense>
      </main>
    </div>
  )
}
