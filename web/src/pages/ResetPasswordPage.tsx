import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import { useDocumentTitle } from '../useDocumentTitle'

const INVALID_TOKEN = 'PasswordReset.InvalidToken'

export default function ResetPasswordPage() {
  const token = useSearchParams()[0].get('token')
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const [status, setStatus] = useState<'form' | 'done' | 'invalid-token'>('form')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useDocumentTitle('Zmiana hasła')
  // The form disappears after submitting - focus moves to the outcome message instead of falling to <body>.
  const outcomeRef = useRef<HTMLParagraphElement>(null)
  useEffect(() => { if (status !== 'form') outcomeRef.current?.focus() }, [status])

  if (!token) {
    return (
      <section className="auth card">
        <h1>Zmiana hasła</h1>
        <p className="alert error" role="alert">Brak tokenu w linku - otwórz link z wiadomości e-mail.</p>
        <Link to="/forgot-password">Wyślij nowy link</Link>
      </section>
    )
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (password !== repeat) {
      setError('Hasła nie są takie same.')
      return
    }
    setBusy(true)
    setError(null)
    try {
      await api.resetPassword(token, password)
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
      <h1>Zmiana hasła</h1>
      {status === 'done' && (
        <>
          <p className="alert info" role="status" ref={outcomeRef} tabIndex={-1}>Hasło zostało zmienione.</p>
          <Link to="/login">Zaloguj się</Link>
        </>
      )}
      {status === 'invalid-token' && (
        <>
          <p className="alert error" role="alert" ref={outcomeRef} tabIndex={-1}>Link jest nieprawidłowy lub wygasł.</p>
          <Link to="/forgot-password">Wyślij nowy link</Link>
        </>
      )}
      {status === 'form' && (
        <form onSubmit={submit}>
          <label>Nowe hasło
            <input type="password" value={password} onChange={e => setPassword(e.target.value)} required
              autoComplete="new-password" aria-describedby="reset-password-hint" />
          </label>
          <span id="reset-password-hint" className="muted small">Co najmniej 8 znaków, w tym wielka litera i cyfra.</span>
          <label>Powtórz nowe hasło
            <input type="password" value={repeat} onChange={e => setRepeat(e.target.value)} required
              autoComplete="new-password" />
          </label>
          {error && <p className="alert error" role="alert">{error}</p>}
          <button className="primary" disabled={busy}>{busy ? 'Zapisywanie…' : 'Zmień hasło'}</button>
        </form>
      )}
    </section>
  )
}
