import { useEffect, useState } from 'react'

/** Shows the remaining hold time. The server is the source of truth; this is only a hint for the user. */
export default function Countdown({ until, onElapsed }: { until: string; onElapsed?: () => void }) {
  const deadline = new Date(until).getTime()
  const [now, setNow] = useState(() => Date.now())

  useEffect(() => {
    const id = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(id)
  }, [])

  const remaining = Math.max(0, Math.floor((deadline - now) / 1000))

  useEffect(() => {
    if (remaining === 0) onElapsed?.()
  }, [remaining, onElapsed])

  const mm = String(Math.floor(remaining / 60)).padStart(2, '0')
  const ss = String(remaining % 60).padStart(2, '0')
  return <span className={remaining < 60 ? 'countdown urgent' : 'countdown'}>⏱ {mm}:{ss}</span>
}
