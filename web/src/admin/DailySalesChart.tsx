import type { DailySales } from '../api/types'
import { formatDay, formatMoney, formatShortDay } from '../format'
import { axisTicks, chartDays, dailySalesSummary, seatsLabel } from './sales'

/** Up to this many columns every day gets an axis label; beyond it only the first and the last day. */
const MAX_DAY_LABELS = 7
/** Beyond this many columns the gap between bars narrows to 1px, so thin bars keep most of their width. */
const DENSE_COLUMNS = 45

/** Bars near the chart edges open their tooltip inwards, so it never sticks out of the card. */
function tipSide(index: number, count: number) {
  const position = count > 1 ? index / (count - 1) : 0.5
  return position < 1 / 3 ? ' tip-start' : position > 2 / 3 ? ' tip-end' : ''
}

/**
 * Column chart of the seats paid per day (`days` must not be empty). Assistive tech gets the chart as one image
 * named by a summary; every exact number is in the table under it, which is also the way in for keyboard and touch.
 */
export default function DailySalesChart({ days }: { days: DailySales[] }) {
  const columns = chartDays(days)
  const ticks = axisTicks(Math.max(...days.map(d => d.seats)))
  const at = (value: number) => `${(value / ticks[ticks.length - 1]) * 100}%`
  const labelled = columns.length <= MAX_DAY_LABELS ? columns : [columns[0], columns[columns.length - 1]]
  const totalSeats = days.reduce((sum, d) => sum + d.seats, 0)
  const totalRevenue = days.reduce((sum, d) => sum + d.revenue, 0)

  return (
    <>
      <div className={`day-chart${columns.length > DENSE_COLUMNS ? ' dense' : ''}`} role="img" aria-label={dailySalesSummary(days)}>
        <div className="day-chart-y">
          {ticks.map(t => <span key={t} style={{ bottom: at(t) }}>{t}</span>)}
        </div>
        <div className="day-chart-plot">
          {ticks.slice(1).map(t => <span key={t} className="day-chart-grid" style={{ bottom: at(t) }} />)}
          {columns.map(({ date, sales }, i) => (
            <div key={date} className={`day-chart-col${tipSide(i, columns.length)}`}>
              {sales && (
                <span className="chart-bar" style={{ height: at(sales.seats) }}>
                  <span className="day-chart-tip">
                    <strong>{seatsLabel(sales.seats)}</strong>
                    <span>{formatMoney(sales.revenue)}</span>
                    <span className="muted">{formatDay(date)}</span>
                  </span>
                </span>
              )}
            </div>
          ))}
        </div>
        <div className={`day-chart-x${labelled.length < columns.length ? ' ends' : ''}`}>
          {labelled.map(({ date }) => <span key={date}>{formatShortDay(date)}</span>)}
        </div>
      </div>

      <details className="chart-table">
        <summary>Pokaż dane w tabeli</summary>
        <table>
          <caption className="sr-only">Sprzedaż dzienna</caption>
          <thead>
            <tr><th scope="col">Dzień</th><th scope="col">Miejsca</th><th scope="col">Przychód</th></tr>
          </thead>
          <tbody>
            {days.map(d => (
              <tr key={d.date}><th scope="row">{formatDay(d.date)}</th><td>{d.seats}</td><td>{formatMoney(d.revenue)}</td></tr>
            ))}
          </tbody>
          <tfoot>
            <tr><th scope="row">Razem</th><td>{totalSeats}</td><td>{formatMoney(totalRevenue)}</td></tr>
          </tfoot>
        </table>
      </details>
    </>
  )
}
