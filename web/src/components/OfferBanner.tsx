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
        <span aria-hidden="true">🎉 </span>Seats from the waitlist came free ({offer.seatCount}) - we are holding them for you.
        {showLink && <> <Link to="/reservations">Pay now</Link></>}
      </span>
      <button className="link" aria-label="Close the notice" onClick={onClose}><span aria-hidden="true">✕</span></button>
    </div>
  )
}
