// @vitest-environment jsdom
import '@testing-library/jest-dom/vitest'
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { DailyDiscoveryCard } from './DailyDiscoveryCard'
import { overviewFixture } from '../../types/contract.fixtures'

describe('DailyDiscoveryCard', () => {
  afterEach(cleanup)

  it('renders all 14 NZ days and links today to the discovered-on filter', () => {
    render(<DailyDiscoveryCard points={overviewFixture.dailyDiscovery} />)

    expect(screen.getByRole('heading', { name: 'New jobs per day' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /Today \(17 Oct\): 12 new/ })).toHaveAttribute(
      'href',
      '/jobs?discoveredOn=2026-10-17',
    )

    const dayLinks = screen.getAllByRole('link', { name: /View jobs discovered on this day/ })
    expect(dayLinks).toHaveLength(14)
    expect(dayLinks[0]).toHaveAttribute('href', '/jobs?discoveredOn=2026-10-04')
    expect(dayLinks[13]).toHaveAttribute('href', '/jobs?discoveredOn=2026-10-17')
    expect(dayLinks[13]).toHaveTextContent('17 Oct · today')
    expect(dayLinks[13]).toHaveTextContent('so far')
  })

  it('shows a zero-discovery day honestly and keeps its click-through', () => {
    render(<DailyDiscoveryCard points={overviewFixture.dailyDiscovery} />)

    const zeroDay = screen.getByRole('link', { name: /5 Oct 2026: 0 new jobs discovered/ })
    expect(zeroDay).toHaveAttribute('href', '/jobs?discoveredOn=2026-10-05')
    expect(zeroDay).toHaveTextContent('0')
  })

  it('exposes the posted-date series and the partial-day status in the table alternative', () => {
    render(<DailyDiscoveryCard points={overviewFixture.dailyDiscovery} />)

    expect(screen.getByText('View daily discovery as a table')).toBeInTheDocument()
    const table = screen.getByRole('table')
    expect(table).toHaveTextContent('2026-10-05')
    expect(table).toHaveTextContent('Partial (to date)')
    expect(table).toHaveTextContent('2026-10-17')
  })
})
