import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { cardSetApi } from '@/services/api'
import { useCardSetStore } from '@/stores/cardSetStore'
import { useConnectionStore } from '@/stores/connectionStore'
import CardPlanPanel from '@/components/cardsets/CardPlanPanel.vue'
import type { CardSetBook, CardSetCard, CardSetResponse, ConnectionStatus } from '@/types'

const signalR = vi.hoisted(() => ({
  cardSetUpdate: null as never,
  joinCardSet: vi.fn(),
  leaveCardSet: vi.fn(),
}))

vi.mock('@/composables/useSignalR', async () => {
  const { ref } = await import('vue')
  signalR.cardSetUpdate = ref(null) as never
  return {
    useSignalR: () => ({
      cardSetUpdate: signalR.cardSetUpdate,
      joinCardSet: signalR.joinCardSet,
      leaveCardSet: signalR.leaveCardSet,
    }),
  }
})

vi.mock('@/services/api', () => ({
  cardSetApi: {
    plan: vi.fn(),
    create: vi.fn(),
    list: vi.fn(),
    get: vi.fn(),
    updateBreaks: vi.fn(),
    update: vi.fn(),
    renameCard: vi.fn(),
    remove: vi.fn(),
    transfer: vi.fn(),
    refresh: vi.fn(),
  },
  authApi: { getConnectionStatus: vi.fn() },
}))

const api = vi.mocked(cardSetApi)
const ok = <T>(data: T) => Promise.resolve({ data }) as never

function card(
  index: number,
  first: number,
  last: number,
  extra: Partial<CardSetCard> = {},
): CardSetCard {
  return {
    index,
    firstBookIndex: first,
    lastBookIndex: last,
    firstChapterIndex: null,
    lastChapterIndex: null,
    partNumber: null,
    partCount: null,
    title: `Dragons · Books ${first + 1}–${last + 1}`,
    capacity: {
      tracks: 2,
      maxTracks: 100,
      durationSeconds: 7200,
      maxDurationSeconds: null,
      bytes: 460_500_000,
      maxBytes: 524_288_000,
      withinLimits: true,
      exceedsTracks: false,
      exceedsDuration: false,
      exceedsBytes: false,
      firstOverflowItemId: null,
      messages: [],
    },
    playlistId: `p${index}`,
    status: 'Draft',
    locked: false,
    yotoCardId: null,
    errorMessage: null,
    ...extra,
  }
}

const books = [0, 1, 2, 3].map((i) => ({
  absLibraryItemId: `b${i}`,
  title: `Book ${i + 1}`,
  sequence: i + 1,
  durationSeconds: 3600,
  estimatedBytes: 45_000_000,
  split: false,
  chapters: null,
}))

function saved(cards: CardSetCard[], setBooks: CardSetBook[] = books): CardSetResponse {
  return {
    id: 'set-1',
    name: 'Dragons',
    absSeriesId: 'ser-1',
    absLibraryId: 'lib-1',
    packingMode: 'Balance',
    excludedItemIds: [],
    status: 'Draft',
    books: setBooks,
    cards,
    withinLimits: true,
    messages: [],
    newBooks: null,
  }
}

const RouterLinkStub = {
  props: ['to'],
  template: '<a :data-to="to"><slot /></a>',
}

function mountPanel(options: { attachTo?: HTMLElement } = {}) {
  return mount(CardPlanPanel, {
    ...options,
    global: { stubs: { 'router-link': RouterLinkStub } },
    props: {
      seriesId: 'ser-1',
      libraryId: 'lib-1',
      seriesBooks: books.map((b) => ({
        id: b.absLibraryItemId,
        title: b.title,
        sequence: String(b.sequence),
      })),
    },
  })
}

describe('CardPlanPanel', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
  })

  it('shows each card with its size against the limit', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 1), card(1, 2, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="card-0"]').text()).toContain('≈ 439 MB of 500 MB')
    expect(wrapper.find('[data-testid="card-1"]').text()).toContain('Book 3')
    useCardSetStore().stopPolling()
  })

  it('toggling the mode re-plans', async () => {
    api.list.mockReturnValue(ok([]))
    api.plan.mockReturnValue(
      ok({
        seriesName: 'Dragons',
        books,
        excludedBooks: [],
        cards: [card(0, 0, 3)],
        withinLimits: true,
        unsplittableBookIds: [],
        messages: [],
      }),
    )

    const wrapper = mountPanel()
    await flushPromises()
    await wrapper.find('[data-testid="mode-Fill"]').trigger('click')
    await flushPromises()

    expect(api.plan).toHaveBeenLastCalledWith(expect.objectContaining({ mode: 'Fill' }))
  })

  it('disables the break next to a card already on Yoto', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(
      ok(saved([card(0, 0, 1, { status: 'Transferred', locked: true }), card(1, 2, 3)])),
    )

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="card-0-status"]').text()).toBe('On Yoto')
    expect(wrapper.find('[data-testid="break-1-earlier"]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('[data-testid="break-1-later"]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('[data-testid="send-cards"]').text()).toBe('Send 1 card')
  })
  it('will not make cards while a book cannot be split', async () => {
    api.list.mockReturnValue(ok([]))
    api.plan.mockReturnValue(
      ok({
        seriesName: 'Dragons',
        books: books.slice(0, 3),
        excludedBooks: [],
        cards: [card(0, 0, 2)],
        withinLimits: true,
        unsplittableBookIds: ['b3'],
        messages: [
          'Book 4 has a chapter longer than one card holds, so it cannot be split; it was left out.',
        ],
      }),
    )

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="make-cards"]').attributes('disabled')).toBeDefined()
    expect(wrapper.find('[data-testid="unsplittable-b3"]').exists()).toBe(true)
    expect(wrapper.get('[data-testid="plan-messages"]').classes()).toContain(
      'text-yoto-orange-dark',
    )
  })

  it('offers to add books new to the series', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(
      ok({
        ...saved([card(0, 0, 3)]),
        newBooks: [{ absLibraryItemId: 'b5', title: 'Book 5', sequence: 5 }],
      }),
    )
    api.refresh.mockReturnValue(ok({ ...saved([card(0, 0, 3)]), newBooks: [] }))

    const wrapper = mountPanel()
    await flushPromises()
    expect(wrapper.find('[data-testid="new-books"]').text()).toContain('#5 Book 5')
    expect(wrapper.get('[data-testid="new-books"] p').classes()).toContain('text-yoto-orange-dark')

    await wrapper.find('[data-testid="add-new-books"]').trigger('click')
    await flushPromises()

    expect(api.refresh).toHaveBeenCalledWith('set-1')
    expect(wrapper.find('[data-testid="new-books"]').exists()).toBe(false)
  })

  it('names each break button and hides its arrow from screen readers', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 1), card(1, 2, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    const earlier = wrapper.find('[data-testid="break-1-earlier"]')
    const later = wrapper.find('[data-testid="break-1-later"]')
    expect(earlier.attributes('aria-label')).toBe(
      'Move the break between card 1 and card 2 one book earlier',
    )
    expect(later.attributes('aria-label')).toBe(
      'Move the break between card 1 and card 2 one book later',
    )
    for (const button of [earlier, later]) {
      const chevron = button.find('svg[data-testid="move-chevron"]')
      expect(chevron.attributes('aria-hidden')).toBe('true')
      expect(chevron.attributes('stroke')).toBe('currentColor')
      expect(chevron.classes()).toEqual(expect.arrayContaining(['h-4', 'w-4']))
      expect(button.text()).not.toMatch(/[◀▶]/)
      expect(button.classes()).toEqual(
        expect.arrayContaining([
          'min-h-11',
          'rounded-lg',
          'border-gray-300',
          'disabled:opacity-50',
        ]),
      )
    }
    expect(wrapper.html()).not.toMatch(/[◀▶]/)
  })

  it('draws the split buttons with chevrons, not arrow characters', async () => {
    const splitBook: CardSetBook = {
      ...books[0]!,
      split: true,
      chapters: [0, 1, 2, 3].map((i) => ({
        index: i,
        title: `Chapter ${i + 1}`,
        durationSeconds: 900,
      })),
    }
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(
      ok(
        saved(
          [
            card(0, 0, 0, {
              partNumber: 1,
              partCount: 2,
              firstChapterIndex: 0,
              lastChapterIndex: 1,
            }),
            card(1, 0, 0, {
              partNumber: 2,
              partCount: 2,
              firstChapterIndex: 2,
              lastChapterIndex: 3,
            }),
          ],
          [splitBook],
        ),
      ),
    )

    const wrapper = mountPanel()
    await flushPromises()

    for (const id of ['split-1-earlier', 'split-1-later']) {
      const button = wrapper.find(`[data-testid="${id}"]`)
      expect(button.find('svg[data-testid="move-chevron"]').attributes('aria-hidden')).toBe('true')
      expect(button.classes()).toContain('border-gray-300')
    }
    expect(wrapper.html()).not.toMatch(/[◀▶]/)
  })

  it('says 1 track for a card with one track, and tracks for more', async () => {
    const one = card(0, 0, 1)
    one.capacity = { ...one.capacity, tracks: 1 }
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([one, card(1, 2, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="card-0-capacity"]').text()).toContain('1 track ·')
    expect(wrapper.find('[data-testid="card-0-capacity"]').text()).not.toContain('1 tracks')
    expect(wrapper.find('[data-testid="card-1-capacity"]').text()).toContain('2 tracks')
  })

  it('shows the saved card title as a 44px field with a pencil', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 1), card(1, 2, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    const input = wrapper.find('[data-testid="card-0-title"]')
    expect(input.attributes('aria-label')).toBe('Card 1 title')
    expect(input.classes()).toContain('min-h-11')
    expect(input.element.parentElement!.className).toContain('border-gray-300')
    expect(wrapper.find('[data-testid="card-0-title-pencil"]').attributes('aria-hidden')).toBe(
      'true',
    )
  })

  it('underlines the focused card title 2px yoto-blue and keeps an outline forced colors can draw', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 1), card(1, 2, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    const input = wrapper.find('[data-testid="card-0-title"]')
    expect(input.classes()).toContain('focus:outline-hidden')
    expect(input.classes()).not.toContain('focus:outline-none')
    // -mb-px takes back the extra pixel of the 2px border, so the card tile keeps its height.
    expect([...input.element.parentElement!.classList]).toEqual(
      expect.arrayContaining([
        'focus-within:border-b-2',
        'focus-within:-mb-px',
        'focus-within:border-yoto-blue',
      ]),
    )
  })

  it('says in words when a card is over the limit', async () => {
    const over = card(1, 2, 3)
    over.capacity = {
      ...over.capacity,
      bytes: 600_000_000,
      withinLimits: false,
      exceedsBytes: true,
    }
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 1), over])))

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="card-0-capacity"]').text()).not.toContain(
      'Over the card limit',
    )
    expect(wrapper.find('[data-testid="card-1-capacity"]').text()).toContain('Over the card limit')
  })

  it('explains why Make is disabled when Yoto is not connected, and links to connect it', async () => {
    api.list.mockReturnValue(ok([]))
    api.plan.mockReturnValue(
      ok({
        seriesName: 'Dragons',
        books,
        excludedBooks: [],
        cards: [card(0, 0, 3)],
        withinLimits: true,
        unsplittableBookIds: [],
        messages: [],
      }),
    )

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="make-cards"]').attributes('disabled')).toBeDefined()
    const hint = wrapper.find('[data-testid="connect-yoto-hint"]')
    expect(hint.text()).toBe('Connect Yoto in Settings to make cards or send books.')
    expect(hint.find('[data-to="/settings"]').exists()).toBe(true)
    expect(hint.attributes('id')).toBe('connect-yoto-hint')
  })

  it('hides the Yoto hint once Yoto is connected', async () => {
    useConnectionStore().status = { yotoConnected: true } as ConnectionStatus
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="connect-yoto-hint"]').exists()).toBe(false)
  })

  it('shows the selected packing mode in words under the switch', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    expect(wrapper.find('[data-testid="mode-description"]').text()).toBe(
      'Balance: Fewest cards, evenly filled',
    )
  })

  it('names each title input by its card number', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 1), card(1, 2, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    const labels = wrapper.findAll('input[aria-label]').map((i) => i.attributes('aria-label'))
    expect(labels).toEqual(['Card 1 title', 'Card 2 title'])
  })

  it.each([
    ['Transferred', 'On Yoto', 'success'],
    ['Queued', 'Queued', 'info'],
    ['Transferring', 'Sending…', 'info'],
    ['Failed', 'Failed', 'danger'],
    ['Draft', 'Not sent', 'neutral'],
  ] as const)('draws a %s card with the shared %s badge', async (status, label, tone) => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 3, { status })])))

    const wrapper = mountPanel()
    await flushPromises()

    const badge = wrapper.find('[data-testid="card-0-status"]')
    expect(badge.text()).toBe(label)
    expect(badge.attributes('data-tone')).toBe(tone)
    expect(badge.classes()).not.toEqual(
      expect.arrayContaining(['bg-green-100', 'bg-blue-100', 'text-blue-700']),
    )
  })

  it('gives the books toggle a 44px target and keeps a disclosure marker', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 3)])))

    const wrapper = mountPanel()
    await flushPromises()

    const summary = wrapper.find('[data-testid="plan-books-toggle"]')
    expect(summary.element.tagName).toBe('SUMMARY')
    expect(summary.classes()).toEqual(expect.arrayContaining(['min-h-11', 'flex', 'items-center']))
    const marker = summary.find('[data-testid="plan-books-marker"]')
    expect(marker.attributes('aria-hidden')).toBe('true')
    expect(marker.classes()).toContain('group-open:rotate-90')
  })

  it('makes each book row 44px tall, and its label toggles the book', async () => {
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([card(0, 0, 3)])))
    api.update.mockReturnValue(ok({ ...saved([card(0, 0, 2)]), excludedItemIds: ['b1'] }))

    const wrapper = mountPanel({ attachTo: document.body })
    await flushPromises()

    const row = wrapper.find('[data-testid="plan-book-b1"]')
    expect(row.classes()).toContain('min-h-11')
    const checkbox = row.find<HTMLInputElement>('input[type="checkbox"]')
    expect(checkbox.attributes('id')).toBe('include-b1')
    expect(checkbox.classes()).toEqual(expect.arrayContaining(['h-5', 'w-5', 'accent-yoto-blue']))
    const label = row.find('label')
    expect(label.attributes('for')).toBe('include-b1')
    expect(label.classes()).toEqual(expect.arrayContaining(['flex-1', 'self-stretch']))
    // The checkbox sits beside the label, not inside a second clickable element.
    expect(checkbox.element.closest('label, button')).toBeNull()

    ;(label.element as HTMLLabelElement).click()
    await flushPromises()

    expect(api.update).toHaveBeenCalledWith('set-1', { excludedItemIds: ['b1'] })
    expect(row.find<HTMLInputElement>('input[type="checkbox"]').element.checked).toBe(false)
    wrapper.unmount()
  })

  it('describes a split book’s parts in words', async () => {
    const chapters = [0, 1, 2, 3].map((index) => ({
      index,
      title: `Chapter ${index + 1}`,
      durationSeconds: 900,
    }))
    const splitBooks = [{ ...books[0]!, split: true, chapters }]
    const part = (index: number, first: number, last: number, partNumber: number) =>
      card(index, 0, 0, {
        firstChapterIndex: first,
        lastChapterIndex: last,
        partNumber,
        partCount: 2,
      })
    api.list.mockReturnValue(ok([{ id: 'set-1' }]))
    api.get.mockReturnValue(ok(saved([part(0, 0, 2, 1), part(1, 3, 3, 2)], splitBooks)))

    const wrapper = mountPanel()
    await flushPromises()

    const bar = wrapper.find('[data-testid="split-bar-b0"]')
    expect(bar.attributes('role')).toBe('img')
    expect(bar.attributes('aria-label')).toBe('Part 1: chapters 1 to 3. Part 2: chapter 4.')
    expect(wrapper.find('[data-testid="split-1-earlier"]').attributes('aria-label')).toBe(
      'Move the split between card 1 and card 2 one chapter earlier',
    )
  })
})
