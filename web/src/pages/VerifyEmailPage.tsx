import { useEffect, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import { useAuth } from '../auth/useAuth'
import { useDocumentTitle } from '../useDocumentTitle'

const INVALID_TOKEN = 'EmailVerification.InvalidToken'

/** Opened from the confirmation e-mail. Confirms on a click, not on load: mail scanners open links too. */
export default function VerifyEmailPage() {
  const { user, updateUser } = useAuth()
  const token = useSearchParams()[0].get('token')
  const [status, setStatus] = useState<'ready' | 'done' | 'invalid-token'>(token ? 'ready' : 'invalid-token')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useDocumentTitle('Potwierdzenie adresu')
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
      <h1>Potwierdzenie adresu</h1>
      {(status === 'done' || alreadyDone) && (
        <>
          <p className="alert info" role="status" ref={outcomeRef} tabIndex={-1}>Adres {user.email} jest potwierdzony.</p>
          <Link to="/account">Moje konto</Link>
        </>
      )}
      {status === 'invalid-token' && !alreadyDone && (
        <>
          <p className="alert error" role="alert" ref={outcomeRef} tabIndex={-1}>
            Link jest nieprawidłowy, wygasł albo dotyczy innego konta. Jesteś zalogowany jako {user.email}.
          </p>
          <Link to="/account">Wyślij nowy link z „Moje konto”</Link>
        </>
      )}
      {status === 'ready' && !alreadyDone && (
        <>
          <p>Potwierdź, że {user.email} to Twój adres.</p>
          {error && <p className="alert error" role="alert">{error}</p>}
          <button className="primary" onClick={confirm} disabled={busy}>{busy ? 'Potwierdzanie…' : 'Potwierdź adres'}</button>
        </>
      )}
    </section>
  )
}
