import { render } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import type { ReactNode } from 'react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { vi } from 'vitest'
import type { User } from '../api/types'
import { AuthContext, type AuthState } from '../auth/useAuth'
import LocationProbe from './LocationProbe'

export const customer: User = { id: 'u1', email: 'demo@ticketflow.local', displayName: 'Demo', role: 'Customer', emailVerified: true }
export const admin: User = { id: 'u2', email: 'admin@ticketflow.local', displayName: 'Admin', role: 'Admin', emailVerified: true }

interface Options {
  /** Initial URL. */
  route?: string
  /** Route pattern the UI is mounted at (so `useParams` works). Defaults to `route`. */
  path?: string
  authUser?: User | null
}

/**
 * Renders `ui` inside a MemoryRouter and a fake AuthContext (no localStorage, no real login).
 * Any other URL renders an empty page, and `screen.getByTestId('location')` exposes the current path
 * so tests can assert on navigation.
 */
export function renderWithProviders(ui: ReactNode, { route = '/', path, authUser = null }: Options = {}) {
  const auth: AuthState = {
    user: authUser,
    login: vi.fn(),
    register: vi.fn(),
    logout: vi.fn(),
    logoutEverywhere: vi.fn(),
    deleteAccount: vi.fn(),
    updateUser: vi.fn(),
  }
  return {
    auth,
    user: userEvent.setup(),
    ...render(
      <AuthContext.Provider value={auth}>
        <MemoryRouter initialEntries={[route]}>
          <Routes>
            <Route path={path ?? route} element={ui} />
            <Route path="*" element={null} />
          </Routes>
          <LocationProbe />
        </MemoryRouter>
      </AuthContext.Provider>,
    ),
  }
}
