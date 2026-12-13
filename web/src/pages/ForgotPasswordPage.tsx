import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import { useDocumentTitle } from '../useDocumentTitle'

export default function ForgotPasswordPage() {
  const [email, setEmail] = useState('')
  const [sent, setSent] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useDocumentTitle('Nie pamiętasz hasła?')
  // The form (and the focused button) disappears - focus moves to the confirmation, which is read out.
  const sentRef = useRef<HTMLParagraphElement>(null)
  useEffect(() => { if (sent) sentRef.current?.focus() }, [sent])

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await api.requestPasswordReset(email.trim())
      setSent(true)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="auth card">
      <h1>Nie pamiętasz hasła?</h1>
      {sent ? (
        // Same message for every address: the API never reveals whether an account exists.
        <p className="alert info" role="status" ref={sentRef} tabIndex={-1}>
          Jeśli konto z tym adresem istnieje, wysłaliśmy link do zmiany hasła. Sprawdź skrzynkę.
        </p>
      ) : (
        <form onSubmit={submit}>
          <p className="muted small">Podaj adres e-mail konta - wyślemy na niego link do ustawienia nowego hasła.</p>
          <label>E-mail
            <input type="email" value={email} onChange={e => setEmail(e.target.value)} required autoComplete="email" />
          </label>
          {error && <p className="alert error" role="alert">{error}</p>}
          <button className="primary" disabled={busy}>{busy ? 'Wysyłanie…' : 'Wyślij link'}</button>
        </form>
      )}
      <Link to="/login">Wróć do logowania</Link>
    </section>
  )
}
