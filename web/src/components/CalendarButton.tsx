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
      setError((e as Error).message || 'Couldn’t download the calendar file.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <button type="button" className="link" disabled={busy} onClick={download} aria-label={`Add to calendar: ticket ${seatLabel}`}>
        {busy ? 'Downloading…' : 'Add to calendar'}
      </button>
      {error && <p className="alert error" role="alert">{error}</p>}
    </>
  )
}
