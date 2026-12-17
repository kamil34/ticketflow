import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useLinkToken } from '../useLinkToken'
import { api, ApiError } from '../api/client'
import { useDocumentTitle } from '../useDocumentTitle'

const INVALID_TOKEN = 'PasswordReset.InvalidToken'

export default function ResetPasswordPage() {
  const token = useLinkToken()
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const [status, setStatus] = useState<'form' | 'done' | 'invalid-token'>('form')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useDocumentTitle('Change password')
  // The form disappears after submitting - focus moves to the outcome message instead of falling to <body>.
  const outcomeRef = useRef<HTMLParagraphElement>(null)
  useEffect(() => { if (status !== 'form') outcomeRef.current?.focus() }, [status])

  if (!token) {
    return (
      <section className="auth card">
        <h1>Change password</h1>
        <p className="alert error" role="alert">The link has no token - open the link from the e-mail.</p>
        <Link to="/forgot-password">Send a new link</Link>
      </section>
    )
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (password !== repeat) {
      setError('The passwords don’t match.')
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
      <h1>Change password</h1>
      {status === 'done' && (
        <>
          <p className="alert info" role="status" ref={outcomeRef} tabIndex={-1}>Your password was changed.</p>
          <Link to="/login">Sign in</Link>
        </>
      )}
      {status === 'invalid-token' && (
        <>
          <p className="alert error" role="alert" ref={outcomeRef} tabIndex={-1}>The link is invalid or has expired.</p>
          <Link to="/forgot-password">Send a new link</Link>
        </>
      )}
      {status === 'form' && (
        <form onSubmit={submit}>
          <label>New password
            <input type="password" value={password} onChange={e => setPassword(e.target.value)} required
              autoComplete="new-password" aria-describedby="reset-password-hint" />
          </label>
          <span id="reset-password-hint" className="muted small">At least 8 characters, including a capital letter and a digit.</span>
          <label>Repeat the new password
            <input type="password" value={repeat} onChange={e => setRepeat(e.target.value)} required
              autoComplete="new-password" />
          </label>
          {error && <p className="alert error" role="alert">{error}</p>}
          <button className="primary" disabled={busy}>{busy ? 'Saving…' : 'Change password'}</button>
        </form>
      )}
    </section>
  )
}
