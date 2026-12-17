import { useEffect, useRef, type MouseEvent, type ReactNode } from 'react'
import { Navigate, NavLink, Route, Routes, useLocation } from 'react-router-dom'
import type { UserRole } from './api/types'
import { useAuth } from './auth/useAuth'
import AccountPage from './pages/AccountPage'
import AuditLogPage from './pages/AuditLogPage'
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
import VerifyEmailPage from './pages/VerifyEmailPage'

function RequireAuth({ children }: { children: ReactNode }) {
  const { user } = useAuth()
  const location = useLocation()
  return user ? children : <Navigate to="/login" state={{ from: location.pathname + location.search + location.hash }} replace />
}

/** Hides admin pages from customers. The API enforces the Admin policy anyway - this is only UX. */
function RequireAdmin({ children }: { children: ReactNode }) {
  const { user } = useAuth()
  const location = useLocation()
  if (!user) return <Navigate to="/login" state={{ from: location.pathname + location.search + location.hash }} replace />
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
  const mainRef = useRef<HTMLElement>(null)
  const { pathname } = useLocation()

  // After client-side navigation focus would stay on the clicked link (or fall to <body>): move it to the new
  // page's content, so keyboard and screen reader users start reading there (WCAG 2.4.3). Not on the first load.
  const lastPath = useRef(pathname)
  useEffect(() => {
    if (lastPath.current === pathname) return
    lastPath.current = pathname
    mainRef.current?.focus()
  }, [pathname])

  const skipToMain = (e: MouseEvent<HTMLAnchorElement>) => {
    e.preventDefault() // keep the URL clean; the router does not handle in-page anchors
    mainRef.current?.focus()
  }

  return (
    <>
      <a href="#main" className="skip-link" onClick={skipToMain}>Skip to content</a>
      <header className="topbar">
        <NavLink to="/" className="brand"><span aria-hidden="true">🎟 </span>TicketFlow</NavLink>
        <nav aria-label="Main navigation">
          <NavLink to="/" end>Events</NavLink>
          {user && <NavLink to="/reservations">My reservations</NavLink>}
          {user && <NavLink to="/tickets">My tickets</NavLink>}
          {user?.role === 'Admin' && <NavLink to="/admin/events/new">New event</NavLink>}
          {user?.role === 'Admin' && <NavLink to="/admin/sales">Sales</NavLink>}
          {user?.role === 'Admin' && <NavLink to="/admin/audit">Audit log</NavLink>}
          {user && GATE_ROLES.includes(user.role) && <NavLink to="/gate">Gate</NavLink>}
          {user && <NavLink to="/account">My account</NavLink>}
          {user
            ? <button className="link" onClick={logout}>Sign out ({user.displayName})</button>
            : <NavLink to="/login">Sign in</NavLink>}
        </nav>
      </header>
      <main id="main" className="container" ref={mainRef} tabIndex={-1}>
        <Routes>
          <Route path="/" element={<EventsPage />} />
          <Route path="/events/:eventId" element={<EventPage />} />
          <Route path="/login" element={<LoginPage />} />
          <Route path="/forgot-password" element={<ForgotPasswordPage />} />
          <Route path="/reset-password" element={<ResetPasswordPage />} />
          <Route path="/verify-email" element={<RequireAuth><VerifyEmailPage /></RequireAuth>} />
          <Route path="/reservations" element={<RequireAuth><ReservationsPage /></RequireAuth>} />
          <Route path="/tickets" element={<RequireAuth><MyTicketsPage /></RequireAuth>} />
          <Route path="/account" element={<RequireAuth><AccountPage /></RequireAuth>} />
          <Route path="/admin/events/new" element={<RequireAdmin><CreateEventPage /></RequireAdmin>} />
          <Route path="/admin/sales" element={<RequireAdmin><SalesOverviewPage /></RequireAdmin>} />
          <Route path="/admin/sales/:eventId" element={<RequireAdmin><EventSalesPage /></RequireAdmin>} />
          <Route path="/admin/audit" element={<RequireAdmin><AuditLogPage /></RequireAdmin>} />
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
