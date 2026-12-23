import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import type { TrackLiveState, TrackMappingResponse, TransferStatus } from '@/types'
import TransferTracks from '@/components/transfers/TransferTracks.vue'

function track(index: number, isUploaded = false): TrackMappingResponse {
  return {
    id: `track-${index}`,
    chapterTitle: `Chapter ${index + 1}`,
    chapterIndex: index,
    duration: 600,
    isUploaded,
    iconUrl: null,
  }
}

function mountTracks(
  status: TransferStatus,
  tracks: TrackMappingResponse[],
  live: Record<string, TrackLiveState> = {},
) {
  return mount(TransferTracks, { props: { status, tracks, live } })
}

const toggle = (wrapper: ReturnType<typeof mountTracks>) =>
  wrapper.find('[data-test="tracks-toggle"]')
const rows = (wrapper: ReturnType<typeof mountTracks>) => wrapper.findAll('[data-test="track-row"]')

describe('TransferTracks', () => {
  it('says how many tracks are on Yoto without needing to be opened', () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0, true), track(1), track(2)])

    expect(toggle(wrapper).text()).toContain('1 of 3 tracks on Yoto')
  })

  it('keeps the list closed until asked, so a long book does not swamp the card', () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0, true), track(1)])

    expect(rows(wrapper)).toHaveLength(0)
    expect(toggle(wrapper).attributes('aria-expanded')).toBe('false')
  })

  it('turns its chevron from right to down, as a card set does', async () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0, true), track(1)])
    const chevron = wrapper.get('[data-test="tracks-chevron"]')
    expect(chevron.attributes('aria-hidden')).toBe('true')
    expect(chevron.classes()).toContain('motion-reduce:transition-none')
    expect(chevron.classes()).not.toContain('rotate-90')

    await toggle(wrapper).trigger('click')
    expect(chevron.classes()).toContain('rotate-90')
    expect(chevron.classes()).not.toContain('rotate-180')

    await toggle(wrapper).trigger('click')
    expect(chevron.classes()).not.toContain('rotate-90')
  })

  it('opens and closes the list from the toggle', async () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0, true), track(1)])

    await toggle(wrapper).trigger('click')
    expect(rows(wrapper)).toHaveLength(2)
    expect(toggle(wrapper).attributes('aria-expanded')).toBe('true')

    await toggle(wrapper).trigger('click')
    expect(rows(wrapper)).toHaveLength(0)
  })

  it('names each track and says in words what state it is in', async () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0, true), track(1), track(2)], {
      'track-1': { phase: 'Transcoding', percent: 55 },
    })

    await toggle(wrapper).trigger('click')

    const text = rows(wrapper).map((row) => row.text())
    expect(text[0]).toContain('Chapter 1')
    expect(text[0]).toContain('On Yoto')
    expect(text[1]).toContain('Chapter 2')
    expect(text[1]).toContain('Yoto is processing')
    expect(text[1]).toContain('55%')
    expect(text[2]).toContain('Waiting')
  })

  it.each([
    ['Downloading', 'Fetching from Audiobookshelf'],
    ['Uploading', 'Sending to Yoto'],
    ['Reused', 'Already on Yoto'],
  ] as const)('says %s in plain words', async (phase, words) => {
    const wrapper = mountTracks('UploadingToYoto', [track(0), track(1)], {
      'track-0': { phase, percent: null },
    })

    await toggle(wrapper).trigger('click')

    expect(rows(wrapper)[0].text()).toContain(words)
  })

  it('shows a progress bar for the track Yoto is transcoding, and only that one', async () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0, true), track(1), track(2)], {
      'track-1': { phase: 'Transcoding', percent: 55 },
    })

    await toggle(wrapper).trigger('click')

    const bars = wrapper.findAll('[role="progressbar"]')
    expect(bars).toHaveLength(1)
    expect(bars[0].attributes('aria-valuenow')).toBe('55')
  })

  it('shows no percentage while Yoto has not yet reported one', async () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0)], {
      'track-0': { phase: 'Transcoding', percent: null },
    })

    await toggle(wrapper).trigger('click')

    expect(wrapper.find('[role="progressbar"]').exists()).toBe(false)
    expect(rows(wrapper)[0].text()).not.toContain('%')
  })

  it('marks the track being worked on for assistive technology', async () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0, true), track(1), track(2)])

    await toggle(wrapper).trigger('click')

    const current = rows(wrapper).filter((row) => row.attributes('aria-current') === 'step')
    expect(current).toHaveLength(1)
    expect(current[0].text()).toContain('Chapter 2')
  })

  it('shows where a stopped transfer got to, and that the rest never started', async () => {
    const wrapper = mountTracks('Failed', [track(0, true), track(1), track(2)])

    await toggle(wrapper).trigger('click')

    const text = rows(wrapper).map((row) => row.text())
    expect(text[1]).toContain('Stopped here')
    expect(text[2]).toContain('Not started')
  })

  it('follows a track through its stages as new word arrives', async () => {
    const wrapper = mountTracks('UploadingToYoto', [track(0), track(1)], {
      'track-0': { phase: 'Uploading', percent: null },
    })
    await toggle(wrapper).trigger('click')
    expect(rows(wrapper)[0].text()).toContain('Sending to Yoto')

    await wrapper.setProps({ live: { 'track-0': { phase: 'Transcoding', percent: 30 } } })

    expect(rows(wrapper)[0].text()).toContain('Yoto is processing')
  })

  it('colours a working track in the app blue and the stopped one in the app red', async () => {
    const working = mountTracks('UploadingToYoto', [track(0, true), track(1)], {
      'track-1': { phase: 'Uploading', percent: null },
    })
    await toggle(working).trigger('click')
    expect(rows(working)[0].find('p.text-xs').classes()).toContain('text-yoto-green-dark')
    expect(rows(working)[1].find('p.text-xs').classes()).toContain('text-yoto-blue-dark')

    const failed = mountTracks('Failed', [track(0, true), track(1)])
    await toggle(failed).trigger('click')
    expect(rows(failed)[1].text()).toContain('Stopped here')
    expect(rows(failed)[1].find('p.text-xs').classes()).toContain('text-yoto-red')
    expect(failed.html()).not.toMatch(/text-(red|blue)-\d/)
  })

  it('has nothing to open for a transfer with no tracks yet', () => {
    const wrapper = mountTracks('Pending', [])

    expect(toggle(wrapper).exists()).toBe(false)
  })

  describe('icons', () => {
    const withIcon = (
      index: number,
      source: string,
      url = `https://icons.example/${index}.png`,
    ) => ({
      ...track(index, true),
      iconUrl: url,
      iconSource: source,
      iconId: `icon-${url}`,
    })
    const open = async (wrapper: ReturnType<typeof mountTracks>) => {
      await toggle(wrapper).trigger('click')
      return rows(wrapper)
    }

    it('shows each track icon as 24px pixel art with its source in words', async () => {
      const wrapper = mountTracks('Completed', [
        withIcon(0, 'GeminiGenerated'),
        withIcon(1, 'YotoPublicLibrary'),
        withIcon(2, 'BookIcon'),
      ])

      const list = await open(wrapper)

      const image = list[0].get('img')
      expect(image.attributes('src')).toBe('https://icons.example/0.png')
      expect(image.attributes('alt')).toBe('')
      expect(image.classes()).toEqual(expect.arrayContaining(['w-6', 'h-6', 'image-pixelated']))
      expect(list.map((row) => row.get('[data-test="track-icon-source"]').text())).toEqual([
        'Icon: Generated',
        'Icon: Yoto library',
        'Icon: Book icon',
      ])
    })

    it('shows a "No icon" state, not an image, for a track with no icon', async () => {
      const wrapper = mountTracks('Completed', [track(0, true)])

      const [row] = await open(wrapper)

      expect(row.find('img').exists()).toBe(false)
      expect(row.get('[data-test="track-icon-source"]').text()).toBe('No icon')
    })

    it('says "No icon yet" while the transfer is still running', async () => {
      const wrapper = mountTracks('UploadingToYoto', [track(0)])

      const [row] = await open(wrapper)

      expect(row.get('[data-test="track-icon-source"]').text()).toBe('No icon yet')
    })

    it('keeps the box and the source, with "no preview", when the picture does not load', async () => {
      const wrapper = mountTracks('Completed', [withIcon(0, 'GeminiGenerated')])
      const [row] = await open(wrapper)

      await row.get('img').trigger('error')

      expect(row.find('img').exists()).toBe(false)
      expect(row.find('[data-test="track-icon-placeholder"]').exists()).toBe(true)
      expect(row.get('[data-test="track-icon-source"]').text()).toBe('Icon: Generated (no preview)')
    })

    it('shows an icon Yoto holds with no URL as its source, not as "No icon"', async () => {
      const noUrl = (i: number) => ({
        ...track(i, true),
        iconUrl: null,
        iconSource: 'GeminiGenerated',
        iconId: 'shared',
      })
      const wrapper = mountTracks('Completed', [noUrl(0), noUrl(1)])

      const rowsOpen = await open(wrapper)

      expect(rowsOpen[0].find('img').exists()).toBe(false)
      expect(rowsOpen[0].get('[data-test="track-icon-source"]').text()).toBe(
        'Icon: Generated (no preview)',
      )
      expect(wrapper.get('[data-test="shared-icon"]').text()).toBe('2 tracks share one icon.')
      expect(wrapper.find('[data-test="icons-not-made"]').exists()).toBe(false)
    })

    it('keeps the placeholder out of the accessibility tree and gives the state in text', async () => {
      const wrapper = mountTracks('Completed', [track(0, true)])

      const [row] = await open(wrapper)

      expect(row.get('[data-test="track-icon-placeholder"]').attributes('aria-hidden')).toBe('true')
    })

    it('says so, without opening the list, when the tracks share one icon', () => {
      const wrapper = mountTracks('Completed', [
        withIcon(0, 'BookIcon', 'same.png'),
        withIcon(1, 'BookIcon', 'same.png'),
        withIcon(2, 'BookIcon', 'same.png'),
      ])

      expect(wrapper.get('[data-test="shared-icon"]').text()).toBe('3 tracks share one icon.')
    })

    it('says nothing about sharing when the icons differ', () => {
      const wrapper = mountTracks('Completed', [
        withIcon(0, 'GeminiGenerated'),
        withIcon(1, 'GeminiGenerated'),
      ])

      expect(wrapper.find('[data-test="shared-icon"]').exists()).toBe(false)
      expect(wrapper.find('[data-test="icons-not-made"]').exists()).toBe(false)
    })

    it('says only that Gemini did not make an icon, never why', () => {
      const wrapper = mountTracks('Completed', [withIcon(0, 'GeminiGenerated'), track(1, true)])

      const note = wrapper.get('[data-test="icons-not-made"]').text()
      expect(note).toBe('Gemini did not make an icon for 1 track: it has none.')
      expect(note).not.toMatch(/limit|fail/i)
    })
  })
})
