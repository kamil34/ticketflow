import { useCallback, useEffect, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import type { PaymentProvider, Reservation, Ticket } from '../api/types'
import Countdown from '../components/Countdown'
import OfferBanner from '../components/OfferBanner'
import TicketCard from '../components/TicketCard'
import TicketTransfer from '../components/TicketTransfer'
import { formatDate, formatMoney } from '../format'
import { useEventsHub, type WaitlistOffer } from '../realtime/useEventsHub'

const STATUS_LABEL: Record<Reservation['status'], string> = {
  Pending: 'Oczekuje na płatność',
  Confirmed: 'Opłacona',
  Expired: 'Wygasła',
  Cancelled: 'Anulowana',
  Refunded: 'Zwrócona',
}

export default function ReservationsPage() {
  const [reservations, setReservations] = useState<Reservation[] | null>(null)
  const [tickets, setTickets] = useState<Record<string, Ticket[]>>({})
  const [error, setError] = useState<string | null>(null)
  const [offer, setOffer] = useState<WaitlistOffer | null>(null)
  // null until /api/payments/config answers - paying is disabled until we know which flow the server uses.
  const [provider, setProvider] = useState<PaymentProvider | null>(null)
  // Stripe sends the user back here with ?paid=<reservation id>; the webhook confirms the reservation moments later.
  const [searchParams] = useSearchParams()
  const paidId = searchParams.get('paid')

  useEffect(() => {
    // On failure assume the simulated flow; the server corrects us with Payment.CheckoutRequired if that's wrong.
    api.paymentConfig().then(c => setProvider(c.provider)).catch(() => setProvider('Simulated'))
  }, [])

  const load = useCallback(() => {
    api.myReservations().then(setReservations).catch((e: Error) => setError(e.message))
  }, [])

  useEffect(load, [load])

  // Expiry, ticket issuing etc. happen in the background worker - the hub tells us when to refresh.
  const onWaitlistOffer = useCallback((n: WaitlistOffer) => {
    setOffer(n)
    load()
  }, [load])
  useEventsHub({ onReservationChanged: load, onWaitlistOffer })

  // Fetch tickets once per reservation (guard against duplicate requests while one is in flight).
  const requestedTickets = useRef(new Set<string>())
  useEffect(() => {
    reservations?.filter(r => r.ticketsIssued && r.status !== 'Refunded' && !requestedTickets.current.has(r.id)).forEach(r => {
      requestedTickets.current.add(r.id)
      api.tickets(r.id)
        .then(t => setTickets(prev => ({ ...prev, [r.id]: t })))
        .catch((e: Error) => {
          requestedTickets.current.delete(r.id)
          setError(e.message)
        })
    })
  }, [reservations])

  // After a transfer the passed-on ticket comes back marked as transferred, without its QR code.
  const reloadTickets = useCallback((reservationId: string) => {
    api.tickets(reservationId)
      .then(t => setTickets(prev => ({ ...prev, [reservationId]: t })))
      .catch((e: Error) => setError(e.message))
  }, [])

  // Id of the reservation whose pay/cancel request is in flight - a double click must not send a second request.
  const [busyId, setBusyId] = useState<string | null>(null)

  const act = async (action: (id: string) => Promise<Reservation>, id: string) => {
    setError(null)
    setBusyId(id)
    try {
      await action(id)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusyId(null)
    }
    load()
  }

  // Stripe: leave for the hosted checkout page. The button stays disabled until the browser navigates away.
  const startCheckout = async (id: string) => {
    setError(null)
    setBusyId(id)
    try {
      const { checkoutUrl } = await api.checkout(id)
      window.location.assign(checkoutUrl)
    } catch (e) {
      setError((e as Error).message)
      setBusyId(null)
      load()
    }
  }

  const pay = async (id: string) => {
    if (provider === 'Stripe') return startCheckout(id)
    setError(null)
    setBusyId(id)
    try {
      await api.confirm(id)
    } catch (e) {
      if (e instanceof ApiError && e.problem.code === 'Payment.CheckoutRequired') {
        // The config call failed and we guessed wrong: the server takes payments through Stripe.
        setProvider('Stripe')
        return startCheckout(id)
      }
      setError((e as Error).message)
    }
    setBusyId(null)
    load()
  }

  const awaitingPayment = paidId !== null && reservations?.some(r => r.id === paidId && r.status === 'Pending')

  if (!reservations) return <p className="muted">{error ?? 'Ładowanie…'}</p>

  return (
    <section>
      <h1>Moje rezerwacje</h1>
      {offer && <OfferBanner offer={offer} showLink={false} onClose={() => setOffer(null)} />}
      {awaitingPayment && <p className="alert info" role="status">Płatność przyjęta - potwierdzenie rezerwacji pojawi się za chwilę.</p>}
      {error && <p className="alert error">{error}</p>}
      {reservations.length === 0 && <p className="muted">Nie masz jeszcze rezerwacji.</p>}
      <div className="stack">
        {reservations.map(r => (
          <article key={r.id} className={`card reservation${r.fromWaitlist ? ' from-waitlist' : ''}`}>
            <header>
              <div>
                <h2>{r.eventTitle}</h2>
                <p className="muted">{formatDate(r.eventStartsAt)} · miejsca {r.items.map(i => i.seatLabel).join(', ')}</p>
              </div>
              <div className="badges">
                {r.fromWaitlist && <span className="badge waitlist">Oferta z listy oczekujących</span>}
                <span className={`badge status-${r.status.toLowerCase()}`}>{STATUS_LABEL[r.status]}</span>
              </div>
            </header>

            <div className="reservation-body">
              <span className="total">{formatMoney(r.totalPrice)}</span>
              {r.status === 'Pending' && (
                <>
                  <Countdown until={r.expiresAt} onElapsed={load} />
                  <div className="actions">
                    <button className="primary" disabled={busyId === r.id || provider === null} onClick={() => pay(r.id)}>
                      {provider === 'Stripe' ? 'Zapłać kartą' : provider === 'Simulated' ? 'Zapłać (symulacja)' : 'Zapłać'}
                    </button>
                    <button disabled={busyId === r.id} onClick={() => act(api.cancel, r.id)}>Anuluj</button>
                  </div>
                </>
              )}
              {r.status === 'Confirmed' && !r.ticketsIssued && <span className="muted">Generowanie biletów…</span>}
              {r.status === 'Refunded' && <span className="muted">Wydarzenie odwołane - bilety są nieważne, pieniądze wracają na Twoje konto.</span>}
            </div>

            {tickets[r.id] && r.status !== 'Refunded' && (
              <ul className="tickets">
                {tickets[r.id].map(t => (
                  <TicketCard key={t.id} ticket={t} eventTitle={r.eventTitle} eventStartsAt={r.eventStartsAt}>
                    {!t.transferredAt && t.checkedInAt === null && (
                      <TicketTransfer ticketId={t.id} seatLabel={t.seatLabel} onTransferred={() => reloadTickets(r.id)} />
                    )}
                  </TicketCard>
                ))}
              </ul>
            )}
          </article>
        ))}
      </div>
    </section>
  )
}
