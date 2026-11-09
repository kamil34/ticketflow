import type { ReactNode } from 'react'
import { Navigate, NavLink, Route, Routes, useLocation } from 'react-router-dom'
import { useAuth } from './auth/useAuth'
import EventPage from './pages/EventPage'
import EventsPage from './pages/EventsPage'
import LoginPage from './pages/LoginPage'
import ReservationsPage from './pages/ReservationsPage'

function RequireAuth({ children }: { children: ReactNode }) {
  const { user } = useAuth()
  const location = useLocation()
  return user ? children : <Navigate to="/login" state={{ from: location.pathname }} replace />
}

export default function App() {
  const { user, logout } = useAuth()

  return (
    <>
      <header className="topbar">
        <NavLink to="/" className="brand">🎟 TicketFlow</NavLink>
        <nav>
          <NavLink to="/" end>Wydarzenia</NavLink>
          {user && <NavLink to="/reservations">Moje rezerwacje</NavLink>}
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
          <Route path="/reservations" element={<RequireAuth><ReservationsPage /></RequireAuth>} />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </main>
    </>
  )
}
