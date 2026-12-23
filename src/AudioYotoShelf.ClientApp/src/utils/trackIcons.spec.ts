import { describe, expect, it } from 'vitest'
import type { TrackMappingResponse } from '@/types'
import { iconSourceLabel, sharedIconText, summariseIcons } from '@/utils/trackIcons'

function track(
  index: number,
  iconUrl: string | null,
  extra: Partial<TrackMappingResponse> = {},
): TrackMappingResponse {
  return {
    id: `t${index}`,
    chapterTitle: `Chapter ${index + 1}`,
    chapterIndex: index,
    duration: 60,
    isUploaded: true,
    iconUrl,
    iconSource: iconUrl ? 'GeminiGenerated' : null,
    iconId: iconUrl ? `icon-${iconUrl}` : null,
    ...extra,
  }
}

describe('iconSourceLabel', () => {
  it.each([
    ['GeminiGenerated', 'Generated'],
    ['YotoPublicLibrary', 'Yoto library'],
    ['YotoLibraryLoose', 'Closest Yoto library icon'],
    ['BookIcon', 'Book icon'],
    ['AudiobookshelfCover', 'Cover'],
    ['UserUploaded', 'Uploaded'],
  ])('says %s as "%s"', (source, label) => {
    expect(iconSourceLabel(source)).toBe(label)
  })

  it('says "None" with no source, and does not guess at one it does not know', () => {
    expect(iconSourceLabel(null)).toBe('None')
    expect(iconSourceLabel(undefined)).toBe('None')
    expect(iconSourceLabel('SomethingNew')).toBe('Other')
  })
})

describe('sharedIconText', () => {
  it('says so when two or more tracks use the same one icon', () => {
    expect(sharedIconText(12, 1)).toBe('12 tracks share one icon.')
    expect(sharedIconText(2, 1)).toBe('2 tracks share one icon.')
  })

  it.each([
    [1, 1],
    [0, 0],
    [12, 2],
  ])('says nothing for %i tracks with %i icons', (tracks, icons) => {
    expect(sharedIconText(tracks, icons)).toBeNull()
  })
})

describe('summariseIcons', () => {
  it('finds one shared icon among the tracks that have one, ignoring skipped tracks', () => {
    const tracks = [
      track(0, 'a.png'),
      track(1, 'a.png'),
      track(2, 'b.png', { skipped: true }),
      track(3, null),
    ]

    expect(summariseIcons(tracks, 'Completed')).toMatchObject({
      tracksWithIcon: 2,
      distinctIcons: 1,
    })
  })

  it('counts an icon with no URL as an icon, not as a missing one', () => {
    const noUrl = (i: number) => track(i, null, { iconSource: 'GeminiGenerated', iconId: 'same' })
    const tracks = [noUrl(0), noUrl(1), track(2, null)]

    const summary = summariseIcons(tracks, 'Completed')

    expect(summary).toMatchObject({ tracksWithIcon: 2, distinctIcons: 1 })
    expect(summary.notMade).toBe('Gemini did not make an icon for 1 track: it has none.')
  })

  it('counts icons by id, so two icons with the same picture are still two', () => {
    const tracks = [track(0, 'a.png', { iconId: 'one' }), track(1, 'a.png', { iconId: 'two' })]

    expect(summariseIcons(tracks, 'Completed').distinctIcons).toBe(2)
  })

  it('counts a loose match with no URL as a loose match', () => {
    const tracks = [track(0, null, { iconSource: 'YotoLibraryLoose', iconId: 'x' })]

    expect(summariseIcons(tracks, 'Completed').notMade).toBe(
      'Gemini did not make an icon for 1 track: it uses the closest Yoto library icon.',
    )
  })

  it('says only what the data shows about tracks Gemini did not make an icon for', () => {
    const tracks = [
      track(0, 'a.png'),
      track(1, 'loose.png', { iconSource: 'YotoLibraryLoose' }),
      track(2, null),
      track(3, null),
      track(4, null, { skipped: true }),
    ]

    expect(summariseIcons(tracks, 'Completed').notMade).toBe(
      'Gemini did not make an icon for 3 tracks: 1 uses the closest Yoto library icon and 2 have none.',
    )
  })

  it('uses the singular for one track', () => {
    const tracks = [track(0, 'a.png'), track(1, null)]

    expect(summariseIcons(tracks, 'Completed').notMade).toBe(
      'Gemini did not make an icon for 1 track: it has none.',
    )
  })

  it('keeps quiet until the transfer is done, since the icons are made part way through', () => {
    const tracks = [track(0, null), track(1, null)]

    expect(summariseIcons(tracks, 'UploadingToYoto').notMade).toBeNull()
    expect(summariseIcons(tracks, 'Failed').notMade).toBeNull()
  })

  it('has no note when every track has a proper icon', () => {
    expect(summariseIcons([track(0, 'a.png'), track(1, 'b.png')], 'Completed').notMade).toBeNull()
  })
})
