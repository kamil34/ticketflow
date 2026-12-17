import { useEffect, useId, useRef, useState, type FormEvent } from 'react'
import { api, ApiError } from '../api/client'

const ERROR_MESSAGES: Record<string, string> = {
  'Ticket.RecipientNotFound': 'No account has confirmed this address - ask the person to sign up and confirm their e-mail.',
  'Ticket.TransferToSelf': 'This is your own address.',
}

/** Friendlier message for a failed transfer; codes without a dedicated text fall back to the API message. */
function transferErrorMessage(e: unknown): string {
  const code = e instanceof ApiError ? e.problem.code : undefined
  return (code && ERROR_MESSAGES[code]) ?? (e as Error).message
}

interface Props {
  ticketId: string
  seatLabel: string
  /** Called after the server accepted the transfer (the ticket is no longer the user's). */
  onTransferred: () => void
}

/** "Pass on" button that unfolds an inline form for passing the ticket on to another account. */
export default function TicketTransfer({ ticketId, seatLabel, onTransferred }: Props) {
  const [open, setOpen] = useState(false)
  const [email, setEmail] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const id = useId()
  const openButton = useRef<HTMLButtonElement>(null)
  // Set when the form is cancelled: focus goes back to the "Pass on" button instead of falling to <body>.
  const restoreFocus = useRef(false)
  useEffect(() => {
    if (open || !restoreFocus.current) return
    restoreFocus.current = false
    openButton.current?.focus()
  }, [open])

  const close = () => {
    setOpen(false)
    setEmail('')
    setError(null)
  }
  const cancel = () => {
    restoreFocus.current = true
    close()
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    setBusy(true)
    try {
      await api.transferTicket(ticketId, email.trim())
      close()
      onTransferred()
    } catch (err) {
      setError(transferErrorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  if (!open) {
    return (
      <div className="actions ticket-actions">
        <button ref={openButton} type="button" onClick={() => setOpen(true)} aria-label={`Pass on ticket ${seatLabel}`}>Pass on</button>
      </div>
    )
  }

  return (
    <form className="ticket-transfer" onSubmit={submit} aria-label={`Passing on ticket ${seatLabel}`}>
      <label className="field">Recipient’s e-mail
        {/* Someone else's address - the browser must not offer the user's own e-mail (autocomplete off). */}
        <input type="email" required autoFocus value={email} onChange={e => setEmail(e.target.value)} disabled={busy}
          autoComplete="off" aria-invalid={error ? true : undefined}
          aria-describedby={error ? `${id}-hint ${id}-error` : `${id}-hint`} />
      </label>
      <p id={`${id}-hint`} className="muted small">The ticket goes to the account with this address. Your QR code stops working.</p>
      {error && <p id={`${id}-error`} className="alert error" role="alert">{error}</p>}
      <div className="actions">
        <button type="submit" className="primary" disabled={busy || email.trim() === ''}>Pass on ticket</button>
        <button type="button" onClick={cancel} disabled={busy}>Cancel</button>
      </div>
    </form>
  )
}
