import { useId, useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import type { UserRole } from '../api/types'
import { useAuth } from '../auth/useAuth'
import { useDocumentTitle } from '../useDocumentTitle'

const WRONG_PASSWORD = 'Account.WrongPassword'

const ROLE_LABELS: Record<UserRole, string> = {
  Customer: 'Klient',
  Staff: 'Obsługa',
  Admin: 'Administrator',
}

function ProfileForm() {
  const { user, updateUser } = useAuth()
  const [displayName, setDisplayName] = useState(user?.displayName ?? '')
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const trimmed = displayName.trim()
  const unchanged = trimmed === user?.displayName

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setMessage(null)
    setError(null)
    try {
      const updated = await api.updateProfile(trimmed)
      updateUser(updated)
      setDisplayName(updated.displayName)
      setMessage('Zapisano.')
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="card account-section" onSubmit={submit}>
      <h2>Nazwa wyświetlana</h2>
      <label>Nazwa wyświetlana
        {/* A plain input never contains line breaks, which the API rejects. */}
        <input value={displayName} onChange={e => { setDisplayName(e.target.value); setMessage(null) }} required
          maxLength={100} autoComplete="nickname" />
      </label>
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      <button className="primary" disabled={busy || !trimmed || unchanged}>{busy ? 'Zapisywanie…' : 'Zapisz'}</button>
    </form>
  )
}

function ChangePasswordForm() {
  const [current, setCurrent] = useState('')
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const mismatch = repeat !== '' && password !== repeat
  const id = useId()
  const hintId = `${id}-hint`
  const mismatchId = `${id}-mismatch`

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setMessage(null)
    if (password !== repeat) {
      setError('Hasła nie są takie same.')
      return
    }
    setBusy(true)
    setError(null)
    try {
      const { endedSessions } = await api.changePassword(current, password)
      setCurrent('')
      setPassword('')
      setRepeat('')
      setMessage(`Hasło zostało zmienione. Wylogowano z innych urządzeń: ${endedSessions}.`)
    } catch (err) {
      setError(err instanceof ApiError && err.problem.code === WRONG_PASSWORD
        ? 'Obecne hasło jest nieprawidłowe.'
        : (err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="card account-section" onSubmit={submit}>
      <h2>Zmiana hasła</h2>
      <label>Obecne hasło
        <input type="password" value={current} onChange={e => setCurrent(e.target.value)} required
          autoComplete="current-password" />
      </label>
      <label>Nowe hasło
        <input type="password" value={password} onChange={e => setPassword(e.target.value)} required minLength={8}
          autoComplete="new-password" aria-describedby={hintId} />
      </label>
      <span id={hintId} className="muted small">Co najmniej 8 znaków, w tym wielka litera i cyfra.</span>
      <label>Powtórz nowe hasło
        <input type="password" value={repeat} onChange={e => setRepeat(e.target.value)} required
          autoComplete="new-password" aria-invalid={mismatch}
          aria-describedby={mismatch && !error ? mismatchId : undefined} />
      </label>
      {mismatch && !error && <span id={mismatchId} className="field-error">Hasła nie są takie same.</span>}
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      <button className="primary" disabled={busy}>{busy ? 'Zapisywanie…' : 'Zmień hasło'}</button>
    </form>
  )
}

function LogoutEverywhere() {
  const { logoutEverywhere } = useAuth()
  const navigate = useNavigate()
  const [confirming, setConfirming] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const confirm = async () => {
    setBusy(true)
    setError(null)
    try {
      await logoutEverywhere()
      navigate('/login', { replace: true })
    } catch (err) {
      setError((err as Error).message)
      setBusy(false)
    }
  }

  return (
    <section className="card account-section" aria-labelledby="sessions-heading">
      <h2 id="sessions-heading">Sesje</h2>
      <p className="muted small">Kończy wszystkie sesje konta - także tę. Trzeba będzie zalogować się ponownie.</p>
      {confirming ? (
        <div className="actions" role="group" aria-label="Potwierdzenie wylogowania">
          <span>Na pewno wylogować ze wszystkich urządzeń?</span>
          <button className="danger" onClick={confirm} disabled={busy}>
            {busy ? 'Wylogowywanie…' : 'Tak, wyloguj wszędzie'}
          </button>
          <button onClick={() => setConfirming(false)} disabled={busy}>Anuluj</button>
        </div>
      ) : (
        <div className="actions">
          <button className="danger" onClick={() => setConfirming(true)}>Wyloguj ze wszystkich urządzeń</button>
        </div>
      )}
      {error && <p className="alert error" role="alert">{error}</p>}
    </section>
  )
}

export default function AccountPage() {
  const { user } = useAuth()
  useDocumentTitle('Moje konto')
  if (!user) return null // guarded by RequireAuth

  return (
    <div className="account stack">
      <h1>Moje konto</h1>
      <dl className="card layout-summary">
        <div>
          <dt>E-mail</dt>
          <dd>{user.email}</dd>
        </div>
        <div>
          <dt>Rola</dt>
          <dd>{ROLE_LABELS[user.role]}</dd>
        </div>
      </dl>
      <ProfileForm />
      <ChangePasswordForm />
      <LogoutEverywhere />
    </div>
  )
}
