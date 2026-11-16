import { describe, expect, it } from 'vitest'
import {
  discoveredDayOptions,
  formatDiscoveredDay,
  isAllowedDiscoveredDay,
  isDiscoveredToday,
  isWithinNzDay,
  nzDateKey,
  nzDayStartUtc,
} from './nzDate'

describe('Pacific/Auckland calendar days', () => {
  it('places a UTC evening instant on the next NZ day', () => {
    // The brief's fixture: 2026-11-15T13:30Z is 16 Nov 02:30 NZDT.
    expect(nzDateKey('2026-11-15T13:30:00Z')).toBe('2026-11-16')
    expect(isWithinNzDay('2026-11-15T13:30:00Z', '2026-11-16')).toBe(true)
    expect(isWithinNzDay('2026-11-15T13:30:00Z', '2026-11-15')).toBe(false)
  })

  it('does not include the previous NZ day in the 16 Nov window', () => {
    // 2026-11-15T10:30Z is 15 Nov 23:30 NZDT.
    expect(nzDateKey('2026-11-15T10:30:00Z')).toBe('2026-11-15')
    expect(isWithinNzDay('2026-11-15T10:30:00Z', '2026-11-16')).toBe(false)
  })

  it('uses an exact NZ midnight boundary', () => {
    // 2026-11-15T11:00Z is 16 Nov 00:00 NZDT.
    expect(nzDayStartUtc('2026-11-16').toISOString()).toBe('2026-11-15T11:00:00.000Z')
    expect(isWithinNzDay('2026-11-15T11:00:00Z', '2026-11-16')).toBe(true)
    expect(isWithinNzDay('2026-11-15T10:59:59.999Z', '2026-11-16')).toBe(false)
  })

  it('handles the standard-time offset as well', () => {
    // June is NZST (+12): midnight is 12:00Z on the previous date.
    expect(nzDayStartUtc('2026-06-16').toISOString()).toBe('2026-06-15T12:00:00.000Z')
    expect(isWithinNzDay('2026-06-15T12:00:00Z', '2026-06-16')).toBe(true)
  })

  it('badges only jobs first seen today in NZ time', () => {
    const now = new Date('2026-11-16T05:00:00Z').getTime() // 18:00 NZDT
    expect(isDiscoveredToday('2026-11-15T13:30:00Z', now)).toBe(true)
    expect(isDiscoveredToday('2026-11-15T10:30:00Z', now)).toBe(false)
    expect(isDiscoveredToday(null, now)).toBe(false)
    expect(isDiscoveredToday('not-a-date', now)).toBe(false)
  })

  it('offers today plus the previous 20 days and rejects older URLs', () => {
    const now = new Date('2026-11-16T05:00:00Z').getTime() // 18:00 NZDT
    const options = discoveredDayOptions(now)

    expect(options).toHaveLength(21)
    expect(options[0].value).toBe('2026-11-16')
    expect(options[0].label).toContain('Today')
    expect(options[20].value).toBe('2026-10-27')
    expect(isAllowedDiscoveredDay('2026-10-27', now)).toBe(true)
    expect(isAllowedDiscoveredDay('2026-10-26', now)).toBe(false)
    expect(isAllowedDiscoveredDay('not-a-date', now)).toBe(false)
  })

  it('formats a chip label without shifting the calendar day', () => {
    expect(formatDiscoveredDay('2026-11-16')).toBe('16 Nov 2026')
  })
})
