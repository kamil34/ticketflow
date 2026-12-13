import { cloneElement, useEffect, useId, useMemo, useRef, useState, type FormEvent, type InputHTMLAttributes, type ReactElement } from 'react'
import { useNavigate } from 'react-router-dom'
import {
  hasErrors, MAX_TOTAL_SEATS, nextRowLabel, normalizeRowLabel, parsePrice, parseSeatCount, summarizeLayout,
  toCreateEventRequest, validateDraft, type DraftErrors, type EventDraft, type RowDraft,
} from '../admin/eventDraft'
import { api, ApiError } from '../api/client'
import { formatMoney } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'

type RowField = 'row' | 'seatCount' | 'price'

export default function CreateEventPage() {
  const navigate = useNavigate()
  const nextKey = useRef(2)
  const [draft, setDraft] = useState<EventDraft>(() => ({
    title: '',
    venue: '',
    startsAt: '',
    rows: [
      { key: 0, row: 'A', seatCount: '10', price: '150' },
      { key: 1, row: 'B', seatCount: '10', price: '120' },
    ],
  }))
  // Field errors appear after the first submit attempt, then update live while the admin fixes them.
  const [submitted, setSubmitted] = useState(false)
  const [busy, setBusy] = useState(false)
  const [serverError, setServerError] = useState<Error | null>(null)
  useDocumentTitle('Nowe wydarzenie')

  // A rejected submit moves focus to the first invalid field, so its error is read out (WCAG 3.3.1).
  const formRef = useRef<HTMLFormElement>(null)
  const [submitAttempt, setSubmitAttempt] = useState(0)
  useEffect(() => {
    if (submitAttempt) formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus()
  }, [submitAttempt])

  const errors = useMemo(() => validateDraft(draft), [draft])
  const summary = summarizeLayout(draft.rows)
  const shown: DraftErrors = submitted ? errors : { rows: {} }

  const setField = (field: 'title' | 'venue' | 'startsAt', value: string) => setDraft(d => ({ ...d, [field]: value }))
  const setRow = (key: number, field: RowField, value: string) =>
    setDraft(d => ({ ...d, rows: d.rows.map(r => (r.key === key ? { ...r, [field]: value } : r)) }))
  const addRow = () => {
    const key = nextKey.current++
    setDraft(d => {
      // New row copies the previous one's size and price - the common case for a theatre-style hall.
      const last = d.rows.at(-1)
      const row: RowDraft = { key, row: nextRowLabel(d.rows), seatCount: last?.seatCount ?? '10', price: last?.price ?? '100' }
      return { ...d, rows: [...d.rows, row] }
    })
  }
  const removeRow = (key: number) => setDraft(d => ({ ...d, rows: d.rows.filter(r => r.key !== key) }))

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setSubmitted(true)
    setServerError(null)
    if (hasErrors(errors)) {
      setSubmitAttempt(n => n + 1)
      return
    }

    setBusy(true)
    try {
      const { id } = await api.createEvent(toCreateEventRequest(draft))
      navigate(`/events/${id}`)
    } catch (err) {
      setServerError(err as Error)
      setBusy(false)
    }
  }

  const serverFieldErrors = serverError instanceof ApiError ? Object.entries(serverError.problem.errors ?? {}) : []
  const layoutError = errors.layout && (submitted || summary.totalSeats > MAX_TOTAL_SEATS) ? errors.layout : undefined

  return (
    <section>
      <h1>Nowe wydarzenie</h1>
      <p className="muted">Uzupełnij dane i zdefiniuj rzędy - podgląd sali aktualizuje się na bieżąco. Wszystkie pola są wymagane.</p>

      <form className="admin-form" onSubmit={submit} noValidate ref={formRef}>
        <div className="card form-grid">
          <Field label="Nazwa" error={shown.title}>
            <input value={draft.title} onChange={e => setField('title', e.target.value)} maxLength={200} required />
          </Field>
          <Field label="Miejsce" error={shown.venue}>
            <input value={draft.venue} onChange={e => setField('venue', e.target.value)} maxLength={200} required />
          </Field>
          <Field label="Data i godzina" error={shown.startsAt}>
            <input type="datetime-local" value={draft.startsAt} onChange={e => setField('startsAt', e.target.value)} required />
          </Field>
        </div>

        <div className="card">
          <div className="page-header">
            <h2>Rzędy</h2>
            <button type="button" onClick={addRow}>+ Dodaj rząd</button>
          </div>
          {draft.rows.length === 0 && <p className="muted">Brak rzędów.</p>}
          <div className="stack row-list">
            {draft.rows.map((r, i) => {
              const rowErrors = shown.rows[r.key] ?? {}
              return (
                <fieldset key={r.key} className="row-editor">
                  <legend className="sr-only">Rząd {i + 1}</legend>
                  <Field label="Rząd" error={rowErrors.row}>
                    <input aria-label={`Oznaczenie rzędu ${i + 1}`} value={r.row} onChange={e => setRow(r.key, 'row', e.target.value)} maxLength={5} required />
                  </Field>
                  <Field label="Liczba miejsc" error={rowErrors.seatCount}>
                    <input aria-label={`Liczba miejsc w rzędzie ${i + 1}`} type="number" inputMode="numeric" min={1} max={100} value={r.seatCount}
                      onChange={e => setRow(r.key, 'seatCount', e.target.value)} required />
                  </Field>
                  <Field label="Cena (zł)" error={rowErrors.price}>
                    <input aria-label={`Cena w rzędzie ${i + 1}`} inputMode="decimal" value={r.price} onChange={e => setRow(r.key, 'price', e.target.value)} required />
                  </Field>
                  <button type="button" className="danger" onClick={() => removeRow(r.key)}
                    aria-label={`Usuń rząd ${i + 1}`}>Usuń</button>
                </fieldset>
              )
            })}
          </div>
        </div>

        <div className="card">
          <h2>Podgląd sali</h2>
          <div className="stage" aria-hidden="true">SCENA</div>
          {/* One image for assistive tech (an aria-label on a plain div is ignored); its numbers are in the summary below. */}
          <div className="seat-map preview" role="img" aria-label="Podgląd układu miejsc">
            {draft.rows.map(r => {
              const seats = parseSeatCount(r.seatCount) ?? 0
              const price = parsePrice(r.price)
              const label = normalizeRowLabel(r.row) || '?'
              return seats > 0 && (
                <div key={r.key} className="seat-row">
                  <span className="row-label">{label}</span>
                  {Array.from({ length: seats }, (_, n) => (
                    <span key={n} className="seat available" title={`${label}${n + 1}`}>{n + 1}</span>
                  ))}
                  {price !== null && <span className="row-price muted small">{formatMoney(price)}</span>}
                </div>
              )
            })}
          </div>
          <dl className="layout-summary">
            <div>
              <dt>Łącznie miejsc</dt>
              <dd className={summary.totalSeats > MAX_TOTAL_SEATS ? 'over-limit' : undefined} data-testid="total-seats">
                {summary.totalSeats} / {MAX_TOTAL_SEATS}
              </dd>
            </div>
            <div>
              <dt>Wartość sali</dt>
              <dd data-testid="capacity-value">{formatMoney(summary.capacityValue)}</dd>
            </div>
          </dl>
          {layoutError && <p className="alert error" role="alert">{layoutError}</p>}
        </div>

        {serverError && (
          <div className="alert error" role="alert">
            {serverFieldErrors.length > 0
              ? <ul>{serverFieldErrors.map(([field, messages]) => <li key={field}>{field}: {messages.join(' ')}</li>)}</ul>
              : <p>{serverError.message}</p>}
          </div>
        )}

        <div className="summary card">
          <span className="muted">{draft.rows.length} rzędów · {summary.totalSeats} miejsc</span>
          <button className="primary" disabled={busy}>{busy ? 'Tworzę…' : 'Utwórz wydarzenie'}</button>
        </div>
      </form>
    </section>
  )
}

/** Label + input + inline error, wired up for assistive tech (aria-invalid / aria-describedby). */
function Field({ label, error, children }: {
  label: string
  error?: string
  children: ReactElement<InputHTMLAttributes<HTMLInputElement>>
}) {
  const id = useId()
  const errorId = `${id}-error`
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {cloneElement(children, { id, 'aria-invalid': error ? true : undefined, 'aria-describedby': error ? errorId : undefined })}
      {error && <span id={errorId} className="field-error">{error}</span>}
    </div>
  )
}
