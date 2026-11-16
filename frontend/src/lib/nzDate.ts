/**
 * Round 25 (P3): calendar-day helpers for the "Discovered on" filter.
 *
 * The listing feed stores timestamps in UTC, but the audience thinks in New
 * Zealand calendar days. Every boundary in this module is computed in
 * Pacific/Auckland, including daylight-saving changes, so a job discovered at
 * 2026-11-15T13:30Z belongs to 16 Nov (02:30 NZDT) rather than 15 Nov.
 */

export const NZ_TIME_ZONE = 'Pacific/Auckland'

/** Number of day options: today plus the last 20 retained days. */
export const DISCOVERED_DAY_OPTIONS = 21

function partsFor(value: string | number | Date, options: Intl.DateTimeFormatOptions) {
  return new Intl.DateTimeFormat('en-NZ', { timeZone: NZ_TIME_ZONE, ...options }).formatToParts(
    value instanceof Date ? value : new Date(value),
  )
}

function part(parts: Intl.DateTimeFormatPart[], type: Intl.DateTimeFormatPartTypes) {
  return parts.find((entry) => entry.type === type)?.value ?? ''
}

/** The NZ calendar date key (`YYYY-MM-DD`) for an instant. */
export function nzDateKey(value: string | number | Date): string {
  const parts = partsFor(value, { year: 'numeric', month: '2-digit', day: '2-digit' })
  return `${part(parts, 'year')}-${part(parts, 'month')}-${part(parts, 'day')}`
}

function offsetMinutes(value: Date): number {
  const zone = part(partsFor(value, { timeZoneName: 'longOffset' }), 'timeZoneName')
  const match = /GMT([+-])(\d{2}):?(\d{2})?/.exec(zone)
  if (!match) return 0
  const sign = match[1] === '-' ? -1 : 1
  return sign * (Number(match[2]) * 60 + Number(match[3] ?? 0))
}

/** The UTC instant at which the given NZ calendar day starts. */
export function nzDayStartUtc(dateKey: string): Date {
  const [year, month, day] = dateKey.split('-').map(Number)
  const wallMidnightAsUtc = Date.UTC(year, month - 1, day)
  let utc = wallMidnightAsUtc
  // Solve wall = utc + offset. Two iterations settle the DST transition days
  // (the first guess is evaluated at local midday, the second at midnight).
  for (let attempt = 0; attempt < 2; attempt += 1) {
    utc = wallMidnightAsUtc - offsetMinutes(new Date(utc)) * 60_000
  }
  return new Date(utc)
}

function addDays(dateKey: string, days: number): string {
  const [year, month, day] = dateKey.split('-').map(Number)
  const next = new Date(Date.UTC(year, month - 1, day + days))
  return `${next.getUTCFullYear()}-${String(next.getUTCMonth() + 1).padStart(2, '0')}-${String(
    next.getUTCDate(),
  ).padStart(2, '0')}`
}

/** True when `value` falls inside the selected NZ calendar day. */
export function isWithinNzDay(value: string | null | undefined, dateKey: string): boolean {
  if (!value) return false
  const instant = new Date(value).getTime()
  if (Number.isNaN(instant)) return false
  const start = nzDayStartUtc(dateKey).getTime()
  const end = nzDayStartUtc(addDays(dateKey, 1)).getTime()
  return instant >= start && instant < end
}

/** The badge rule: first seen by us on the current NZ calendar day. */
export function isDiscoveredToday(value: string | null | undefined, now: number = Date.now()): boolean {
  if (!value) return false
  const instant = new Date(value)
  if (Number.isNaN(instant.getTime())) return false
  return nzDateKey(instant) === nzDateKey(now)
}

/** Human label for a date key; UTC avoids shifting the key to another day. */
export function formatDiscoveredDay(dateKey: string): string {
  return new Intl.DateTimeFormat('en-NZ', {
    day: 'numeric',
    month: 'short',
    year: 'numeric',
    timeZone: 'UTC',
  }).format(new Date(`${dateKey}T00:00:00Z`))
}

function dayOptionLabel(dateKey: string): string {
  return new Intl.DateTimeFormat('en-NZ', {
    day: 'numeric',
    month: 'short',
    timeZone: 'UTC',
  }).format(new Date(`${dateKey}T00:00:00Z`))
}

/** Compact day label for a date key (e.g. "16 Nov"), without shifting the key. */
export function formatDiscoveredDayShort(dateKey: string): string {
  return dayOptionLabel(dateKey)
}

export type DiscoveredDayOption = {
  value: string
  label: string
}

/** Today plus the previous 20 NZ days, newest first. */
export function discoveredDayOptions(now: number = Date.now()): DiscoveredDayOption[] {
  const today = nzDateKey(now)
  return Array.from({ length: DISCOVERED_DAY_OPTIONS }, (_, index) => {
    const value = addDays(today, -index)
    return {
      value,
      label: index === 0 ? `Today (${dayOptionLabel(value)})` : dayOptionLabel(value),
    }
  })
}

/** The URL only accepts a day that is currently offered by the selector. */
export function isAllowedDiscoveredDay(value: string, now: number = Date.now()): boolean {
  return /^\d{4}-\d{2}-\d{2}$/.test(value) && discoveredDayOptions(now).some((option) => option.value === value)
}
