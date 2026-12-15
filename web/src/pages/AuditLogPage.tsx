import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import type { AuditEntry, PagedResult } from '../api/types'
import { formatDate, pluralize } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'

const ACTIONS: Record<string, string> = {
  'event.created': 'Utworzenie wydarzenia',
  'event.updated': 'Zmiana wydarzenia',
  'event.cancelled': 'Odwołanie wydarzenia',
  'session.signed_in': 'Logowanie',
  'password.changed': 'Zmiana hasła',
  'password.reset': 'Reset hasła',
}

export default function AuditLogPage() {
  const [action, setAction] = useState('')
  const [page, setPage] = useState(1)
  const [result, setResult] = useState<PagedResult<AuditEntry> | null>(null)
  const [error, setError] = useState<string | null>(null)
  useDocumentTitle('Dziennik')

  useEffect(() => {
    let current = true // a slow answer for the previous filter must not replace the new one
    api.adminAudit(action, page)
      .then(r => { if (current) { setResult(r); setError(null) } })
      .catch((e: unknown) => {
        if (!current) return
        setResult(null)
        setError(e instanceof ApiError && e.status === 403
          ? 'Dziennik jest dostępny tylko dla administratorów.'
          : 'Nie udało się wczytać dziennika.')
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
        <h1>Dziennik</h1>
        <select className="audit-filter" value={action} onChange={e => changeAction(e.target.value)} aria-label="Rodzaj wpisu">
          <option value="">Wszystkie wpisy</option>
          {Object.entries(ACTIONS).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
        </select>
      </div>
      <p className="muted">Zmiany w wydarzeniach oraz logowania i zmiany haseł administratorów i obsługi. Wpisów nie można zmienić ani usunąć.</p>
      <p className="sr-only" role="status">
        {result && `${result.totalCount} ${pluralize(result.totalCount, ['wpis', 'wpisy', 'wpisów'])}`
          + (result.totalPages > 1 ? `, strona ${result.page} z ${result.totalPages}` : '')}
      </p>
      {error && <p className="alert error" role="alert">{error}</p>}
      {!result && !error && <p className="muted">Ładowanie…</p>}
      {result?.items.length === 0 && <p className="muted">Brak wpisów.</p>}
      {result && result.items.length > 0 && (
        <ul className="sales-list">
          {result.items.map(entry => <AuditRow key={entry.id} entry={entry} />)}
        </ul>
      )}
      {result && result.totalPages > 1 && (
        <nav className="pager" aria-label="Strony dziennika">
          <button disabled={page <= 1} onClick={() => setPage(p => p - 1)}>← Nowsze</button>
          <span className="muted">Strona {result.page} z {result.totalPages}</span>
          <button disabled={page >= result.totalPages} onClick={() => setPage(p => p + 1)}>Starsze →</button>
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
            {entry.actorEmail ? `${entry.actorName} (${entry.actorEmail})` : `Usunięte konto ${entry.actorId}`}
            {entry.ipAddress && ` · ${entry.ipAddress}`}
          </p>
          {entry.subjectId && <Link to={`/events/${entry.subjectId}`} className="audit-link small">Zobacz wydarzenie</Link>}
        </div>
        <time className="muted small audit-time" dateTime={entry.occurredAt}>{formatDate(entry.occurredAt)}</time>
      </div>
    </li>
  )
}
