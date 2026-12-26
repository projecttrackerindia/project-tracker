import { Component, type ReactNode } from 'react'

/** When something on a page breaks, that page says so calmly and everything around it goes on working. `at` changes with the page, and a new page starts afresh. */
export class Boundary extends Component<{ at?: string; children: ReactNode }, { broken: boolean; at?: string }> {
  state = { broken: false, at: this.props.at }
  static getDerivedStateFromError() { return { broken: true } }
  static getDerivedStateFromProps(p: { at?: string }, s: { broken: boolean; at?: string }) { return p.at !== s.at ? { broken: false, at: p.at } : null }
  render() {
    if (!this.state.broken) return this.props.children
    return (
      <main id="main" className="main">
        <section className="panel white stack" role="alert" style={{ maxWidth: 560, margin: '48px auto' }}>
          <h1 style={{ margin: 0, fontSize: 24 }}>This page didn’t open</h1>
          <p style={{ margin: 0 }}>Something in it couldn’t be shown. Your work is safe. Reloading usually helps. If it comes back, write to <a href="mailto:support@projecttracker.in">support@projecttracker.in</a>.</p>
          <div className="notice-acts"><button type="button" className="btn" onClick={() => location.reload()}>Reload</button><a className="btn ghost" href="/">Go to Home</a></div>
        </section>
      </main>
    )
  }
}
