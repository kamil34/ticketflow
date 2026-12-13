import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { api } from '../api/client'
import type { CheckInEvent, CheckInStats } from '../api/types'
import { isScannerSupported } from '../components/barcodeDetector'
import QrScanner from '../components/QrScanner'
import { formatDate } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'
import CheckInResultPanel from '../gate/CheckInResultPanel'
import { rejectionFrom, type CheckInOutcome } from '../gate/checkInOutcome'

const STATS_POLL_MS = 5000
/** A stale green panel must not wave the next person through - verdicts disappear after a few seconds. */
const OUTCOME_VISIBLE_MS = 6000
const EVENT_KEY = 'ticketflow.gate.event'

const readSavedEvent = () => {
  try { return localStorage.getItem(EVENT_KEY) } catch { return null }
}

export default function GatePage() {
  const [events, setEvents] = useState<CheckInEvent[] | null>(null)
  const [eventId, setEventId] = useState<string>('')
  const [loadedStats, setLoadedStats] = useState<CheckInStats | null>(null)
  const [outcome, setOutcome] = useState<CheckInOutcome | null>(null)
  const [checking, setChecking] = useState(false)
  const [manualToken, setManualToken] = useState('')
  const [cameraOn, setCameraOn] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const checkingRef = useRef(false)
  const scannerSupported = isScannerSupported()
  useDocumentTitle('Bramka wejściowa')

  useEffect(() => {
    api.checkInEvents()
      .then(list => {
        setEvents(list)
        const saved = readSavedEvent()
        const initial = list.find(e => e.id === saved) ?? list.find(e => e.isOpen) ?? list[0]
        if (initial) setEventId(initial.id)
      })
      .catch((e: Error) => setError(e.message))
  }, [])

  const refreshStats = useCallback(() => {
    if (!eventId) return
    api.checkInStats(eventId).then(setLoadedStats).catch(() => { /* keep the last known counter on a blip */ })
  }, [eventId])

  // Polling instead of SignalR: one cheap COUNT query per gate every few seconds is plenty for a counter.
  useEffect(() => {
    refreshStats()
    const timer = window.setInterval(refreshStats, STATS_POLL_MS)
    return () => window.clearInterval(timer)
  }, [refreshStats])

  useEffect(() => {
    if (!outcome) return
    const timer = window.setTimeout(() => setOutcome(null), OUTCOME_VISIBLE_MS)
    return () => window.clearTimeout(timer)
  }, [outcome])

  const selectEvent = (id: string) => {
    setEventId(id)
    setOutcome(null)
    try { localStorage.setItem(EVENT_KEY, id) } catch { /* storage unavailable */ }
  }

  const verify = useCallback(async (token: string) => {
    const trimmed = token.trim()
    if (!trimmed || !eventId || checkingRef.current) return
    checkingRef.current = true
    setChecking(true)
    try {
      setOutcome({ kind: 'admitted', result: await api.checkIn(eventId, trimmed) })
      refreshStats()
    } catch (e) {
      setOutcome(rejectionFrom(e))
    } finally {
      checkingRef.current = false
      setChecking(false)
    }
  }, [eventId, refreshStats])

  const submitManual = async (e: FormEvent) => {
    e.preventDefault()
    await verify(manualToken)
    setManualToken('')
  }

  if (!events) return error ? <p className="alert error" role="alert">{error}</p> : <p className="muted">Ładowanie…</p>

  const selected = events.find(e => e.id === eventId)
  // Never show the previous event's counter while the new one loads.
  const stats = loadedStats?.eventId === eventId ? loadedStats : null

  return (
    <section className="gate">
      <h1>Bramka wejściowa</h1>

      {events.length === 0
        ? <p className="muted">Brak wydarzeń, na które można teraz wpuszczać.</p>
        : (
          <label className="gate-event">
            <span className="small muted">Wydarzenie</span>
            <select value={eventId} onChange={e => selectEvent(e.target.value)}>
              {events.map(e => (
                <option key={e.id} value={e.id}>{e.title} · {formatDate(e.startsAt)}{e.isOpen ? '' : ' (zamknięte)'}</option>
              ))}
            </select>
          </label>
        )}

      {selected && (
        <>
          {/* Not a live region: the poll would repeat the counter every few seconds over the verdicts. */}
          <div className="gate-counter card">
            <span className="small muted">Wpuszczono</span>
            <strong>{stats ? `${stats.checkedIn} / ${stats.total}` : '–'}</strong>
            {stats && stats.total > 0 && (
              <progress max={stats.total} value={stats.checkedIn} aria-label="Postęp wpuszczania" />
            )}
            {!selected.isOpen && (
              <span className="small muted">Wpuszczanie: {formatDate(selected.checkInOpensAt)} – {formatDate(selected.checkInClosesAt)}</span>
            )}
          </div>

          {outcome
            ? <CheckInResultPanel outcome={outcome} />
            : <div className="gate-result idle">{checking ? 'Sprawdzanie…' : 'Gotowe do skanowania'}</div>}

          {scannerSupported
            ? (
              <div className="gate-camera">
                <button type="button" onClick={() => setCameraOn(on => !on)}>
                  {cameraOn ? 'Wyłącz kamerę' : 'Skanuj kamerą'}
                </button>
                {cameraOn && <QrScanner onScan={token => void verify(token)} paused={checking} />}
              </div>
            )
            : <p className="small muted">Ta przeglądarka nie obsługuje skanowania kamerą - wklej lub wpisz kod z biletu.</p>}

          <form className="gate-manual" onSubmit={submitManual}>
            <label htmlFor="gate-token" className="small muted">Kod biletu</label>
            <div className="gate-manual-row">
              <input
                id="gate-token"
                value={manualToken}
                onChange={e => setManualToken(e.target.value)}
                placeholder="Wklej kod z biletu"
                autoComplete="off"
                autoCapitalize="off"
                spellCheck={false}
              />
              <button className="primary" type="submit" disabled={checking || !manualToken.trim()}>Sprawdź</button>
            </div>
          </form>
        </>
      )}
    </section>
  )
}
