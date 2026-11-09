import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, setUnauthorizedHandler, tokenStore } from '../api/client'
import type { AuthResponse, User } from '../api/types'
import { AuthContext, type AuthState } from './useAuth'

const USER_KEY = 'ticketflow.user'

function loadUser(): User | null {
  try {
    const raw = localStorage.getItem(USER_KEY)
    // An expired token means "logged out" - do not show a stale session in the UI.
    return raw && tokenStore.isValid() ? (JSON.parse(raw) as User) : null
  } catch {
    return null
  }
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const navigate = useNavigate()
  const [user, setUser] = useState<User | null>(loadUser)
  const [token, setToken] = useState<string | null>(() => (tokenStore.isValid() ? tokenStore.get() : null))

  const apply = useCallback((response: AuthResponse | null) => {
    tokenStore.set(response?.accessToken ?? null)
    try {
      if (response) localStorage.setItem(USER_KEY, JSON.stringify(response.user))
      else localStorage.removeItem(USER_KEY)
    } catch { /* storage unavailable */ }
    setToken(response?.accessToken ?? null)
    setUser(response?.user ?? null)
  }, [])

  useEffect(() => {
    setUnauthorizedHandler(() => {
      apply(null)
      navigate('/login', { replace: true, state: { from: window.location.pathname } })
    })
    return () => setUnauthorizedHandler(null)
  }, [apply, navigate])

  const value = useMemo<AuthState>(() => ({
    user,
    token,
    login: async (email, password) => apply(await api.login(email, password)),
    register: async (email, password, name) => apply(await api.register(email, password, name)),
    logout: () => apply(null),
  }), [user, token, apply])

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}
