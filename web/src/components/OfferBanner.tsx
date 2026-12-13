import { Link } from 'react-router-dom'
import type { WaitlistOffer } from '../realtime/useEventsHub'

/** Live notification: seats from the waitlist are now held for the user. */
export default function OfferBanner({ offer, onClose, showLink = true }: {
  offer: WaitlistOffer
  onClose: () => void
  showLink?: boolean
}) {
  return (
    <div className="offer-banner" role="status">
      <span>
        <span aria-hidden="true">🎉 </span>Zwolniły się miejsca z listy oczekujących ({offer.seatCount}) - trzymamy je dla Ciebie.
        {showLink && <> <Link to="/reservations">Zapłać teraz</Link></>}
      </span>
      <button className="link" aria-label="Zamknij powiadomienie" onClick={onClose}><span aria-hidden="true">✕</span></button>
    </div>
  )
}
