import { formatDiscoveredDay, formatDiscoveredDayShort } from '../../lib/nzDate'
import { buildJobsHref } from '../../lib/urlState'
import type { DailyDiscoveryPoint } from '../../types/api'

type DailyDiscoveryCardProps = {
  points: DailyDiscoveryPoint[]
}

/**
 * Round 26: "New jobs per day" overview card.
 *
 * One row per Pacific/Auckland calendar day, oldest first. The bar counts jobs
 * whose first-seen timestamp falls on that local day (not the advertised posted
 * date), and each row is a real link into the Round 25 `discoveredOn` filter so
 * the number and the list come from the same definition. Today is a partial
 * bucket and is labelled "so far"; its value is never extrapolated.
 */
export function DailyDiscoveryCard({ points }: DailyDiscoveryCardProps) {
  if (points.length === 0) {
    return (
      <section className="panel daily-discovery-panel" aria-labelledby="daily-discovery-heading">
        <div className="panel-header">
          <div>
            <h2 id="daily-discovery-heading">New jobs per day</h2>
            <p>Listings first seen by us (NZ day), not the advertised posted date.</p>
          </div>
        </div>
        <div className="chart-empty">
          Daily discovery is unavailable for this capture; no zero is inferred.
        </div>
      </section>
    )
  }

  const today = points[points.length - 1]
  const max = Math.max(...points.map((point) => point.discovered), 1)
  const todayLabel = formatDiscoveredDayShort(today.date)
  const todayHref = buildJobsHref({ discoveredOn: today.date })

  return (
    <section className="panel daily-discovery-panel" aria-labelledby="daily-discovery-heading">
      <div className="panel-header">
        <div>
          <h2 id="daily-discovery-heading">New jobs per day</h2>
          <p>
            Jobs first seen by us (NZ day), not their advertised posted date. The last 14 Pacific/Auckland calendar
            days, oldest first; today is a partial day to date and is never extrapolated.
          </p>
        </div>
        <p className="daily-discovery-today">
          <a href={todayHref}>
            Today ({todayLabel}): {today.discovered.toLocaleString('en-NZ')} new
          </a>
        </p>
      </div>

      <ol
        className="ranked-bars daily-discovery-bars"
        aria-label="New jobs discovered per Pacific/Auckland calendar day"
      >
        {points.map((point) => {
          const label = formatDiscoveredDayShort(point.date)
          const count = point.discovered.toLocaleString('en-NZ')
          return (
            <li key={point.date}>
              <a
                className="ranked-bar"
                href={buildJobsHref({ discoveredOn: point.date })}
                aria-label={`${formatDiscoveredDay(point.date)}: ${count} new job${
                  point.discovered === 1 ? '' : 's'
                } discovered${point.isPartial ? ' so far today' : ''}. View jobs discovered on this day.`}
                title={`${count} first seen, ${point.posted.toLocaleString('en-NZ')} posted on this NZ day`}
              >
                <span className="ranked-bar-label">
                  {label}
                  {point.isPartial ? ' · today' : ''}
                </span>
                <span className="ranked-bar-track" aria-hidden="true">
                  <span className="ranked-bar-fill" style={{ width: `${(point.discovered / max) * 100}%` }} />
                </span>
                <span className="ranked-bar-value">
                  <strong>{count}</strong>
                  <small>{point.isPartial ? 'so far' : 'new'}</small>
                </span>
              </a>
            </li>
          )
        })}
      </ol>

      <p className="muted chart-caption">
        First seen by us (NZ day) from the jobs table. Click a day to open the matching Discovered on (NZ) filter. The
        advertised posted date is a separate basis and is not substituted for discovery.
      </p>

      <details className="chart-table">
        <summary>View daily discovery as a table</summary>
        <table>
          <caption>Last 14 Pacific/Auckland calendar days; today is a partial day to date.</caption>
          <thead>
            <tr>
              <th scope="col">NZ day</th>
              <th scope="col">First seen (new jobs)</th>
              <th scope="col">Posted on that day</th>
              <th scope="col">Day status</th>
            </tr>
          </thead>
          <tbody>
            {points.map((point) => (
              <tr key={point.date}>
                <th scope="row">{point.date}</th>
                <td>{point.discovered}</td>
                <td>{point.posted}</td>
                <td>{point.isPartial ? 'Partial (to date)' : 'Complete'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </details>
    </section>
  )
}
