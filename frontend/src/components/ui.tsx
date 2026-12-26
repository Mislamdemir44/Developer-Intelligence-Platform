import { useEffect, useState, type ReactNode } from 'react'
import {
  DEPENDENCY_LABELS, DEPENDENCY_TONES, INSUFFICIENT_LABEL, label, RUN_STATUS_LABELS, RUN_STATUS_TONES, SEVERITY_LABELS, SEVERITY_TONES,
} from '../labels'

export function Card({ title, children, actions, className }: { title?: ReactNode; children: ReactNode; actions?: ReactNode; className?: string }) {
  return (
    <section className={`card ${className ?? ''}`}>
      {(title || actions) && (
        <header className="card-header">
          {title && <h3>{title}</h3>}
          {actions && <div className="card-actions">{actions}</div>}
        </header>
      )}
      {children}
    </section>
  )
}

export function scoreClass(score: number | null | undefined, target = 75) {
  if (score === null || score === undefined) return 'muted'
  if (score >= target) return 'good'
  if (score >= target - 20) return 'warn'
  return 'bad'
}

export function Stat({ label, value, hint, tone }: { label: string; value: ReactNode; hint?: ReactNode; tone?: string }) {
  return (
    <div className={`stat ${tone ?? ''}`}>
      <div className="stat-label">{label}</div>
      <div className="stat-value">{value}</div>
      {hint && <div className="stat-hint">{hint}</div>}
    </div>
  )
}

export function Badge({ children, tone }: { children: ReactNode; tone?: string }) {
  return <span className={`badge ${tone ?? ''}`}>{children}</span>
}

export function ScoreBar({ score, target }: { score: number | null; target?: number }) {
  return (
    <div className="scorebar">
      <div className={`scorebar-fill ${scoreClass(score, target)}`} style={{ width: `${score ?? 0}%` }} />
      {target !== undefined && <div className="scorebar-target" style={{ left: `${target}%` }} title={`Hedef ${target}`} />}
    </div>
  )
}

export function ErrorBox({ error }: { error: unknown }) {
  if (!error) return null
  const msg = error instanceof Error ? error.message : String(error)
  return <div className="error">{msg}</div>
}

export function Loading({ label: text = 'Yükleniyor…' }: { label?: string }) {
  return (
    <div className="loading" role="status">
      <span className="spinner" aria-hidden />
      {text}
    </div>
  )
}

export function PageHeader({ title, subtitle, breadcrumb, actions }: { title: ReactNode; subtitle?: ReactNode; breadcrumb?: ReactNode; actions?: ReactNode }) {
  // browser tab title follows the page heading
  useEffect(() => {
    if (typeof title === 'string') document.title = `${title} · Developer Intelligence`
  }, [title])
  return (
    <div className="page-header">
      <div>
        {breadcrumb && <div className="breadcrumb no-print">{breadcrumb}</div>}
        <h1>{title}</h1>
        {subtitle && <div className="subtitle">{subtitle}</div>}
      </div>
      {actions && <div className="actions no-print">{actions}</div>}
    </div>
  )
}

export interface TabDef { key: string; label: ReactNode; count?: number | null }

export function Tabs({ tabs, active, onChange }: { tabs: TabDef[]; active: string; onChange: (key: string) => void }) {
  return (
    <div className="tabs no-print" role="tablist">
      {tabs.map((t) => (
        <button key={t.key} role="tab" aria-selected={active === t.key} className={active === t.key ? 'active' : ''} onClick={() => onChange(t.key)}>
          {t.label}
          {t.count != null && <span className="tab-count">{t.count}</span>}
        </button>
      ))}
    </div>
  )
}

export function Modal({ title, onClose, children, wide, footer }: { title: ReactNode; onClose: () => void; children: ReactNode; wide?: boolean; footer?: ReactNode }) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])
  return (
    <div className="modal-backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className={`modal dialog ${wide ? 'wide' : ''}`} role="dialog" aria-modal="true">
        <div className="modal-header">
          <h3>{title}</h3>
          <button className="icon-btn" onClick={onClose} aria-label="Kapat">✕</button>
        </div>
        <div className="modal-body">{children}</div>
        {footer && <div className="modal-footer">{footer}</div>}
      </div>
    </div>
  )
}

export function EmptyState({ title, children, action }: { title: ReactNode; children?: ReactNode; action?: ReactNode }) {
  return (
    <div className="empty-state">
      <div className="empty-title">{title}</div>
      {children && <div className="muted">{children}</div>}
      {action && <div style={{ marginTop: 12 }}>{action}</div>}
    </div>
  )
}

export const SeverityBadge = ({ severity }: { severity: string }) => <Badge tone={SEVERITY_TONES[severity]}>{label(SEVERITY_LABELS, severity)}</Badge>
export const RunStatusBadge = ({ status }: { status: string }) => <Badge tone={RUN_STATUS_TONES[status]}>{label(RUN_STATUS_LABELS, status)}</Badge>
export const DependencyBadge = ({ value }: { value: string }) => <Badge tone={DEPENDENCY_TONES[value]}>{label(DEPENDENCY_LABELS, value)}</Badge>
export const InsufficientBadge = () => <Badge tone="muted">{INSUFFICIENT_LABEL}</Badge>

/** Minimal data-fetching hook with reload support. */
export function useLoad<T>(loader: () => Promise<T>, deps: unknown[] = []) {
  const [data, setData] = useState<T | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [loading, setLoading] = useState(true)
  const [tick, setTick] = useState(0)

  useEffect(() => {
    let alive = true
    setLoading(true)
    loader()
      .then((d) => {
        if (alive) {
          setData(d)
          setError(null)
        }
      })
      .catch((e) => alive && setError(e))
      .finally(() => alive && setLoading(false))
    return () => {
      alive = false
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, tick])

  return { data, error, loading, reload: () => setTick((t) => t + 1) }
}
