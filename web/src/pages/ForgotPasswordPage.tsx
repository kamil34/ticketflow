import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import { useDocumentTitle } from '../useDocumentTitle'

export default function ForgotPasswordPage() {
  const [email, setEmail] = useState('')
  const [sent, setSent] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useDocumentTitle('Forgot your password?')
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
      <h1>Forgot your password?</h1>
      {sent ? (
        // Same message for every address: the API never reveals whether an account exists.
        <p className="alert info" role="status" ref={sentRef} tabIndex={-1}>
          If an account with this address exists, we sent it a link for changing the password. Check your inbox.
        </p>
      ) : (
        <form onSubmit={submit}>
          <p className="muted small">Enter the account’s e-mail address - we’ll send a link for setting a new password to it.</p>
          <label>E-mail
            <input type="email" value={email} onChange={e => setEmail(e.target.value)} required autoComplete="email" />
          </label>
          {error && <p className="alert error" role="alert">{error}</p>}
          <button className="primary" disabled={busy}>{busy ? 'Sending…' : 'Send link'}</button>
        </form>
      )}
      <Link to="/login">Back to sign-in</Link>
    </section>
  )
}
