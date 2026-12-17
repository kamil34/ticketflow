import { useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { useLinkToken } from '../useLinkToken'
import { api, ApiError } from '../api/client'
import { useAuth } from '../auth/useAuth'
import { useDocumentTitle } from '../useDocumentTitle'

const INVALID_TOKEN = 'EmailVerification.InvalidToken'

/** Opened from the confirmation e-mail. Confirms on a click, not on load: mail scanners open links too. */
export default function VerifyEmailPage() {
  const { user, updateUser } = useAuth()
  const token = useLinkToken()
  const [status, setStatus] = useState<'ready' | 'done' | 'invalid-token'>(token ? 'ready' : 'invalid-token')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useDocumentTitle('Confirm address')
  // The button disappears after the click - focus moves to the outcome message instead of falling to <body>.
  const outcomeRef = useRef<HTMLParagraphElement>(null)
  useEffect(() => { if (busy) return; outcomeRef.current?.focus() }, [status, busy])

  if (!user) return null // guarded by RequireAuth
  const alreadyDone = status !== 'done' && user.emailVerified

  const confirm = async () => {
    setBusy(true)
    setError(null)
    try {
      await api.verifyEmail(token!)
      updateUser({ ...user, emailVerified: true })
      setStatus('done')
    } catch (err) {
      if (err instanceof ApiError && err.problem.code === INVALID_TOKEN) setStatus('invalid-token')
      else setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="auth card">
      <h1>Confirm address</h1>
      {(status === 'done' || alreadyDone) && (
        <>
          <p className="alert info" role="status" ref={outcomeRef} tabIndex={-1}>Address {user.email} is confirmed.</p>
          <Link to="/account">My account</Link>
        </>
      )}
      {status === 'invalid-token' && !alreadyDone && (
        <>
          <p className="alert error" role="alert" ref={outcomeRef} tabIndex={-1}>
            The link is invalid, has expired or belongs to another account. You’re signed in as {user.email}.
          </p>
          <Link to="/account">Send a new link from "My account"</Link>
        </>
      )}
      {status === 'ready' && !alreadyDone && (
        <>
          <p>Confirm that {user.email} is your address.</p>
          {error && <p className="alert error" role="alert">{error}</p>}
          <button className="primary" onClick={confirm} disabled={busy}>{busy ? 'Confirming…' : 'Confirm address'}</button>
        </>
      )}
    </section>
  )
}
