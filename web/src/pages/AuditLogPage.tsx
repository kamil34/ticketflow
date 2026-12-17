import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import type { AuditEntry, PagedResult } from '../api/types'
import { formatDate, pluralize } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'

const ACTIONS: Record<string, string> = {
  'event.created': 'Event created',
  'event.updated': 'Event changed',
  'event.cancelled': 'Event cancelled',
  'session.signed_in': 'Signed in',
  'password.changed': 'Password changed',
  'password.reset': 'Password reset',
}

export default function AuditLogPage() {
  const [action, setAction] = useState('')
  const [page, setPage] = useState(1)
  const [result, setResult] = useState<PagedResult<AuditEntry> | null>(null)
  const [error, setError] = useState<string | null>(null)
  useDocumentTitle('Audit log')

  useEffect(() => {
    let current = true // a slow answer for the previous filter must not replace the new one
    api.adminAudit(action, page)
      .then(r => { if (current) { setResult(r); setError(null) } })
      .catch((e: unknown) => {
        if (!current) return
        setResult(null)
        setError(e instanceof ApiError && e.status === 403
          ? 'The audit log is for administrators only.'
          : 'Couldn’t load the audit log.')
      })
    return () => { current = false }
  }, [action, page])

  const changeAction = (value: string) => {
    setAction(value)
    setPage(1)
  }

  return (
    <section>
      <div className="page-header">
        <h1>Audit log</h1>
        <select className="audit-filter" value={action} onChange={e => changeAction(e.target.value)} aria-label="Entry type">
          <option value="">All entries</option>
          {Object.entries(ACTIONS).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
        </select>
      </div>
      <p className="muted">Changes to events, plus sign-ins and password changes of administrators and gate staff. Entries cannot be changed or deleted.</p>
      <p className="sr-only" role="status">
        {result && `${result.totalCount} ${pluralize(result.totalCount, ['entry', 'entries'])}`
          + (result.totalPages > 1 ? `, page ${result.page} of ${result.totalPages}` : '')}
      </p>
      {error && <p className="alert error" role="alert">{error}</p>}
      {!result && !error && <p className="muted">Loading…</p>}
      {result?.items.length === 0 && <p className="muted">No entries.</p>}
      {result && result.items.length > 0 && (
        <ul className="sales-list">
          {result.items.map(entry => <AuditRow key={entry.id} entry={entry} />)}
        </ul>
      )}
      {result && result.totalPages > 1 && (
        <nav className="pager" aria-label="Audit log pages">
          <button disabled={page <= 1} onClick={() => setPage(p => p - 1)}>← Newer</button>
          <span className="muted">Page {result.page} of {result.totalPages}</span>
          <button disabled={page >= result.totalPages} onClick={() => setPage(p => p + 1)}>Older →</button>
        </nav>
      )}
    </section>
  )
}

function AuditRow({ entry }: { entry: AuditEntry }) {
  return (
    <li className="card audit-row">
      <div className="audit-row-head">
        <div>
          <h2>{ACTIONS[entry.action] ?? entry.action}</h2>
          <p className="audit-details">{entry.details}</p>
          <p className="muted small">
            {entry.actorEmail ? `${entry.actorName} (${entry.actorEmail})` : `Deleted account ${entry.actorId}`}
            {entry.ipAddress && ` · ${entry.ipAddress}`}
          </p>
          {entry.subjectId && <Link to={`/events/${entry.subjectId}`} className="audit-link small">View event</Link>}
        </div>
        <time className="muted small audit-time" dateTime={entry.occurredAt}>{formatDate(entry.occurredAt)}</time>
      </div>
    </li>
  )
}
