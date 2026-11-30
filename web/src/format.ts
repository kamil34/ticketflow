const money = new Intl.NumberFormat('pl-PL', { style: 'currency', currency: 'PLN' })
const date = new Intl.DateTimeFormat('pl-PL', { dateStyle: 'medium', timeStyle: 'short' })

export const formatMoney = (value: number) => money.format(value)
export const formatDate = (iso: string) => date.format(new Date(iso))

const time = new Intl.DateTimeFormat('pl-PL', { timeStyle: 'medium' })
export const formatTime = (iso: string) => time.format(new Date(iso))

// Calendar days ("YYYY-MM-DD") carry no time zone: format them in UTC so they are never shifted to the day before.
const day = new Intl.DateTimeFormat('pl-PL', { dateStyle: 'medium', timeZone: 'UTC' })
const shortDay = new Intl.DateTimeFormat('pl-PL', { day: 'numeric', month: 'short', timeZone: 'UTC' })
export const formatDay = (isoDay: string) => day.format(new Date(`${isoDay}T00:00:00Z`))
export const formatShortDay = (isoDay: string) => shortDay.format(new Date(`${isoDay}T00:00:00Z`))

const percent = new Intl.NumberFormat('pl-PL', { style: 'percent', maximumFractionDigits: 0 })
/** Share of `part` in `whole`, rounded down (199 of 200 is "99%", not a misleading "100%"). Null when `whole` is 0. */
export const formatShare = (part: number, whole: number) =>
  whole > 0 ? percent.format(Math.floor((part * 100) / whole) / 100) : null

const plural = new Intl.PluralRules('pl-PL')
/** Polish noun form for a whole number - `forms` for 1, for 2-4 (also 22-24…) and for the rest: ['miejsce', 'miejsca', 'miejsc']. */
export function pluralize(count: number, [one, few, many]: readonly [string, string, string]) {
  const form = plural.select(count)
  return form === 'one' ? one : form === 'few' ? few : many
}
