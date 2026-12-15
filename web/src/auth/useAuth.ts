import { createContext, useContext } from 'react'
import type { User } from '../api/types'

export interface AuthState {
  user: User | null
  login: (email: string, password: string) => Promise<void>
  register: (email: string, password: string, displayName: string) => Promise<void>
  logout: () => void
  /** Ends every session of the account on the server (this one too), then clears the local session. */
  logoutEverywhere: () => Promise<void>
  /** Deletes the account on the server, then clears the local session. */
  deleteAccount: (currentPassword: string) => Promise<void>
  /** Replaces the shown user, e.g. after the profile was edited. */
  updateUser: (user: User) => void
}

export const AuthContext = createContext<AuthState | null>(null)

export function useAuth(): AuthState {
  const ctx = useContext(AuthContext)
  if (!ctx) throw new Error('useAuth must be used inside <AuthProvider>')
  return ctx
}
