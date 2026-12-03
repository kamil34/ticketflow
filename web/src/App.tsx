import type { ReactNode } from 'react'
import { Navigate, NavLink, Route, Routes, useLocation } from 'react-router-dom'
import type { UserRole } from './api/types'
import { useAuth } from './auth/useAuth'
import AccountPage from './pages/AccountPage'
import CreateEventPage from './pages/CreateEventPage'
import EventPage from './pages/EventPage'
import EventSalesPage from './pages/EventSalesPage'
import EventsPage from './pages/EventsPage'
import ForgotPasswordPage from './pages/ForgotPasswordPage'
import GatePage from './pages/GatePage'
import LoginPage from './pages/LoginPage'
import MyTicketsPage from './pages/MyTicketsPage'
import ReservationsPage from './pages/ReservationsPage'
import ResetPasswordPage from './pages/ResetPasswordPage'
import SalesOverviewPage from './pages/SalesOverviewPage'

function RequireAuth({ children }: { children: ReactNode }) {
  const { user } = useAuth()
  const location = useLocation()
  return user ? children : <Navigate to="/login" state={{ from: location.pathname }} replace />
}

/** Hides admin pages from customers. The API enforces the Admin policy anyway - this is only UX. */
function RequireAdmin({ children }: { children: ReactNode }) {
  const { user } = useAuth()
  const location = useLocation()
  if (!user) return <Navigate to="/login" state={{ from: location.pathname }} replace />
  return user.role === 'Admin' ? children : <Navigate to="/" replace />
}

/** UX only - the API enforces the same rule with an authorization policy. */
function RequireRole({ roles, children }: { roles: UserRole[]; children: ReactNode }) {
  const { user } = useAuth()
  return user && roles.includes(user.role) ? children : <Navigate to="/" replace />
}

const GATE_ROLES: UserRole[] = ['Staff', 'Admin']

export default function App() {
  const { user, logout } = useAuth()

  return (
    <>
      <header className="topbar">
        <NavLink to="/" className="brand">🎟 TicketFlow</NavLink>
        <nav>
          <NavLink to="/" end>Wydarzenia</NavLink>
          {user && <NavLink to="/reservations">Moje rezerwacje</NavLink>}
          {user && <NavLink to="/tickets">Moje bilety</NavLink>}
          {user?.role === 'Admin' && <NavLink to="/admin/events/new">Nowe wydarzenie</NavLink>}
          {user?.role === 'Admin' && <NavLink to="/admin/sales">Sprzedaż</NavLink>}
          {user && GATE_ROLES.includes(user.role) && <NavLink to="/gate">Bramka</NavLink>}
          {user && <NavLink to="/account">Moje konto</NavLink>}
          {user
            ? <button className="link" onClick={logout}>Wyloguj ({user.displayName})</button>
            : <NavLink to="/login">Zaloguj</NavLink>}
        </nav>
      </header>
      <main className="container">
        <Routes>
          <Route path="/" element={<EventsPage />} />
          <Route path="/events/:eventId" element={<EventPage />} />
          <Route path="/login" element={<LoginPage />} />
          <Route path="/forgot-password" element={<ForgotPasswordPage />} />
          <Route path="/reset-password" element={<ResetPasswordPage />} />
          <Route path="/reservations" element={<RequireAuth><ReservationsPage /></RequireAuth>} />
          <Route path="/tickets" element={<RequireAuth><MyTicketsPage /></RequireAuth>} />
          <Route path="/account" element={<RequireAuth><AccountPage /></RequireAuth>} />
          <Route path="/admin/events/new" element={<RequireAdmin><CreateEventPage /></RequireAdmin>} />
          <Route path="/admin/sales" element={<RequireAdmin><SalesOverviewPage /></RequireAdmin>} />
          <Route path="/admin/sales/:eventId" element={<RequireAdmin><EventSalesPage /></RequireAdmin>} />
          <Route
            path="/gate"
            element={<RequireAuth><RequireRole roles={GATE_ROLES}><GatePage /></RequireRole></RequireAuth>}
          />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </main>
    </>
  )
}
