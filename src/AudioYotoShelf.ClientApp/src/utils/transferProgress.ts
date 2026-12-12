import type { CardSetSend, CardSetSendCard } from '@/types'
import type { TrackRow } from '@/utils/trackStates'

/** How long a running transfer or card send may go without progress before the page warns. */
export const NO_PROGRESS_WARNING_MS = 10 * 60_000

/**
 * When a transfer or card last made progress: the later of a live message seen on this page and
 * the time the server stored, which is at most 30 seconds old when the run is healthy.
 */
export function lastProgressMs(
  liveMs: number | undefined,
  storedIso: string | null,
): number | null {
  const stored = storedIso ? new Date(storedIso).getTime() : NaN
  const times = [liveMs, stored].filter((t): t is number => typeof t === 'number' && !isNaN(t))
  return times.length ? Math.max(...times) : null
}

/** "just now", "45s ago", "4m ago" or "2h ago", counted back from `now`. */
export function sinceText(ms: number, now: number): string {
  const secs = Math.max(0, Math.round((now - ms) / 1000))
  if (secs < 15) return 'just now'
  if (secs < 60) return `${secs}s ago`
  const mins = Math.floor(secs / 60)
  if (mins < 60) return `${mins}m ago`
  return `${Math.floor(mins / 60)}h ago`
}

/** "No progress for 12 minutes" once there has been none for 10 minutes, otherwise null. */
export function noProgressWarning(ms: number | null, now: number): string | null {
  if (ms === null || now - ms < NO_PROGRESS_WARNING_MS) return null
  const mins = Math.floor((now - ms) / 60_000)
  if (mins < 120) return `No progress for ${mins} minutes`
  return `No progress for ${Math.floor(mins / 60)} hours`
}

/** The track being worked on and Yoto's percentage for it, while Yoto transcodes it. */
export function currentTrackProgress(rows: TrackRow[]): { row: TrackRow; percent: number } | null {
  const row = rows.find((r) => r.isCurrent)
  if (!row || row.state !== 'transcoding' || row.percent === null) return null
  return { row, percent: row.percent }
}

export type CardSetPhase =
  | { kind: 'waiting' }
  | { kind: 'sending'; card: CardSetSendCard; position: number; count: number }
  | null

/**
 * Where a sending set is: "Waiting to start" while every card not yet on Yoto is still queued
 * (queued cards count as Sending before any worker takes them), or which card is going now.
 */
export function cardSetPhase(set: CardSetSend): CardSetPhase {
  if (set.status !== 'Sending') return null
  const card = set.cards.find((c) => c.status === 'Transferring')
  if (card) return { kind: 'sending', card, position: card.index + 1, count: set.cardCount }
  const unsent = set.cards.filter((c) => c.status !== 'Transferred')
  if (unsent.length > 0 && unsent.every((c) => c.status === 'Queued')) return { kind: 'waiting' }
  return null
}
