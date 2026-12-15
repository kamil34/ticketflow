import { useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { tooManyAttemptsMessage } from '../auth/tooManyAttempts'
import { useAuth } from '../auth/useAuth'
import { useDocumentTitle } from '../useDocumentTitle'

/** Set only by docker compose and in development: an image built for a deployment doesn't contain the demo passwords. */
const DEMO = import.meta.env.VITE_DEMO_ACCOUNTS === 'true'

export default function LoginPage() {
  const { login, register } = useAuth()
  const navigate = useNavigate()
  const from = (useLocation().state as { from?: string } | null)?.from ?? '/'
  const [mode, setMode] = useState<'login' | 'register'>('login')
  const [email, setEmail] = useState(DEMO ? 'demo@ticketflow.local' : '')
  const [password, setPassword] = useState(DEMO ? 'Demo1234!' : '')
  const [displayName, setDisplayName] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  useDocumentTitle(mode === 'login' ? 'Logowanie' : 'Rejestracja')

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      if (mode === 'login') await login(email, password)
      else await register(email, password, displayName)
      navigate(from, { replace: true })
    } catch (err) {
      setError(tooManyAttemptsMessage(err) ?? (err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="auth card">
      <h1>{mode === 'login' ? 'Logowanie' : 'Rejestracja'}</h1>
      <form onSubmit={submit}>
        {mode === 'register' && (
          <label>Imię / nick
            <input value={displayName} onChange={e => setDisplayName(e.target.value)} required maxLength={100}
              autoComplete="nickname" />
          </label>
        )}
        <label>E-mail
          <input type="email" value={email} onChange={e => setEmail(e.target.value)} required autoComplete="email" />
        </label>
        <label>Hasło
          <input type="password" value={password} onChange={e => setPassword(e.target.value)} required
            autoComplete={mode === 'login' ? 'current-password' : 'new-password'} />
        </label>
        {error && <p className="alert error" role="alert">{error}</p>}
        <button className="primary" disabled={busy}>{mode === 'login' ? 'Zaloguj' : 'Załóż konto'}</button>
      </form>
      {mode === 'login' && <Link to="/forgot-password">Nie pamiętasz hasła?</Link>}
      <button className="link" onClick={() => setMode(mode === 'login' ? 'register' : 'login')}>
        {mode === 'login' ? 'Nie masz konta? Zarejestruj się' : 'Masz konto? Zaloguj się'}
      </button>
      {DEMO && mode === 'login' && <p className="muted small">Konto demo jest wpisane; admin: admin@ticketflow.local / Admin123!</p>}
    </section>
  )
}
