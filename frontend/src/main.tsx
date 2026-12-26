import React, { lazy } from 'react'
import ReactDOM from 'react-dom/client'
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom'
import { AuthProvider, isAdmin, isManager, useAuth } from './auth'
import { Layout } from './components/Layout'
import { Loading } from './components/ui'
import { LoginPage } from './pages/Login'
import { AccountPage } from './pages/Account'
import { ToastProvider } from './components/toast'
import { applyTheme, getTheme } from './components/theme'
import './styles.css'

const DashboardPage = lazy(() => import('./pages/Dashboard').then((m) => ({ default: m.DashboardPage })))
const EmployeesPage = lazy(() => import('./pages/Employees').then((m) => ({ default: m.EmployeesPage })))
const EmployeeReportPage = lazy(() => import('./pages/EmployeeReport').then((m) => ({ default: m.EmployeeReportPage })))
const InsightsPage = lazy(() => import('./pages/Insights').then((m) => ({ default: m.InsightsPage })))
const RepositoriesPage = lazy(() => import('./pages/Repositories').then((m) => ({ default: m.RepositoriesPage })))
const BenchmarksPage = lazy(() => import('./pages/Benchmarks').then((m) => ({ default: m.BenchmarksPage })))
const OrganizationPage = lazy(() => import('./pages/Organization').then((m) => ({ default: m.OrganizationPage })))
const AuditPage = lazy(() => import('./pages/Audit').then((m) => ({ default: m.AuditPage })))
const SettingsPage = lazy(() => import('./pages/Settings').then((m) => ({ default: m.SettingsPage })))
const RulesPage = lazy(() => import('./pages/Rules').then((m) => ({ default: m.RulesPage })))

function AppRoutes() {
  const { user, loading } = useAuth()
  if (loading) return <Loading />
  if (!user) return <LoginPage />
  if (user.mustChangePassword) return <AccountPage forced />

  // Employees only have their own report (and Hesabım); level criteria and other people's data are manager pages.
  const home = isManager(user) ? <DashboardPage /> : user.employeeId ? <Navigate to={`/employees/${user.employeeId}`} replace /> : <Navigate to="/account" replace />
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={home} />
        {isManager(user) && <Route path="employees" element={<EmployeesPage />} />}
        {(isManager(user) || user.employeeId) && <Route path="employees/:id" element={<EmployeeReportPage />} />}
        {isManager(user) && <Route path="repositories" element={<RepositoriesPage />} />}
        {isManager(user) && <Route path="repositories/:id/insights" element={<InsightsPage />} />}
        {isManager(user) && <Route path="benchmarks" element={<BenchmarksPage />} />}
        <Route path="account" element={<AccountPage />} />
        {isManager(user) && <Route path="rules" element={<RulesPage />} />}
        {isAdmin(user) && <Route path="organization" element={<OrganizationPage />} />}
        {isAdmin(user) && <Route path="audit" element={<AuditPage />} />}
        {isAdmin(user) && <Route path="settings" element={<SettingsPage />} />}
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>
  )
}

applyTheme(getTheme())

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <BrowserRouter>
      <AuthProvider>
        <ToastProvider>
          <AppRoutes />
        </ToastProvider>
      </AuthProvider>
    </BrowserRouter>
  </React.StrictMode>,
)
