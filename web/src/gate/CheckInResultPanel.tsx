import { formatTime } from '../format'
import type { CheckInOutcome } from './checkInOutcome'

/**
 * Full-width green / red verdict. Colour is never the only signal: icon + large text too,
 * because gates are noisy (no sound) and staff glance at it from arm's length.
 */
export default function CheckInResultPanel({ outcome }: { outcome: CheckInOutcome }) {
  if (outcome.kind === 'admitted') {
    const { result } = outcome
    return (
      <div className="gate-result ok" role="status" aria-live="assertive">
        <span className="gate-result-icon" aria-hidden>✓</span>
        <div>
          <strong className="gate-result-title">Wejście OK</strong>
          <p className="gate-result-seat">Miejsce {result.seatLabel}</p>
          <p>{result.holderName} · {result.eventTitle}</p>
          <p className="small">Bilet {result.code} · {formatTime(result.checkedInAt)}</p>
        </div>
      </div>
    )
  }

  return (
    <div className="gate-result fail" role="alert">
      <span className="gate-result-icon" aria-hidden>✕</span>
      <div>
        <strong className="gate-result-title">{outcome.title}</strong>
        {outcome.detail && <p>{outcome.detail}</p>}
      </div>
    </div>
  )
}
