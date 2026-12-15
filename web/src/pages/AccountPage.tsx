import { useEffect, useId, useRef, useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import type { Session, UserRole } from '../api/types'
import { tooManyAttemptsMessage } from '../auth/tooManyAttempts'
import { useAuth } from '../auth/useAuth'
import { formatDate } from '../format'
import { useDocumentTitle } from '../useDocumentTitle'
import { describeDevice } from '../userAgent'

const WRONG_PASSWORD = 'Account.WrongPassword'
const SESSION_NOT_FOUND = 'Auth.SessionNotFound'

const ROLE_LABELS: Record<UserRole, string> = {
  Customer: 'Klient',
  Staff: 'Obsługa',
  Admin: 'Administrator',
}

function EmailConfirmation() {
  const { user } = useAuth()
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  if (!user || user.emailVerified) return null

  const send = async () => {
    setBusy(true)
    setMessage(null)
    setError(null)
    try {
      await api.requestEmailVerification()
      setMessage(`Wysłaliśmy link na ${user.email}. Jest ważny 24 godziny; kolejny możesz wysłać po 2 minutach.`)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="card account-section" aria-labelledby="confirm-heading">
      <h2 id="confirm-heading">Potwierdź adres e-mail</h2>
      <p className="muted small">Otwórz link z wiadomości, którą wysłaliśmy. Bez tego nikt nie przekaże Ci biletu.</p>
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      <div className="actions">
        <button onClick={send} disabled={busy}>{busy ? 'Wysyłanie…' : 'Wyślij link ponownie'}</button>
      </div>
    </section>
  )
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

function ChangePasswordForm({ onChanged }: { onChanged: () => void }) {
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
      onChanged()
    } catch (err) {
      setError(err instanceof ApiError && err.problem.code === WRONG_PASSWORD
        ? 'Obecne hasło jest nieprawidłowe.'
        : tooManyAttemptsMessage(err) ?? (err as Error).message)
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

/** `version` changes when something else ended sessions, so the list is loaded again. */
function SessionList({ version }: { version: number }) {
  const [sessions, setSessions] = useState<Session[] | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [ending, setEnding] = useState<string | null>(null)
  const heading = useRef<HTMLHeadingElement>(null)
  const [reload, setReload] = useState(0)

  useEffect(() => {
    let stale = false
    api.sessions()
      .then(loaded => { if (!stale) setSessions(loaded) })
      .catch(() => { if (!stale) setError('Nie udało się wczytać listy sesji.') })
    return () => { stale = true }
  }, [version, reload])

  const end = async (session: Session) => {
    setEnding(session.id)
    setMessage(null)
    setError(null)
    try {
      await api.endSession(session.id)
      setMessage(`Wylogowano: ${describeDevice(session.userAgent)}.`)
    } catch (err) {
      if (!(err instanceof ApiError && err.problem.code === SESSION_NOT_FOUND)) {
        setError((err as Error).message)
        setEnding(null)
        return
      }
      setMessage('Ta sesja była już zakończona.')
    }
    setSessions(list => list?.filter(s => s.id !== session.id) ?? null)
    setEnding(null)
    heading.current?.focus() // the button that had focus is gone
    setReload(n => n + 1)
  }

  return (
    <section className="card account-section" aria-labelledby="devices-heading">
      <h2 id="devices-heading" ref={heading} tabIndex={-1}>Zalogowane urządzenia</h2>
      <p className="muted small">
        Nie rozpoznajesz urządzenia? Wyloguj je i zmień hasło. Wylogowane urządzenie traci dostęp najpóźniej po 15 minutach.
      </p>
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      {!sessions && !error && <p className="muted">Ładowanie…</p>}
      {sessions && (
        <ul className="session-list">
          {sessions.map(session => {
            const device = describeDevice(session.userAgent)
            const signedIn = formatDate(session.signedInAt)
            return (
              <li key={session.id}>
                <div>
                  <strong>{device}</strong>{' '}
                  {session.isCurrent && <span className="badge">To urządzenie</span>}
                  <p className="muted small">
                    Zalogowano {signedIn} · ostatnio aktywne {formatDate(session.lastUsedAt)}
                    {session.ipAddress && ` · ${session.ipAddress}`}
                  </p>
                </div>
                {!session.isCurrent && (
                  <button onClick={() => end(session)} disabled={ending !== null}
                    aria-label={`Wyloguj: ${device}, zalogowano ${signedIn}`}>
                    {ending === session.id ? 'Wylogowywanie…' : 'Wyloguj'}
                  </button>
                )}
              </li>
            )
          })}
        </ul>
      )}
    </section>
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

function DataExport() {
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const download = async () => {
    setBusy(true)
    setError(null)
    try {
      await api.downloadAccountData()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="card account-section" aria-labelledby="export-heading">
      <h2 id="export-heading">Twoje dane</h2>
      <p className="muted small">
        Plik JSON ze wszystkim, co o Tobie przechowujemy: konto, sesje, rezerwacje, bilety (bez kodów QR) i listy oczekujących.
      </p>
      {error && <p className="alert error" role="alert">{error}</p>}
      <div className="actions">
        <button onClick={download} disabled={busy}>{busy ? 'Przygotowywanie…' : 'Pobierz moje dane'}</button>
      </div>
    </section>
  )
}

const DELETE_ERRORS: Record<string, string> = {
  [WRONG_PASSWORD]: 'Obecne hasło jest nieprawidłowe.',
  'Account.HasPendingReservations': 'Masz rezerwację czekającą na płatność. Opłać ją albo anuluj.',
  'Account.HasUpcomingTickets': 'Masz bilety na nadchodzące wydarzenia. Przekaż je komuś albo usuń konto po wydarzeniu.',
  'Account.HasOpenPayments': 'Twoje bilety albo zwrot pieniędzy są jeszcze w drodze. Spróbuj później.',
  'User.ConcurrentUpdate': 'Coś się właśnie zmieniło na koncie. Spróbuj ponownie.',
}

function DeleteAccount() {
  const { user, deleteAccount } = useAuth()
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  if (user?.role !== 'Customer') return null // the API refuses it as well

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await deleteAccount(password)
      navigate('/', { replace: true })
    } catch (err) {
      const code = err instanceof ApiError ? err.problem.code : undefined
      setError((code && DELETE_ERRORS[code]) || tooManyAttemptsMessage(err) || (err as Error).message)
      setBusy(false)
    }
  }

  const close = () => {
    setOpen(false)
    setPassword('')
    setError(null)
  }

  return (
    <section className="card account-section" aria-labelledby="delete-heading">
      <h2 id="delete-heading">Usunięcie konta</h2>
      <p className="muted small">
        Usuwa Twój e-mail, nazwę i zapisane urządzenia. Historia zakupów zostaje bez danych osobowych. Tego nie da się cofnąć.
      </p>
      {open ? (
        <form className="account-section" onSubmit={submit}>
          <label>Hasło, żeby potwierdzić
            <input type="password" value={password} onChange={e => setPassword(e.target.value)} required autoFocus
              autoComplete="current-password" />
          </label>
          {error && <p className="alert error" role="alert">{error}</p>}
          <div className="actions">
            <button className="danger" disabled={busy}>{busy ? 'Usuwanie…' : 'Usuń konto na zawsze'}</button>
            <button type="button" onClick={close} disabled={busy}>Anuluj</button>
          </div>
        </form>
      ) : (
        <div className="actions">
          <button className="danger" onClick={() => setOpen(true)}>Usuń konto</button>
        </div>
      )}
    </section>
  )
}

export default function AccountPage() {
  const { user } = useAuth()
  const [sessionsVersion, setSessionsVersion] = useState(0)
  useDocumentTitle('Moje konto')
  if (!user) return null // guarded by RequireAuth

  return (
    <div className="account stack">
      <h1>Moje konto</h1>
      <dl className="card layout-summary">
        <div>
          <dt>E-mail</dt>
          <dd>{user.email} {user.emailVerified && <span className="badge">Potwierdzony</span>}</dd>
        </div>
        <div>
          <dt>Rola</dt>
          <dd>{ROLE_LABELS[user.role]}</dd>
        </div>
      </dl>
      <EmailConfirmation />
      <ProfileForm />
      <ChangePasswordForm onChanged={() => setSessionsVersion(v => v + 1)} />
      <SessionList version={sessionsVersion} />
      <LogoutEverywhere />
      <DataExport />
      <DeleteAccount />
    </div>
  )
}
