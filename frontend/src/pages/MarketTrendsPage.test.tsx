// @vitest-environment jsdom
import '@testing-library/jest-dom/vitest'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { MarketTrendsPage } from './MarketTrendsPage'
import { navigate } from '../hooks/useAppLocation'
import { dataRoleExplorerFixture, historyFixture, jobFixture, overviewFixture, skillDemandFixture } from '../types/contract.fixtures'
import type { History } from '../types/api'

const { getDataRolesMock, getHistoryMock, getJobsMock, getOverviewMock, getSkillDemandMock } = vi.hoisted(() => ({
  getDataRolesMock: vi.fn(),
  getHistoryMock: vi.fn(),
  getJobsMock: vi.fn(),
  getOverviewMock: vi.fn(),
  getSkillDemandMock: vi.fn(),
}))

const { location } = vi.hoisted(() => ({ location: { pathname: '/trends', search: '?period=15' } }))

vi.mock('../services/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../services/api')>()
  return {
    ...actual,
    getDataRoles: getDataRolesMock,
    getHistory: getHistoryMock,
    getJobs: getJobsMock,
    getOverview: getOverviewMock,
    getSkillDemand: getSkillDemandMock,
  }
})

vi.mock('../hooks/useAppLocation', () => ({
  useAppLocation: () => location,
  navigate: vi.fn(),
}))

// Recharts needs layout measurements that jsdom does not provide.
vi.mock('../components/charts/WeeklyTrendChart', () => ({ WeeklyTrendChart: () => null }))
vi.mock('../components/charts/ActiveTrendChart', () => ({ ActiveTrendChart: () => null }))
vi.mock('../components/charts/SalaryDistributionChart', () => ({ SalaryDistributionChart: () => null }))

function renderPage() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } })
  return render(
    <QueryClientProvider client={queryClient}>
      <MarketTrendsPage />
    </QueryClientProvider>,
  )
}

describe('MarketTrendsPage reporting period', () => {
  beforeEach(() => {
    location.pathname = '/trends'
    location.search = '?period=15'
    getDataRolesMock.mockReset().mockResolvedValue(dataRoleExplorerFixture)
    getHistoryMock.mockReset().mockResolvedValue(null)
    getJobsMock.mockReset().mockResolvedValue([])
    getOverviewMock.mockReset().mockResolvedValue(null)
    getSkillDemandMock.mockReset().mockResolvedValue(skillDemandFixture)
  })

  afterEach(cleanup)

  it('never presents a measured zero while the initial requests are pending', async () => {
    location.search = '?period=7'
    const pending = new Promise<never>(() => {})
    getJobsMock.mockReturnValue(pending)
    getOverviewMock.mockReturnValue(pending)
    getHistoryMock.mockReturnValue(pending)

    renderPage()

    expect((await screen.findAllByText('Loading…')).length).toBeGreaterThan(0)
    expect(screen.queryByText('0')).not.toBeInTheDocument()
    expect(screen.getAllByRole('status').some((status) => /Loading current market metrics/.test(status.textContent ?? ''))).toBe(true)
  })

  it('shows a load failure instead of zero when the current metrics request fails', async () => {
    location.search = '?period=7'
    getJobsMock.mockRejectedValue(new Error('jobs unavailable'))
    getOverviewMock.mockRejectedValue(new Error('overview unavailable'))
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect(await screen.findByText(/not zero demand/i)).toBeInTheDocument()
    expect(screen.getAllByText('Unavailable').length).toBeGreaterThan(0)
    expect(screen.queryByText('0')).not.toBeInTheDocument()
  })

  it('does not let a late response for an old filter overwrite the current cohort', async () => {
    location.search = '?period=7&region=Auckland'
    let resolveOld: (value: History) => void = () => {}
    const oldRequest = new Promise<History>((resolve) => {
      resolveOld = resolve
    })
    const wellingtonHistory = {
      ...historyFixture,
      latestActiveCount: 222,
      latestSnapshotDate: '2026-10-17',
      scopeNote: 'Wellington-scoped retained history.',
      filter: { ...historyFixture.filter, region: 'Wellington', hasFilters: true },
    }
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockImplementation((_days: number, filters: { region?: string }) =>
      filters?.region === 'Auckland' ? oldRequest : Promise.resolve(wellingtonHistory),
    )

    const { rerender } = renderPage()
    location.search = '?period=7&region=Wellington'
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } })
    rerender(
      <QueryClientProvider client={queryClient}>
        <MarketTrendsPage />
      </QueryClientProvider>,
    )

    expect((await screen.findAllByText(/Wellington-scoped retained history/)).length).toBeGreaterThan(0)

    await act(async () => {
      resolveOld({
        ...historyFixture,
        latestActiveCount: 111,
        latestSnapshotDate: '2026-10-17',
        scopeNote: 'Auckland-scoped retained history.',
      })
    })

    await waitFor(() =>
      expect(screen.getAllByText(/Wellington-scoped retained history/).length).toBeGreaterThan(0),
    )
    expect(screen.queryAllByText(/Auckland-scoped retained history/)).toHaveLength(0)
  })

  it('clears cohort filters while keeping the selected reporting period', async () => {
    location.search = '?period=15&region=Auckland&roleFamily=Data+%26+Analytics'
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    fireEvent.click(await screen.findByRole('button', { name: 'Clear all' }))
    expect(vi.mocked(navigate)).toHaveBeenCalledWith('/trends?period=15')
  })

  it('hides the global unique-vacancy headline when filters are active', async () => {
    location.search = '?period=7&region=Auckland'
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect((await screen.findAllByText(/Active tracked listings/)).length).toBeGreaterThan(0)
    expect(screen.queryByText('Unique vacancies (all active listings, as of now)')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Remove filter Region: Auckland/ })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Clear all' })).toBeInTheDocument()
  })

  it('shows the labelled global unique-vacancy headline without filters', async () => {
    location.search = '?period=7'
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect(await screen.findByText('Unique vacancies (all active listings, as of now)')).toBeInTheDocument()
  })

  it('renders the 1-day discovery card and links a day to the discovered-on filter', async () => {
    location.search = '?period=7'
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect(await screen.findByRole('heading', { name: 'New jobs per day' })).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /Today \(17 Oct\): 12 new/ })).toHaveAttribute(
      'href',
      '/jobs?discoveredOn=2026-10-17',
    )
    expect(screen.getAllByRole('link', { name: /View jobs discovered on this day/ })).toHaveLength(14)
  })

  it('requests filtered history and withholds a comparison snapshots cannot support', async () => {
    location.search = '?period=7&skill=Python'
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue({
      ...historyFixture,
      filter: {
        ...historyFixture.filter,
        skill: 'Python',
        hasFilters: true,
        historyFilterSupported: false,
        note: 'Historical snapshots do not retain skill tags, so a skill-filtered historical comparison is unavailable. Charts show all tracked listings.',
      },
      newListings: {
        ...historyFixture.newListings,
        currentPeriodCovered: false,
        change: {
          ...historyFixture.newListings.change,
          comparisonAvailable: false,
          percentChange: null,
          note: 'Comparison unavailable.',
        },
        note: 'Comparison unavailable: historical snapshots do not retain skill tags, so this cohort cannot be reconstructed. No substitute percentage is shown.',
      },
    })

    renderPage()

    await waitFor(() => expect(getHistoryMock).toHaveBeenCalledWith(7, expect.objectContaining({ skill: 'Python' })))
    expect((await screen.findAllByText(/do not retain skill tags/i)).length).toBeGreaterThan(0)
  })

  it('fetches retained history for the selected reporting period', async () => {
    const { rerender } = renderPage()

    await waitFor(() => expect(getHistoryMock).toHaveBeenCalledWith(15, expect.objectContaining({})))

    location.search = '?period=7'
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } })
    rerender(
      <QueryClientProvider client={queryClient}>
        <MarketTrendsPage />
      </QueryClientProvider>,
    )

    await waitFor(() => expect(getHistoryMock).toHaveBeenCalledWith(7, expect.objectContaining({})))
  })

  it('renders the versioned Data & Analytics explorer with counts, salary suppression and matching-jobs navigation', async () => {
    location.search = '?period=7&exploreRole=data-engineer&exploreRegion=Auckland'
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect(await screen.findByText('Data & Analytics role explorer')).toBeInTheDocument()
    expect((await screen.findAllByText('data-subrole-v1')).length).toBeGreaterThan(0)
    expect(await screen.findByText('Listings by sub-role')).toBeInTheDocument()
    expect((await screen.findAllByText('Suppressed (<5 samples)')).length).toBeGreaterThan(0)
    expect(screen.getAllByText('Uncertain / multiple or unspecified').length).toBeGreaterThan(0)
    expect(screen.getByRole('link', { name: /View matching advertisements/i })).toHaveAttribute(
      'href',
      expect.stringContaining('dataSubRole=data-engineer'),
    )
    expect(screen.getByRole('link', { name: /View matching advertisements/i })).toHaveAttribute(
      'href',
      expect.stringContaining('location=Auckland'),
    )
    expect(getDataRolesMock).toHaveBeenCalledWith({ region: 'Auckland', seniority: undefined, workMode: undefined, skill: undefined })
  })

  it('records the selected sub-role and explorer filters in the URL and shows removable chips', async () => {
    location.search = '?period=7&exploreRegion=Auckland'
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect(await screen.findByRole('button', { name: /Remove filter Region: Auckland/ })).toBeInTheDocument()
    fireEvent.click(await screen.findByRole('button', { name: 'Focus sub-role: Data Analyst' }))
    expect(vi.mocked(navigate)).toHaveBeenCalledWith(expect.stringContaining('exploreRole=data-analyst'))
  })

  it('hides the five operator-named trends sections while keeping the trend charts and comparison table (Round 28)', async () => {
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect(await screen.findByRole('heading', { name: 'Weekly new listings (first seen)' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Active listings over time (snapshot stock)' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Constant-source comparison' })).toBeInTheDocument()
    const comparison = await screen.findByRole('table', { name: /Constant-source decomposition/ })
    expect(within(comparison).getByText('Constant sources only')).toBeInTheDocument()
    expect(within(comparison).getByText('All observed sources (raw)')).toBeInTheDocument()
    expect(screen.getByText(historyFixture.constantSourceComparison.eligibilityRule)).toBeInTheDocument()

    expect(screen.queryByText('Which count is which')).not.toBeInTheDocument()
    expect(screen.queryByText('Data quality summary')).not.toBeInTheDocument()
    expect(screen.queryByText('Measure definitions')).not.toBeInTheDocument()
    expect(screen.queryByText(/Eligible sources/)).not.toBeInTheDocument()
    expect(screen.queryByText('View weekly new listings as a table')).not.toBeInTheDocument()
  })

  it('renders the language and framework charts with denominator context and table parity', async () => {
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    expect(await screen.findByRole('heading', { name: 'Top programming languages' })).toBeInTheDocument()
    expect(await screen.findByRole('heading', { name: 'Top frameworks' })).toBeInTheDocument()
    await waitFor(() =>
      expect(getSkillDemandMock).toHaveBeenCalledWith({
        types: ['ProgrammingLanguage', 'Framework'],
        limit: 10,
      }),
    )
    expect((await screen.findAllByText(/68\.5% extraction coverage/)).length).toBeGreaterThan(0)
    expect(screen.getAllByText(/Includes markup\/styling skills \(HTML, CSS\)/).length).toBeGreaterThan(0)
    expect(screen.getAllByText(/taxonomy v2/).length).toBeGreaterThan(0)
    expect(screen.getAllByText(/Descriptive only/).length).toBeGreaterThan(0)

    fireEvent.click(screen.getByText('View top programming languages as a table'))
    const languages = screen.getByRole('table', { name: /Top programming languages, as of/i })
    expect(within(languages).getByText('79')).toBeInTheDocument()
    expect(within(languages).getByText('10.5%')).toBeInTheDocument()
    expect(within(languages).getByText('15.4%')).toBeInTheDocument()

    fireEvent.click(screen.getByText('View top frameworks as a table'))
    const frameworks = screen.getByRole('table', { name: /Top frameworks, as of/i })
    expect(within(frameworks).getByText('53')).toBeInTheDocument()
    expect(within(frameworks).getByText('7.1%')).toBeInTheDocument()
  })

  it('hides the classified source-coverage methodology note (Round 23)', async () => {
    getJobsMock.mockResolvedValue([jobFixture])
    getOverviewMock.mockResolvedValue(overviewFixture)
    getHistoryMock.mockResolvedValue(historyFixture)

    renderPage()

    fireEvent.click(await screen.findByText('Show methodology, coverage and known limitations'))
    expect(screen.queryByText(/Source-coverage changes are classified from retained observations/)).not.toBeInTheDocument()
    expect(screen.getByText(/Historical active counts compare the latest snapshot/)).toBeInTheDocument()
  })
})
