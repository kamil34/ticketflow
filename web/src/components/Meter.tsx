/** Thin fill bar for a ratio. Purely visual - always show the numbers it stands for as text next to it. */
export default function Meter({ value, max }: { value: number; max: number }) {
  const percent = max > 0 ? Math.min(100, (value / max) * 100) : 0
  return (
    <span className="meter" aria-hidden>
      {percent > 0 && <span className="meter-fill" style={{ width: `${percent}%` }} />}
    </span>
  )
}
