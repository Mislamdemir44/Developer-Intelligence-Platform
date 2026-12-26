import { Component, type ErrorInfo, type ReactNode } from 'react'

/**
 * Catches rendering errors so a bug in one page shows a friendly message instead of a blank screen.
 * Technical details stay in the browser console.
 */
export class ErrorBoundary extends Component<{ children: ReactNode }, { error: Error | null }> {
  state = { error: null as Error | null }

  static getDerivedStateFromError(error: Error) {
    return { error }
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('Sayfa hatası', error, info.componentStack)
  }

  render() {
    if (!this.state.error) return this.props.children
    return (
      <div className="page">
        <div className="card">
          <h2 style={{ marginTop: 0 }}>Bu sayfa görüntülenirken bir sorun oluştu</h2>
          <p className="muted">Sayfayı yenilemeyi deneyin. Sorun devam ederse sistem yöneticinize bildirin.</p>
          <div className="row-actions">
            <button className="primary" onClick={() => window.location.reload()}>Sayfayı yenile</button>
            <button onClick={() => { this.setState({ error: null }); window.location.assign('/') }}>Ana sayfaya dön</button>
          </div>
        </div>
      </div>
    )
  }
}
