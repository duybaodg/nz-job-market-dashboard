// @vitest-environment jsdom
import '@testing-library/jest-dom/vitest'
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { JobFilters, type FilterOptions } from './JobFilters'
import { defaultJobFilters } from '../../lib/urlState'

const OPTIONS: FilterOptions = {
  locations: [],
  workModes: [],
  seniorities: [],
  roleFamilies: [],
  skills: [],
  companies: [],
  sources: [],
  employmentTypes: [],
  experienceBands: [],
  programmingLanguages: [],
}

beforeEach(() => {
  vi.useFakeTimers()
  vi.setSystemTime(new Date('2026-11-16T05:00:00Z')) // 18:00 NZDT
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
})

describe('JobFilters discovered-on control', () => {
  it('offers today plus the previous 20 NZ days', () => {
    render(<JobFilters options={OPTIONS} filters={defaultJobFilters} onChange={vi.fn()} />)

    const select = screen.getByLabelText('Discovered on (NZ calendar day)')
    const options = within(select).getAllByRole('option')

    expect(options).toHaveLength(22)
    expect(options[0]).toHaveTextContent('Any day')
    expect(options[1]).toHaveValue('2026-11-16')
    expect(options[1]).toHaveTextContent(/Today/)
    expect(options[21]).toHaveValue('2026-10-27')
  })

  it('reports the selected day through the shared URL-state callback', () => {
    const onChange = vi.fn()
    render(<JobFilters options={OPTIONS} filters={defaultJobFilters} onChange={onChange} />)

    fireEvent.change(screen.getByLabelText('Discovered on (NZ calendar day)'), {
      target: { value: '2026-11-15' },
    })

    expect(onChange).toHaveBeenCalledWith('discoveredOn', '2026-11-15')
  })

  it('toggles the Today quick chip without leaving a duplicate filter', () => {
    const onChange = vi.fn()
    const { rerender } = render(
      <JobFilters options={OPTIONS} filters={defaultJobFilters} onChange={onChange} />,
    )

    const chip = screen.getByRole('button', { name: /Discovered today/ })
    expect(chip).toHaveAttribute('aria-pressed', 'false')
    fireEvent.click(chip)
    expect(onChange).toHaveBeenLastCalledWith('discoveredOn', '2026-11-16')

    rerender(
      <JobFilters
        options={OPTIONS}
        filters={{ ...defaultJobFilters, discoveredOn: '2026-11-16' }}
        onChange={onChange}
      />,
    )
    expect(screen.getByRole('button', { name: /Discovered today/ })).toHaveAttribute('aria-pressed', 'true')
    fireEvent.click(screen.getByRole('button', { name: /Discovered today/ }))
    expect(onChange).toHaveBeenLastCalledWith('discoveredOn', '')
  })
})
