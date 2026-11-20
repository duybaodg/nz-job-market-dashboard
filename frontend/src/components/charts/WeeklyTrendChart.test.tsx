// @vitest-environment jsdom
import '@testing-library/jest-dom/vitest'
import { cleanup, render, screen } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { WeeklyTrendChart } from './WeeklyTrendChart'
import type { WeeklyNewListingPoint } from '../../types/api'

// Recharts measures its container, which jsdom does not implement. Render its
// children so the chart frame and legend markup are still exercised.
vi.mock('recharts', () => {
  const Wrapper = ({ children }: { children?: ReactNode }) => <div>{children}</div>
  return {
    ResponsiveContainer: Wrapper,
    BarChart: Wrapper,
    CartesianGrid: () => null,
    XAxis: () => null,
    YAxis: () => null,
    Tooltip: () => null,
    Bar: Wrapper,
    Cell: () => null,
  }
})

const points: WeeklyNewListingPoint[] = [
  {
    weekStartLocal: '2026-10-12',
    weekEndLocalExclusive: '2026-10-19',
    count: 208,
    isPartial: true,
    coverageStartDate: '2026-10-15',
    note: 'Collection and week both in progress',
  },
]

describe('WeeklyTrendChart Round 28 hidden detail elements', () => {
  afterEach(cleanup)

  it('keeps the chart and legend visible', () => {
    render(<WeeklyTrendChart points={points} />)

    expect(
      screen.getByRole('img', { name: /Weekly new tracked listings from retained daily snapshots/ }),
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        (_content, element) =>
          element?.classList.contains('chart-legend') === true &&
          element.textContent?.includes('Incomplete week (collection or comparison still in progress)') === true,
      ),
    ).toBeInTheDocument()
  })

  it('does not render the weekly table alternative', () => {
    render(<WeeklyTrendChart points={points} />)

    expect(screen.queryByText('View weekly new listings as a table')).not.toBeInTheDocument()
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    expect(screen.queryByText('Collection and week both in progress')).not.toBeInTheDocument()
  })

  it('keeps the empty state when no retained weeks exist', () => {
    render(<WeeklyTrendChart points={[]} />)

    expect(screen.getByText(/No retained history yet/)).toBeInTheDocument()
    expect(screen.queryByRole('img')).not.toBeInTheDocument()
  })
})
