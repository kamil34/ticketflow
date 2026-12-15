import { HubConnectionBuilder, HttpTransportType, LogLevel, type HubConnection } from '@microsoft/signalr'
import { useEffect, useRef } from 'react'
import { getFreshAccessToken } from '../api/client'
import type { SeatStatus } from '../api/types'
import { useAuth } from '../auth/useAuth'

export interface SeatsChanged {
  eventId: string
  seatIds: string[]
  status: SeatStatus
}

export interface ReservationChanged {
  reservationId: string
  status: string
  ticketCount?: number | null
}

export interface WaitlistOffer {
  eventId: string
  reservationId: string
  seatCount: number
  expiresAt: string
}

export interface EventCancelled {
  eventId: string
  reason: string
}

interface Handlers {
  eventId?: string
  /** Called after (re)subscribing - the moment to (re)load a snapshot so no update is missed. */
  onSubscribed?: () => void
  onSeatsChanged?: (n: SeatsChanged) => void
  onReservationChanged?: (n: ReservationChanged) => void
  /** Seats released by someone else are now held for the current user (waitlist). */
  onWaitlistOffer?: (n: WaitlistOffer) => void
  /** The organiser called off the watched event. */
  onEventCancelled?: (n: EventCancelled) => void
}

/**
 * Opens a SignalR connection (WebSockets only - lets us skip negotiation, so no sticky sessions
 * are needed when the API runs as several replicas behind a load balancer).
 */
export function useEventsHub({ eventId, onSubscribed, onSeatsChanged, onReservationChanged, onWaitlistOffer, onEventCancelled }: Handlers) {
  const userId = useAuth().user?.id
  const handlers = useRef({ onSubscribed, onSeatsChanged, onReservationChanged, onWaitlistOffer, onEventCancelled })
  useEffect(() => {
    handlers.current = { onSubscribed, onSeatsChanged, onReservationChanged, onWaitlistOffer, onEventCancelled }
  })

  useEffect(() => {
    const connection: HubConnection = new HubConnectionBuilder()
      .withUrl('/hubs/events', {
        skipNegotiation: true,
        transport: HttpTransportType.WebSockets,
        // In-memory token, refreshed first if it is about to expire (reconnects can happen hours later).
        accessTokenFactory: async () => (await getFreshAccessToken()) ?? '',
      })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build()

    connection.on('SeatsChanged', (n: SeatsChanged) => handlers.current.onSeatsChanged?.(n))
    connection.on('ReservationChanged', (n: ReservationChanged) => handlers.current.onReservationChanged?.(n))
    connection.on('WaitlistOfferReceived', (n: WaitlistOffer) => handlers.current.onWaitlistOffer?.(n))
    connection.on('EventCancelled', (n: EventCancelled) => handlers.current.onEventCancelled?.(n))

    // Subscribe first, then load the snapshot: updates that happen in between are applied on top of
    // the snapshot instead of being lost. After a reconnect we missed updates, so we reload as well.
    const join = async () => {
      if (eventId) await connection.invoke('JoinEvent', eventId)
      handlers.current.onSubscribed?.()
    }
    connection.onreconnected(() => void join())

    let disposed = false
    connection.start()
      .then(() => (disposed ? undefined : join()))
      .catch(err => console.warn('SignalR connection failed', err))

    return () => {
      disposed = true
      void connection.stop()
    }
    // The connection belongs to whoever opened it: after signing in or out it must not deliver the previous user's messages.
  }, [eventId, userId])
}
