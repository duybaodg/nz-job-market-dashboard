import { useMemo } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Download } from 'lucide-react'
import { AppSidebar } from '../components/layout/AppSidebar'
import { DataStatusBanner } from '../components/dashboard/DataStatusBanner'
import { FilterChips } from '../components/jobs/FilterChips'
import { JobFilters, type FilterOptions } from '../components/jobs/JobFilters'
import { JobResults } from '../components/jobs/JobResults'
import { ViewHeader } from '../components/layout/ViewHeader'
import { navigate, useAppLocation } from '../hooks/useAppLocation'
import {
  employerActivity,
  filterJobs,
  regionDemand,
  roleFamilyDemand,
  salaryDistribution,
  skillDemand,
  sortJobs,
} from '../lib/analytics'
import { buildJobsCsv, downloadCsv } from '../lib/csv'
import { formatCurrency } from '../lib/format'
import { formatDiscoveredDay } from '../lib/nzDate'
import {
  clearJobFilters,
  jobFilterChips,
  parseJobViewState,
  removeJobFilter,
  serializeJobViewState,
  setJobFilter,
  setJobPage,
  setJobSort,
  type JobFilterState,
  type JobViewState,
} from '../lib/urlState'
import { getJobs, getOverview } from '../services/api'
import type { Job } from '../types/api'

const PAGE_SIZE = 10
const emptyJobs: Job[] = []

const CSV_DEFINITIONS = [
  'A source listing is one advertisement captured from one source; the feed keeps every listing and badges cross-source duplicates ("Also on …"). Unique-vacancy counts appear on Market trends once a validated deduplication pass has run.',
  'Posted date is the source posted date; "First seen" is the crawler discovery timestamp and is never substituted for a posted date. All timestamps are UTC.',
  'The "Discovered on" filter groups first-seen timestamps by Pacific/Auckland calendar day; it never uses the posted date.',
  'Advertised salary is shown with its own currency and pay period; "Salary not advertised" means no figure was confirmed.',
  'Hiring employer is the admin-reviewed canonical client where disclosed; agency-only and unknown-employer listings are labelled and never guessed. "Advertised company" preserves the raw company text.',
  'Role family is inferred deterministically from the job title; the original title is retained.',
  'Data sub-role is inferred by the versioned data-subrole-v1 taxonomy for the Data & Analytics family only. Ambiguous or multiple-role titles keep an explicit uncertain flag and are never forced into one label; the taxonomy version is exported beside every row.',
  'Listing ID is the stable source-listing id. Duplicate group ID, duplicate rows removed, also-on sources and canonical listing expose deduplication provenance; source rows are never deleted.',
  'Cells beginning with =, +, -, @, tab or carriage return are prefixed with an apostrophe to prevent spreadsheet formula execution. The original value follows the marker.',
  'This export contains every row matching the current filters, not only the visible page. The filter list, sort and reporting period are stated in the comment preamble.',
]

function unique(values: Array<string | null | undefined>) {
  return [...new Set(values.filter((value): value is string => Boolean(value) && value !== 'Unknown'))].sort()
}

function optionsFor(jobs: Job[]): FilterOptions {
  return {
    locations: unique(jobs.map((job) => job.location ?? job.region)),
    workModes: unique(jobs.map((job) => job.workMode)),
    seniorities: unique(jobs.map((job) => job.seniority)),
    roleFamilies: unique(jobs.map((job) => job.roleFamily)),
    skills: unique(jobs.flatMap((job) => job.skills)),
    companies: unique(jobs.map((job) => job.company)),
    sources: unique(jobs.map((job) => job.source)),
    employmentTypes: unique(jobs.map((job) => job.employmentType)),
    experienceBands: unique(jobs.map((job) => job.experienceBand)),
    programmingLanguages: unique(jobs.flatMap((job) => job.programmingLanguages)),
  }
}

function jobHref(state: JobViewState) {
  const query = serializeJobViewState(state)
  return query ? `/jobs?${query}` : '/jobs'
}

export function FindJobsPage() {
  const { search } = useAppLocation()
  const state = useMemo(() => parseJobViewState(search), [search])
  const jobsQuery = useQuery({ queryKey: ['jobs'], queryFn: () => getJobs({ status: 'all', limit: 5000 }) })
  const overviewQuery = useQuery({ queryKey: ['overview'], queryFn: getOverview })

  const allJobs = jobsQuery.data ?? emptyJobs
  const overview = overviewQuery.data
  const jobsLoading = jobsQuery.isLoading
  const jobsUnavailable = jobsQuery.isError
  const options = useMemo(() => optionsFor(allJobs), [allJobs])

  const filtered = useMemo(() => {
    const cohort = filterJobs(allJobs, state.filters, Date.now())
    return sortJobs(cohort, state.sort)
  }, [allJobs, state.filters, state.sort])

  const pageCount = Math.max(1, Math.ceil(filtered.length / PAGE_SIZE))
  const page = Math.min(state.page, pageCount)
  const pageJobs = filtered.slice((page - 1) * PAGE_SIZE, page * PAGE_SIZE)
  const chips = jobFilterChips(state.filters)

  const context = useMemo(() => {
    const families = roleFamilyDemand(filtered)
    const skills = skillDemand(filtered, 1)
    const regions = regionDemand(filtered)
    const salary = salaryDistribution(filtered)
    const employers = employerActivity(filtered)

    return {
      topFamily: families[0] ?? null,
      topSkill: skills.bars[0] ?? null,
      topRegion: regions.bars[0] ?? null,
      salary,
      employers,
    }
  }, [filtered])

  const update = (next: JobViewState, replace = false) => navigate(jobHref(next), { replace })

  const onFilterChange = (name: keyof JobFilterState, value: string) =>
    update(setJobFilter(state, name, value), name === 'q')
  const onSortChange = (sort: JobViewState['sort']) => update(setJobSort(state, sort))
  const onPageChange = (nextPage: number) => update(setJobPage(state, nextPage))
  const onRemove = (name: keyof JobFilterState) => update(removeJobFilter(state, name))
  const onClearAll = () => update(clearJobFilters(state))

  const exportCsv = () => {
    const csv = buildJobsCsv(filtered, {
      view: 'Find jobs',
      filters: state.filters,
      sort: state.sort,
      period: state.filters.discoveredOn
        ? `Discovered on ${formatDiscoveredDay(state.filters.discoveredOn)} (NZ)`
        : state.filters.days
          ? `Last ${state.filters.days} days`
          : 'All retained listings',
      generatedAt: new Date().toISOString(),
      definitions: CSV_DEFINITIONS,
    })
    downloadCsv(`nz-jobs-${new Date().toISOString().slice(0, 10)}.csv`, csv)
  }

  return (
    <div className="app-shell" id="find-jobs">
      <AppSidebar currentPath="/jobs" />
      <main id="main-content">
        <ViewHeader
          eyebrow="Tracked NZ tech listings"
          title="Find jobs"
          description="Search, compare and open current tracked NZ technology roles."
          status={overview?.dataStatus}
        />

        {overviewQuery.isError ? (
          <section className="empty-state error-state" role="alert">
            Market context could not be loaded. This is a data-loading failure, not zero demand.
          </section>
        ) : null}

        {overview ? <DataStatusBanner status={overview.dataStatus} /> : null}

        <JobFilters options={options} filters={state.filters} onChange={onFilterChange} />

        <section className="results-panel" id="results" aria-busy={jobsLoading}>
          <div className="results-header">
            <div>
              <h2>
                {jobsQuery.isError
                  ? 'Results unavailable'
                  : jobsLoading
                    ? 'Loading matching roles…'
                    : `${filtered.length.toLocaleString('en-NZ')} matching ${
                        state.filters.status === 'active' ? 'active ' : ''
                      }roles`}
              </h2>
              <FilterChips chips={chips} onRemove={onRemove} onClearAll={onClearAll} />
            </div>
            <div className="export-control">
              <button
                type="button"
                className="refresh-button"
                onClick={exportCsv}
                disabled={filtered.length === 0 || jobsLoading}
                aria-describedby="csv-export-scope"
              >
                <Download aria-hidden="true" /> Export CSV
              </button>
              <small id="csv-export-scope" className="muted">
                Exports all {filtered.length.toLocaleString('en-NZ')} matching records, not just this page.
              </small>
            </div>
          </div>

          <p className="metric-status" role="status" aria-live="polite">
            {jobsLoading
              ? 'Loading the listing feed…'
              : jobsQuery.isFetching
                ? 'Refreshing the listing feed; the previous successful result is still shown.'
                : ''}
          </p>

          {jobsQuery.isError ? (
            <div className="empty-state error-state" role="alert">
              Job listings could not be loaded. This is a data-loading failure, not an empty result.
            </div>
          ) : jobsQuery.isLoading ? (
            <div className="table-empty" aria-busy="true">
              Loading listings…
            </div>
          ) : (
            <JobResults
              jobs={pageJobs}
              total={filtered.length}
              page={page}
              pageSize={PAGE_SIZE}
              sort={state.sort}
              onSortChange={onSortChange}
              onPageChange={onPageChange}
            />
          )}
        </section>

        <section className="market-context" aria-label="Market context for the current search" aria-busy={jobsLoading}>
          <div>
            <span>Median advertised salary</span>
            <strong>
              {jobsLoading
                ? 'Loading…'
                : jobsUnavailable
                  ? 'Unavailable'
                  : context.salary.suppressed
                    ? 'Not enough data'
                    : formatCurrency(context.salary.median)}
            </strong>
            <small>
              {jobsLoading
                ? 'Waiting for the matching listing cohort.'
                : jobsUnavailable
                  ? 'Listing feed failed to load; this is not zero salary data.'
                  : `${context.salary.sampleSize} comparable annual NZD listings${context.salary.smallSample ? ' · small sample' : ''} of ${filtered.length}`}
            </small>
          </div>
          <div>
            <span>Leading role family</span>
            <strong>{jobsLoading ? 'Loading…' : jobsUnavailable ? 'Unavailable' : context.topFamily?.label ?? '—'}</strong>
            <small>
              {jobsLoading
                ? 'Waiting for the matching listing cohort.'
                : jobsUnavailable
                  ? 'Listing feed failed to load; this is not an empty cohort.'
                  : context.topFamily
                    ? `${context.topFamily.count} listings · ${context.topFamily.share}%`
                    : 'No listing in this successful cohort has a role family.'}
            </small>
          </div>
          <div>
            <span>Most requested skill</span>
            <strong>{jobsLoading ? 'Loading…' : jobsUnavailable ? 'Unavailable' : context.topSkill?.skill ?? '—'}</strong>
            <small>
              {jobsLoading
                ? 'Waiting for the matching listing cohort.'
                : jobsUnavailable
                  ? 'Listing feed failed to load; this is not zero skill extraction.'
                  : context.topSkill
                    ? `${context.topSkill.count} listings`
                    : 'No skill was extracted from this successful cohort.'}
            </small>
          </div>
          <div>
            <span>Top region</span>
            <strong>{jobsLoading ? 'Loading…' : jobsUnavailable ? 'Unavailable' : context.topRegion?.label ?? '—'}</strong>
            <small>
              {jobsLoading
                ? 'Waiting for the matching listing cohort.'
                : jobsUnavailable
                  ? 'Listing feed failed to load; this is not zero regional demand.'
                  : context.topRegion
                    ? `${context.topRegion.count} listings`
                    : 'No listing in this successful cohort has a normalised region.'}
            </small>
          </div>
        </section>
      </main>
    </div>
  )
}
