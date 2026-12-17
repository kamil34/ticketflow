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
  Customer: 'Customer',
  Staff: 'Gate staff',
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
      setMessage(`We sent a link to ${user.email}. It is valid for 24 hours; you can send another one after 2 minutes.`)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="card account-section" aria-labelledby="confirm-heading">
      <h2 id="confirm-heading">Confirm your e-mail address</h2>
      <p className="muted small">Open the link in the message we sent. Until then nobody can pass a ticket on to you.</p>
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      <div className="actions">
        <button onClick={send} disabled={busy}>{busy ? 'Sending…' : 'Send the link again'}</button>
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
      setMessage('Saved.')
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="card account-section" onSubmit={submit}>
      <h2>Display name</h2>
      <label>Display name
        {/* A plain input never contains line breaks, which the API rejects. */}
        <input value={displayName} onChange={e => { setDisplayName(e.target.value); setMessage(null) }} required
          maxLength={100} autoComplete="nickname" />
      </label>
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      <button className="primary" disabled={busy || !trimmed || unchanged}>{busy ? 'Saving…' : 'Save'}</button>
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
      setError('The passwords don’t match.')
      return
    }
    setBusy(true)
    setError(null)
    try {
      const { endedSessions } = await api.changePassword(current, password)
      setCurrent('')
      setPassword('')
      setRepeat('')
      setMessage(`Password changed. Signed out of other devices: ${endedSessions}.`)
      onChanged()
    } catch (err) {
      setError(err instanceof ApiError && err.problem.code === WRONG_PASSWORD
        ? 'The current password is not correct.'
        : tooManyAttemptsMessage(err) ?? (err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="card account-section" onSubmit={submit}>
      <h2>Change password</h2>
      <label>Current password
        <input type="password" value={current} onChange={e => setCurrent(e.target.value)} required
          autoComplete="current-password" />
      </label>
      <label>New password
        <input type="password" value={password} onChange={e => setPassword(e.target.value)} required minLength={8}
          autoComplete="new-password" aria-describedby={hintId} />
      </label>
      <span id={hintId} className="muted small">At least 8 characters, including a capital letter and a digit.</span>
      <label>Repeat the new password
        <input type="password" value={repeat} onChange={e => setRepeat(e.target.value)} required
          autoComplete="new-password" aria-invalid={mismatch}
          aria-describedby={mismatch && !error ? mismatchId : undefined} />
      </label>
      {mismatch && !error && <span id={mismatchId} className="field-error">The passwords don’t match.</span>}
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      <button className="primary" disabled={busy}>{busy ? 'Saving…' : 'Change password'}</button>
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
      .catch(() => { if (!stale) setError('Couldn’t load the session list.') })
    return () => { stale = true }
  }, [version, reload])

  const end = async (session: Session) => {
    setEnding(session.id)
    setMessage(null)
    setError(null)
    try {
      await api.endSession(session.id)
      setMessage(`Signed out: ${describeDevice(session.userAgent)}.`)
    } catch (err) {
      if (!(err instanceof ApiError && err.problem.code === SESSION_NOT_FOUND)) {
        setError((err as Error).message)
        setEnding(null)
        return
      }
      setMessage('That session had already ended.')
    }
    setSessions(list => list?.filter(s => s.id !== session.id) ?? null)
    setEnding(null)
    heading.current?.focus() // the button that had focus is gone
    setReload(n => n + 1)
  }

  return (
    <section className="card account-section" aria-labelledby="devices-heading">
      <h2 id="devices-heading" ref={heading} tabIndex={-1}>Signed-in devices</h2>
      <p className="muted small">
        Don’t recognise a device? Sign it out and change your password. A signed-out device loses access within 15 minutes.
      </p>
      {message && <p className="alert info" role="status">{message}</p>}
      {error && <p className="alert error" role="alert">{error}</p>}
      {!sessions && !error && <p className="muted">Loading…</p>}
      {sessions && (
        <ul className="session-list">
          {sessions.map(session => {
            const device = describeDevice(session.userAgent)
            const signedIn = formatDate(session.signedInAt)
            return (
              <li key={session.id}>
                <div>
                  <strong>{device}</strong>{' '}
                  {session.isCurrent && <span className="badge">This device</span>}
                  <p className="muted small">
                    Signed in {signedIn} · last active {formatDate(session.lastUsedAt)}
                    {session.ipAddress && ` · ${session.ipAddress}`}
                  </p>
                </div>
                {!session.isCurrent && (
                  <button onClick={() => end(session)} disabled={ending !== null}
                    aria-label={`Sign out: ${device}, signed in ${signedIn}`}>
                    {ending === session.id ? 'Signing out…' : 'Sign out'}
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
      <h2 id="sessions-heading">Sessions</h2>
      <p className="muted small">Ends every session of the account - this one too. You’ll have to sign in again.</p>
      {confirming ? (
        <div className="actions" role="group" aria-label="Confirm signing out">
          <span>Sign out of every device?</span>
          <button className="danger" onClick={confirm} disabled={busy}>
            {busy ? 'Signing out…' : 'Yes, sign out everywhere'}
          </button>
          <button onClick={() => setConfirming(false)} disabled={busy}>Cancel</button>
        </div>
      ) : (
        <div className="actions">
          <button className="danger" onClick={() => setConfirming(true)}>Sign out of every device</button>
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
      <h2 id="export-heading">Your data</h2>
      <p className="muted small">
        A JSON file with everything we keep about you: account, sessions, reservations, tickets (without QR codes) and waitlists.
      </p>
      {error && <p className="alert error" role="alert">{error}</p>}
      <div className="actions">
        <button onClick={download} disabled={busy}>{busy ? 'Preparing…' : 'Download my data'}</button>
      </div>
    </section>
  )
}

const DELETE_ERRORS: Record<string, string> = {
  [WRONG_PASSWORD]: 'The current password is not correct.',
  'Account.HasPendingReservations': 'You have a reservation waiting for payment. Pay for it or cancel it.',
  'Account.HasUpcomingTickets': 'You have tickets for upcoming events. Pass them on, or delete the account after the event.',
  'Account.HasOpenPayments': 'Your tickets or a refund are still on their way. Try again later.',
  'User.ConcurrentUpdate': 'Something on the account just changed. Please try again.',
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
      <h2 id="delete-heading">Delete account</h2>
      <p className="muted small">
        Removes your e-mail, name and saved devices. The purchase history stays, without personal data. This cannot be undone.
      </p>
      {open ? (
        <form className="account-section" onSubmit={submit}>
          <label>Password, to confirm
            <input type="password" value={password} onChange={e => setPassword(e.target.value)} required autoFocus
              autoComplete="current-password" />
          </label>
          {error && <p className="alert error" role="alert">{error}</p>}
          <div className="actions">
            <button className="danger" disabled={busy}>{busy ? 'Deleting…' : 'Delete the account for good'}</button>
            <button type="button" onClick={close} disabled={busy}>Cancel</button>
          </div>
        </form>
      ) : (
        <div className="actions">
          <button className="danger" onClick={() => setOpen(true)}>Delete account</button>
        </div>
      )}
    </section>
  )
}

export default function AccountPage() {
  const { user } = useAuth()
  const [sessionsVersion, setSessionsVersion] = useState(0)
  useDocumentTitle('My account')
  if (!user) return null // guarded by RequireAuth

  return (
    <div className="account stack">
      <h1>My account</h1>
      <dl className="card layout-summary">
        <div>
          <dt>E-mail</dt>
          <dd>{user.email} {user.emailVerified && <span className="badge">Confirmed</span>}</dd>
        </div>
        <div>
          <dt>Role</dt>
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
