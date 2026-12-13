import { useState } from 'react'
import { api } from '../api/client'

/** "Add to calendar" - downloads the ticket's event as an .ics file (Google, Apple, Outlook). */
export default function CalendarButton({ ticketId, seatLabel }: { ticketId: string, seatLabel: string }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const download = async () => {
    setBusy(true)
    setError(null)
    try {
      await api.downloadTicketCalendar(ticketId)
    } catch (e) {
      setError((e as Error).message || 'Nie udało się pobrać pliku kalendarza.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <button type="button" className="link" disabled={busy} onClick={download} aria-label={`Dodaj do kalendarza: bilet ${seatLabel}`}>
        {busy ? 'Pobieranie…' : 'Dodaj do kalendarza'}
      </button>
      {error && <p className="alert error" role="alert">{error}</p>}
    </>
  )
}
