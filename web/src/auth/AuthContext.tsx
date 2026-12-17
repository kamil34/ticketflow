import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, refreshSession, setSessionRefreshedHandler, setUnauthorizedHandler, tokenStore } from '../api/client'
import type { AuthResponse, User } from '../api/types'
import { openSessionChannel, page } from './sessionChannel'
import { AuthContext, type AuthState } from './useAuth'

/**
 * Nothing about the session is persisted in the browser: the access token is kept in memory and the user profile
 * comes from the server. On start we ask /api/auth/refresh (httpOnly cookie) whether a session exists, and render
 * the app only once that is known - so protected routes never flash a redirect to /login after a reload.
 */
export function AuthProvider({ children }: { children: ReactNode }) {
  const navigate = useNavigate()
  const [user, setUser] = useState<User | null>(null)
  const [ready, setReady] = useState(false)
  // Who is signed in, for the cross-tab messages. Set together with the state, not in an effect after the render:
  // a message arriving in between would otherwise be compared with the previous user and reload the tab for nothing.
  const userId = useRef<string | null>(null)
  const show = useCallback((next: User | null) => {
    userId.current = next?.id ?? null
    setUser(next)
  }, [])

  const apply = useCallback((response: AuthResponse | null) => {
    tokenStore.set(response?.accessToken ?? null)
    show(response?.user ?? null)
  }, [show])

  useEffect(() => {
    setSessionRefreshedHandler(session => show(session.user))
    setUnauthorizedHandler(() => {
      apply(null)
      navigate('/login', { replace: true, state: { from: window.location.pathname + window.location.search + window.location.hash } })
    })
    return () => {
      setSessionRefreshedHandler(null)
      setUnauthorizedHandler(null)
    }
  }, [apply, navigate, show])

  const channel = useRef<ReturnType<typeof openSessionChannel> | null>(null)
  useEffect(() => {
    const opened = openSessionChannel(message => {
      if (message.type === 'signed-out') apply(null)
      // Another account (or the first one) in another tab: start over, nothing of the previous one may stay on screen.
      else if (message.userId !== userId.current) page.reload()
    })
    channel.current = opened
    return () => opened.close()
  }, [apply])

  useEffect(() => {
    let cancelled = false
    refreshSession()
      .catch(() => null) // API unreachable: start logged out
      .then(session => {
        if (cancelled) return
        if (session) show(session.user)
        setReady(true)
      })
    return () => { cancelled = true }
  }, [show])

  const signIn = useCallback((session: AuthResponse) => {
    apply(session)
    channel.current?.post({ type: 'signed-in', userId: session.user.id })
  }, [apply])
  const signOut = useCallback(() => {
    apply(null)
    channel.current?.post({ type: 'signed-out' })
  }, [apply])

  const value = useMemo<AuthState>(() => ({
    user,
    login: async (email, password) => signIn(await api.login(email, password)),
    register: async (email, password, name) => signIn(await api.register(email, password, name)),
    logout: () => {
      signOut()
      void api.logout().catch(() => { /* cookie expires on its own; nothing more to do offline */ })
    },
    logoutEverywhere: async () => {
      await api.logoutEverywhere() // on failure the session stays, so the caller can show the error
      signOut()
    },
    deleteAccount: async password => {
      await api.deleteAccount(password)
      signOut()
    },
    updateUser: show,
  }), [user, signIn, signOut, show])

  return (
    <AuthContext.Provider value={value}>
      {ready ? children : <p className="muted container" role="status">Loading…</p>}
    </AuthContext.Provider>
  )
}
