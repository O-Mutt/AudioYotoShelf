import { describe, expect, it } from 'vitest'
import type { CardSetSend, CardSetSendCard, PlaylistStatus } from '@/types'
import type { TrackRow } from '@/utils/trackStates'
import {
  cardSetPhase,
  currentTrackProgress,
  lastProgressMs,
  noProgressWarning,
  sinceText,
} from '@/utils/transferProgress'

const NOW = Date.parse('2026-12-12T15:00:00Z')
const min = 60_000

describe('lastProgressMs', () => {
  it('takes the later of the live time and the stored one', () => {
    expect(lastProgressMs(NOW - min, '2026-12-12T14:55:00Z')).toBe(NOW - min)
    expect(lastProgressMs(NOW - 10 * min, '2026-12-12T14:55:00Z')).toBe(NOW - 5 * min)
  })

  it('is null when neither is known', () => {
    expect(lastProgressMs(undefined, null)).toBeNull()
  })
})

describe('sinceText', () => {
  it.each([
    [10_000, 'just now'],
    [45_000, '45s ago'],
    [4 * min, '4m ago'],
    [125 * min, '2h ago'],
  ])('%i ms ago reads "%s"', (ago, text) => {
    expect(sinceText(NOW - ago, NOW)).toBe(text)
  })
})

describe('noProgressWarning', () => {
  it.each([
    [9 * min + 59_000, null],
    [10 * min, 'No progress for 10 minutes'],
    [12 * min + 30_000, 'No progress for 12 minutes'],
    [150 * min, 'No progress for 2 hours'],
  ])('after %i ms says %s', (ago, text) => {
    expect(noProgressWarning(NOW - ago, NOW)).toBe(text)
  })

  it('says nothing when no progress time is known', () => {
    expect(noProgressWarning(null, NOW)).toBeNull()
  })
})

describe('currentTrackProgress', () => {
  const row = (extra: Partial<TrackRow>): TrackRow => ({
    id: 't',
    number: 1,
    title: 'Chapter 1',
    state: 'waiting',
    percent: null,
    isCurrent: false,
    ...extra,
  })

  it("gives the current track's transcode percent", () => {
    const current = row({ number: 2, state: 'transcoding', percent: 45, isCurrent: true })
    expect(currentTrackProgress([row({ state: 'done' }), current])).toEqual({
      row: current,
      percent: 45,
    })
  })

  it('is null while the current track has no percent yet', () => {
    expect(currentTrackProgress([row({ state: 'uploading', isCurrent: true })])).toBeNull()
    expect(
      currentTrackProgress([row({ state: 'transcoding', percent: null, isCurrent: true })]),
    ).toBeNull()
  })
})

describe('cardSetPhase', () => {
  const card = (index: number, status: PlaylistStatus): CardSetSendCard => ({
    playlistId: `p${index}`,
    index,
    title: `Card ${index + 1}`,
    status,
    yotoCardId: null,
    errorMessage: null,
    transferredAt: null,
    bookTitles: [],
    currentStep: null,
    lastProgressAt: null,
  })
  const set = (status: CardSetSend['status'], ...statuses: PlaylistStatus[]): CardSetSend => ({
    id: 's',
    name: 'Set',
    absSeriesId: 'ser',
    absLibraryId: 'lib',
    status,
    cardCount: statuses.length,
    sentCount: statuses.filter((s) => s === 'Transferred').length,
    lastActivityAt: '2026-12-12T14:00:00Z',
    cards: statuses.map((s, i) => card(i, s)),
  })

  it('is waiting while every card not on Yoto is queued', () => {
    expect(cardSetPhase(set('Sending', 'Transferred', 'Queued', 'Queued'))).toEqual({
      kind: 'waiting',
    })
  })

  it('names the card being sent by its place in the set', () => {
    const phase = cardSetPhase(set('Sending', 'Transferred', 'Transferring', 'Queued'))
    expect(phase).toMatchObject({ kind: 'sending', position: 2, count: 3 })
  })

  it('is neither while a failed card sits next to queued ones, or the set is not sending', () => {
    expect(cardSetPhase(set('Sending', 'Failed', 'Queued'))).toBeNull()
    expect(cardSetPhase(set('Complete', 'Transferred'))).toBeNull()
  })
})
