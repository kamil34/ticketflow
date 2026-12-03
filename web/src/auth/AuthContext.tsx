import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, refreshSession, setSessionRefreshedHandler, setUnauthorizedHandler, tokenStore } from '../api/client'
import type { AuthResponse, User } from '../api/types'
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

  const apply = useCallback((response: AuthResponse | null) => {
    tokenStore.set(response?.accessToken ?? null)
    setUser(response?.user ?? null)
  }, [])

  useEffect(() => {
    setSessionRefreshedHandler(session => setUser(session.user))
    setUnauthorizedHandler(() => {
      apply(null)
      navigate('/login', { replace: true, state: { from: window.location.pathname } })
    })
    return () => {
      setSessionRefreshedHandler(null)
      setUnauthorizedHandler(null)
    }
  }, [apply, navigate])

  useEffect(() => {
    let cancelled = false
    refreshSession()
      .catch(() => null) // API unreachable: start logged out
      .then(session => {
        if (cancelled) return
        if (session) setUser(session.user)
        setReady(true)
      })
    return () => { cancelled = true }
  }, [])

  const value = useMemo<AuthState>(() => ({
    user,
    login: async (email, password) => apply(await api.login(email, password)),
    register: async (email, password, name) => apply(await api.register(email, password, name)),
    logout: () => {
      apply(null)
      void api.logout().catch(() => { /* cookie expires on its own; nothing more to do offline */ })
    },
    logoutEverywhere: async () => {
      await api.logoutEverywhere() // on failure the session stays, so the caller can show the error
      apply(null)
    },
    updateUser: setUser,
  }), [user, apply])

  return (
    <AuthContext.Provider value={value}>
      {ready ? children : <p className="muted container" role="status">Ładowanie…</p>}
    </AuthContext.Provider>
  )
}
