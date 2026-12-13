import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { cardSetApi, libraryApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import { useLibraryStore } from '@/stores/libraryStore'
import type { AbsLibraryItem, AbsSeriesItem, ConnectionStatus, SeriesCardStatus } from '@/types'
import LibraryView from '@/views/LibraryView.vue'

vi.mock('@/composables/useConfirm', () => ({
  useConfirm: () => ({ confirm: () => Promise.resolve(true) }),
}))

vi.mock('@/services/api', () => ({
  libraryApi: {
    getLibraries: vi.fn(),
    getLibraryItems: vi.fn(),
    getSeries: vi.fn(),
    getCoverUrl: vi.fn(() => ''),
  },
  cardSetApi: { status: vi.fn(), limits: vi.fn() },
  transferApi: { transferBatch: vi.fn() },
  authApi: { getConnectionStatus: vi.fn(), logout: vi.fn() },
}))

const BOOKS = [
  {
    id: 'b1',
    libraryId: 'lib-1',
    media: { metadata: { title: 'Goblet of Fire', authors: [{ name: 'J.K.' }] }, duration: 3600 },
  },
  {
    id: 'b2',
    libraryId: 'lib-1',
    media: { metadata: { title: 'Order of the Phoenix', authors: [] }, duration: 7200 },
  },
] as unknown as AbsLibraryItem[]

const SERIES = [
  { id: 's1', name: 'Harry Potter', books: [{ id: 'b1' }, { id: 'b2' }], totalDuration: 10800 },
] as unknown as AbsSeriesItem[]

const TWO_LIBRARIES = {
  data: [
    { id: 'lib-1', name: 'My Books', mediaType: 'book' },
    { id: 'lib-2', name: 'Kids', mediaType: 'book' },
  ],
}

const FOCUS_OUTLINE = ['focus-visible:outline-2', 'focus-visible:outline-yoto-blue']

const page = <T>(results: T[]) => ({
  data: { results, total: results.length, limit: 100, page: 0 },
})

async function mountLibrary(options: { attachTo?: HTMLElement } = {}) {
  const Blank = { template: '<div />' }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/library', name: 'library', component: Blank },
      { path: '/book/:itemId', name: 'book-detail', component: Blank },
      { path: '/series/:seriesId', name: 'series-detail', component: Blank },
    ],
  })
  await router.push('/library')
  const wrapper = mount(LibraryView, { global: { plugins: [router] }, ...options })
  await flushPromises()
  return { wrapper, router }
}

describe('LibraryView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
    const connection = useConnectionStore()
    connection.userConnectionId = 'c1'
    connection.status = {
      id: 'c1',
      absConnected: true,
      defaultLibraryId: 'lib-1',
    } as ConnectionStatus
    vi.mocked(libraryApi.getLibraries).mockResolvedValue({
      data: [{ id: 'lib-1', name: 'My Books', mediaType: 'book' }],
    } as never)
    vi.mocked(libraryApi.getLibraryItems).mockResolvedValue(page(BOOKS) as never)
    vi.mocked(libraryApi.getSeries).mockResolvedValue(page(SERIES) as never)
    vi.mocked(cardSetApi.status).mockResolvedValue({ data: [] } as never)
    vi.mocked(cardSetApi.limits).mockResolvedValue({ data: null } as never)
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  describe('books', () => {
    it('makes each book card a link to the book, named by its title', async () => {
      const { wrapper, router } = await mountLibrary()

      const card = wrapper.get('[data-testid="book-card-b1"]')
      expect(card.element.tagName).toBe('A')
      expect(card.attributes('href')).toBe('/book/b1')
      expect(card.text()).toContain('Goblet of Fire')
      expect(card.get('img').attributes('alt')).toBe('')
      expect(card.classes()).toContain('focus-visible:outline-2')

      await card.trigger('click')
      await flushPromises()
      expect(router.currentRoute.value.fullPath).toBe('/book/b1')
    })

    it('titles each book card with an h2 at the same size, and spells out chapters', async () => {
      vi.mocked(libraryApi.getLibraryItems).mockResolvedValue(
        page([
          { ...BOOKS[0]!, media: { ...BOOKS[0]!.media!, numChapters: 1 } },
          { ...BOOKS[1]!, media: { ...BOOKS[1]!.media!, numChapters: 12 } },
        ]) as never,
      )
      const { wrapper } = await mountLibrary()

      const card = wrapper.get('[data-testid="book-card-b1"]')
      expect(card.get('h2').text()).toBe('Goblet of Fire')
      expect(card.get('h2').classes()).toContain('text-sm')
      expect(card.text()).toContain('1 chapter')
      expect(card.text()).not.toContain('1 chapters')
      expect(wrapper.get('[data-testid="book-card-b2"]').text()).toContain('12 chapters')
      expect(wrapper.text()).not.toContain('ch.')
      expect(wrapper.find('h3').exists()).toBe(false)
    })

    it('heads the empty books state with an h2', async () => {
      vi.mocked(libraryApi.getLibraryItems).mockResolvedValue(page([]) as never)
      const { wrapper } = await mountLibrary()

      expect(wrapper.get('h2').text()).toBe('No books in this library')
      expect(wrapper.find('h3').exists()).toBe(false)
    })

    it('gives the empty selection tick a gray-500 ring, at least 3:1 on white', async () => {
      const { wrapper } = await mountLibrary()

      await wrapper
        .findAll('button')
        .find((b) => b.text() === 'Select')!
        .trigger('click')
      const tick = wrapper.get('[data-testid="book-card-b1"] span[aria-hidden="true"]')
      expect(tick.classes()).toEqual(expect.arrayContaining(['border-gray-500', 'bg-white/80']))
      expect(tick.classes()).not.toContain('border-gray-300')
    })

    it('keeps a space before "to Yoto" in the batch Transfer button', async () => {
      const { wrapper } = await mountLibrary()

      await wrapper
        .findAll('button')
        .find((b) => b.text() === 'Select')!
        .trigger('click')
      await wrapper.get('[data-testid="book-card-b1"]').trigger('click')

      const transfer = wrapper.get('button[aria-label="Transfer 1 to Yoto"]')
      // The button is a flex box: a plain leading space inside the span would be trimmed.
      // text() trims, and a non-breaking space counts as white space there.
      expect(transfer.element.textContent!.trim()).toBe('Transfer 1\u00a0to Yoto')
      expect(transfer.get('span').element.textContent).toBe('\u00a0to Yoto')
    })

    it('turns the cards into toggle buttons in selection mode', async () => {
      const { wrapper } = await mountLibrary()

      const select = wrapper.findAll('button').find((b) => b.text() === 'Select')!
      await select.trigger('click')

      const card = wrapper.get('[data-testid="book-card-b1"]')
      expect(card.element.tagName).toBe('BUTTON')
      expect(card.attributes('type')).toBe('button')
      expect(card.attributes('aria-pressed')).toBe('false')

      await card.trigger('click')
      expect(wrapper.get('[data-testid="book-card-b1"]').attributes('aria-pressed')).toBe('true')
      expect(wrapper.text()).toContain('1 selected')
    })

    it('names every control', async () => {
      vi.mocked(libraryApi.getLibraries).mockResolvedValue(TWO_LIBRARIES as never)
      const { wrapper } = await mountLibrary()

      expect(wrapper.find('select[aria-label="Library"]').exists()).toBe(true)
      const search = wrapper.get('input[aria-label="Search books"]')
      expect(search.classes()).toContain('placeholder:text-gray-500')
      expect(wrapper.get('label[for="library-sort"]').text()).toBe('Sort by')
      expect(wrapper.find('select#library-sort').exists()).toBe(true)

      // Typing starts the store's 300 ms search debounce. Fake timers keep it from firing during
      // a later test and adding to that test's request count.
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      await search.setValue('goblet')
      const clear = wrapper.get('button[aria-label="Clear search"]')
      expect(clear.get('svg').attributes('aria-hidden')).toBe('true')
    })

    it('names the sort direction button by what pressing it does', async () => {
      const { wrapper } = await mountLibrary()
      const libraryStore = useLibraryStore()
      expect(libraryStore.sortDesc).toBe(false)

      const button = wrapper.get('[data-testid="sort-direction"]')
      expect(button.attributes('aria-label')).toBe('Sort descending')
      expect(button.classes()).toEqual(expect.arrayContaining(['min-h-11', 'min-w-11']))

      await button.trigger('click')

      expect(libraryStore.sortDesc).toBe(true)
      expect(button.attributes('aria-label')).toBe('Sort ascending')
      expect(button.attributes('title')).toBe('Sort ascending')
    })

    it('announces the result count as a status', async () => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      const { wrapper } = await mountLibrary()

      const count = () => wrapper.get('[data-testid="result-count"]')
      expect(count().attributes('role')).toBe('status')
      expect(count().text()).toBe('2 books')

      vi.mocked(libraryApi.getLibraryItems).mockResolvedValue(page([BOOKS[0]!]) as never)
      await wrapper.get('input[aria-label="Search books"]').setValue('goblet')
      vi.advanceTimersByTime(300)
      await flushPromises()

      expect(count().attributes('role')).toBe('status')
      expect(count().text()).toBe('1 book matching "goblet"')
    })

    it('gives the view switch, Clear search and the selects 44px targets', async () => {
      vi.mocked(libraryApi.getLibraries).mockResolvedValue(TWO_LIBRARIES as never)
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      const { wrapper } = await mountLibrary()

      for (const label of ['Books', 'Series']) {
        const button = wrapper.findAll('button').find((b) => b.text() === label)!
        expect(button.classes()).toContain('min-h-11')
      }
      expect(wrapper.get('select[aria-label="Library"]').classes()).toContain('min-h-11')
      expect(wrapper.get('select#library-sort').classes()).toContain('min-h-11')

      await wrapper.get('input[aria-label="Search books"]').setValue('goblet')
      const clear = wrapper.get('button[aria-label="Clear search"]')
      expect(clear.classes()).toEqual(expect.arrayContaining(['min-h-11', 'min-w-11', 'right-0']))
      expect(clear.get('svg').classes()).toEqual(expect.arrayContaining(['h-4', 'w-4']))
    })

    it('shows the library picker only when there is more than one library', async () => {
      const { wrapper } = await mountLibrary()
      expect(wrapper.find('select[aria-label="Library"]').exists()).toBe(false)

      vi.mocked(libraryApi.getLibraries).mockResolvedValue(TWO_LIBRARIES as never)
      setActivePinia(createPinia())
      useConnectionStore().userConnectionId = 'c1'
      const two = await mountLibrary()
      const picker = two.wrapper.get('select[aria-label="Library"]')
      expect(picker.findAll('option').map((o) => o.text())).toEqual(['My Books', 'Kids'])
    })

    it('groups the Books and Series buttons and gives them a focus outline', async () => {
      const { wrapper } = await mountLibrary()

      const group = wrapper.get('[role="group"][aria-label="Show"]')
      const buttons = group.findAll('button')
      expect(buttons.map((b) => b.text())).toEqual(['Books', 'Series'])
      for (const button of buttons)
        expect(button.classes()).toEqual(expect.arrayContaining(FOCUS_OUTLINE))
    })

    it('gives Clear search, the sort direction and the selection controls a focus outline', async () => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      const { wrapper } = await mountLibrary()

      await wrapper.get('input[aria-label="Search books"]').setValue('goblet')
      expect(wrapper.get('button[aria-label="Clear search"]').classes()).toEqual(
        expect.arrayContaining(FOCUS_OUTLINE),
      )
      expect(wrapper.get('[data-testid="sort-direction"]').classes()).toEqual(
        expect.arrayContaining(FOCUS_OUTLINE),
      )

      await wrapper
        .findAll('button')
        .find((b) => b.text() === 'Select')!
        .trigger('click')
      await wrapper.get('[data-testid="book-card-b1"]').trigger('click')
      const cancel = wrapper
        .get('[data-testid="batch-bar"]')
        .findAll('button')
        .find((b) => b.text() === 'Cancel')!
      expect(cancel.classes()).toEqual(expect.arrayContaining(FOCUS_OUTLINE))
    })

    it('says which view is active on the Books and Series buttons', async () => {
      const { wrapper } = await mountLibrary()

      const books = wrapper.findAll('button').find((b) => b.text() === 'Books')!
      const series = wrapper.findAll('button').find((b) => b.text() === 'Series')!
      expect(books.attributes('aria-pressed')).toBe('true')
      expect(series.attributes('aria-pressed')).toBe('false')
    })

    it('shows the spinner with role="status" while loading', async () => {
      vi.mocked(libraryApi.getLibraryItems).mockReturnValue(new Promise(() => {}))
      const { wrapper } = await mountLibrary()

      expect(wrapper.get('[role="status"]').text()).toContain('Loading library…')
    })

    it('shows a failed load inline, keeps the header usable, and loads again on "Try again"', async () => {
      vi.mocked(libraryApi.getLibraries).mockResolvedValue(TWO_LIBRARIES as never)
      vi.mocked(libraryApi.getLibraryItems).mockRejectedValueOnce(new Error('Network Error'))
      const { wrapper } = await mountLibrary()

      const alert = wrapper.get('[data-test="load-error"]')
      expect(alert.attributes('role')).toBe('alert')
      expect(alert.text()).toContain('Could not load books: Network Error')
      expect(wrapper.find('select[aria-label="Library"]').exists()).toBe(true)
      expect(wrapper.find('input[aria-label="Search books"]').exists()).toBe(true)
      expect(wrapper.find('[data-testid="book-card-b1"]').exists()).toBe(false)

      await wrapper.get('[data-test="retry"]').trigger('click')
      await flushPromises()

      expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
      expect(wrapper.find('[data-testid="book-card-b1"]').exists()).toBe(true)
    })

    it('loads the libraries again on "Try again" when they failed first', async () => {
      vi.mocked(libraryApi.getLibraries).mockRejectedValueOnce(new Error('Network Error'))
      const { wrapper } = await mountLibrary()

      expect(wrapper.get('[data-test="load-error"]').text()).toContain(
        'Could not load your libraries',
      )
      expect(libraryApi.getLibraryItems).not.toHaveBeenCalled()

      await wrapper.get('[data-test="retry"]').trigger('click')
      await flushPromises()

      expect(wrapper.find('[data-testid="book-card-b1"]').exists()).toBe(true)
      expect(libraryApi.getLibraryItems).toHaveBeenCalledOnce()
    })

    it('names the books page-size select', async () => {
      vi.mocked(libraryApi.getLibraryItems).mockResolvedValue({
        data: { results: BOOKS, total: 500, limit: 100, page: 0 },
      } as never)
      const { wrapper } = await mountLibrary()

      expect(wrapper.find('select[aria-label="Books per page"]').exists()).toBe(true)
    })

    it('does not use gray-400 text', async () => {
      const { wrapper } = await mountLibrary()

      expect(wrapper.html()).not.toContain('text-gray-400')
    })
  })

  describe('pagination', () => {
    const manyBooks = () =>
      vi.mocked(libraryApi.getLibraryItems).mockResolvedValue({
        data: { results: BOOKS, total: 500, limit: 100, page: 0 },
      } as never)

    const button = (wrapper: Awaited<ReturnType<typeof mountLibrary>>['wrapper'], text: string) =>
      wrapper.findAll('[data-testid="pagination"] button').find((b) => b.text() === text)!

    it('wraps the row, so it fits a 375px screen', async () => {
      manyBooks()
      const { wrapper } = await mountLibrary()

      const row = wrapper.get('[data-testid="pagination"]')
      expect(row.classes()).toEqual(
        expect.arrayContaining(['flex-wrap', 'gap-2', 'justify-center']),
      )
      expect(row.classes()).not.toContain('space-x-2')
    })

    it('moves to the top of the results once the next page has loaded', async () => {
      manyBooks()
      const { wrapper } = await mountLibrary({ attachTo: document.body })
      const results = wrapper.get('[data-testid="library-results"]')
      expect(results.attributes('tabindex')).toBe('-1')
      const scrollIntoView = vi.fn()
      results.element.scrollIntoView = scrollIntoView

      let resolvePage!: (value: unknown) => void
      vi.mocked(libraryApi.getLibraryItems).mockReturnValueOnce(
        new Promise((resolve) => (resolvePage = resolve)) as never,
      )
      await button(wrapper, 'Next').trigger('click')

      // Not before the page is in: the results are still the spinner.
      expect(scrollIntoView).not.toHaveBeenCalled()
      expect(document.activeElement).not.toBe(results.element)

      resolvePage({ data: { results: BOOKS, total: 500, limit: 100, page: 1 } })
      await flushPromises()

      expect(vi.mocked(libraryApi.getLibraryItems).mock.lastCall![1]).toBe(1)
      expect(scrollIntoView).toHaveBeenCalledWith({ block: 'start' })
      expect(document.activeElement).toBe(results.element)
      expect(wrapper.get('[data-testid="pagination"]').text()).toContain('Page 2 of 5')
      wrapper.unmount()
    })

    it('does the same for the series pages', async () => {
      localStorage.setItem('ays:library:viewMode', 'series')
      vi.mocked(libraryApi.getSeries).mockResolvedValue({
        data: { results: SERIES, total: 500, limit: 100, page: 0 },
      } as never)
      const { wrapper } = await mountLibrary({ attachTo: document.body })
      const results = wrapper.get('[data-testid="library-results"]')
      results.element.scrollIntoView = vi.fn()

      await button(wrapper, 'Next').trigger('click')
      await flushPromises()

      expect(vi.mocked(libraryApi.getSeries).mock.lastCall![1]).toBe(1)
      expect(document.activeElement).toBe(results.element)
      wrapper.unmount()
    })
  })

  describe('requests', () => {
    beforeEach(() => {
      vi.mocked(libraryApi.getLibraries).mockResolvedValue({
        data: [
          { id: 'lib-1', name: 'My Books', mediaType: 'book' },
          { id: 'lib-2', name: 'Other Books', mediaType: 'book' },
        ],
      } as never)
    })

    it('loads the books once on the first visit', async () => {
      await mountLibrary()

      expect(libraryApi.getLibraryItems).toHaveBeenCalledOnce()
      expect(libraryApi.getSeries).not.toHaveBeenCalled()
    })

    it('loads the series once on the first visit in series view', async () => {
      localStorage.setItem('ays:library:viewMode', 'series')
      await mountLibrary()

      expect(libraryApi.getSeries).toHaveBeenCalledOnce()
      expect(libraryApi.getLibraryItems).not.toHaveBeenCalled()
    })

    it('loads the books once when coming back with a library already picked', async () => {
      const { wrapper } = await mountLibrary()
      wrapper.unmount()
      vi.mocked(libraryApi.getLibraryItems).mockClear()

      await mountLibrary()

      expect(libraryApi.getLibraryItems).toHaveBeenCalledOnce()
    })

    it('loads once for a library change, a view change and a page change', async () => {
      vi.mocked(libraryApi.getLibraryItems).mockResolvedValue({
        data: { results: BOOKS, total: 500, limit: 100, page: 0 },
      } as never)
      const { wrapper } = await mountLibrary()
      vi.mocked(libraryApi.getLibraryItems).mockClear()

      await wrapper.get('select[aria-label="Library"]').setValue('lib-2')
      await flushPromises()
      expect(libraryApi.getLibraryItems).toHaveBeenCalledOnce()
      expect(vi.mocked(libraryApi.getLibraryItems).mock.calls[0]![0]).toBe('lib-2')

      vi.mocked(libraryApi.getLibraryItems).mockClear()
      await wrapper
        .findAll('button')
        .find((b) => b.text() === 'Next')!
        .trigger('click')
      await flushPromises()
      expect(libraryApi.getLibraryItems).toHaveBeenCalledOnce()

      await wrapper
        .findAll('button')
        .find((b) => b.text() === 'Series')!
        .trigger('click')
      await flushPromises()
      expect(libraryApi.getSeries).toHaveBeenCalledOnce()
    })

    it('loads once for a library change while a search is active', async () => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      const { wrapper } = await mountLibrary()
      await wrapper.get('input[aria-label="Search books"]').setValue('goblet')
      vi.advanceTimersByTime(300)
      await flushPromises()
      vi.mocked(libraryApi.getLibraryItems).mockClear()

      await wrapper.get('select[aria-label="Library"]').setValue('lib-2')
      vi.advanceTimersByTime(300)
      await flushPromises()

      expect(libraryApi.getLibraryItems).toHaveBeenCalledOnce()
      const [libraryId, , , , search] = vi.mocked(libraryApi.getLibraryItems).mock.calls[0]!
      expect(libraryId).toBe('lib-2')
      expect(search).toBeUndefined()
    })

    it('loads once for a library change while a search is still waiting to run', async () => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      const { wrapper } = await mountLibrary()
      vi.mocked(libraryApi.getLibraryItems).mockClear()

      await wrapper.get('input[aria-label="Search books"]').setValue('goblet')
      await wrapper.get('select[aria-label="Library"]').setValue('lib-2')
      vi.advanceTimersByTime(300)
      await flushPromises()

      expect(libraryApi.getLibraryItems).toHaveBeenCalledOnce()
      expect(vi.mocked(libraryApi.getLibraryItems).mock.calls[0]![0]).toBe('lib-2')
    })

    it('asks the API not to toast a failed load, because the page shows its own error', async () => {
      await mountLibrary()

      expect(libraryApi.getLibraries).toHaveBeenCalledWith({ silentErrors: true })
      expect(vi.mocked(libraryApi.getLibraryItems).mock.calls[0]!.at(-1)).toEqual({
        silentErrors: true,
      })
    })
  })

  describe('series', () => {
    beforeEach(() => {
      localStorage.setItem('ays:library:viewMode', 'series')
    })

    it('makes each series card a link that keeps the library, with decorative covers', async () => {
      const { wrapper } = await mountLibrary()

      const card = wrapper.get('[data-testid="series-card-s1"]')
      expect(card.element.tagName).toBe('A')
      expect(card.attributes('href')).toBe('/series/s1?libraryId=lib-1')
      expect(card.findAll('img').every((img) => img.attributes('alt') === '')).toBe(true)
      expect(card.find('.text-\\[11px\\]').exists()).toBe(false)
    })

    it('shows a message and a reset when the series filter matches nothing', async () => {
      vi.mocked(cardSetApi.status).mockResolvedValue({
        data: [
          {
            absSeriesId: 's1',
            cardSetId: 'cs1',
            cardCount: 1,
            sentCount: 1,
            sending: false,
            status: 'Complete',
            knownBookIds: ['b1', 'b2'],
          } as unknown as SeriesCardStatus,
        ],
      } as never)
      const { wrapper } = await mountLibrary()

      await wrapper.get('[data-testid="series-filter-not-on-cards"]').trigger('click')

      const empty = wrapper.get('[data-testid="series-filter-empty"]')
      expect(empty.text()).toContain('No series on this page match this filter.')

      await empty.get('button').trigger('click')

      expect(wrapper.find('[data-testid="series-filter-empty"]').exists()).toBe(false)
      expect(wrapper.get('[data-testid="series-filter-all"]').attributes('aria-pressed')).toBe(
        'true',
      )
      expect(wrapper.find('[data-testid="series-card-s1"]').exists()).toBe(true)
    })

    it('shows a failed series load inline and loads again on "Try again"', async () => {
      vi.mocked(libraryApi.getSeries).mockRejectedValueOnce(new Error('Network Error'))
      const { wrapper } = await mountLibrary()

      expect(wrapper.get('[data-test="load-error"]').text()).toContain('Could not load series')

      await wrapper.get('[data-test="retry"]').trigger('click')
      await flushPromises()

      expect(wrapper.find('[data-testid="series-card-s1"]').exists()).toBe(true)
    })

    it('draws the badges with the shared StatusBadge tones', async () => {
      vi.mocked(cardSetApi.status).mockResolvedValue({
        data: [
          {
            absSeriesId: 's1',
            cardSetId: 'cs1',
            cardCount: 1,
            sentCount: 1,
            sending: false,
            status: 'Complete',
            knownBookIds: ['b1'],
          } as unknown as SeriesCardStatus,
        ],
      } as never)
      const { wrapper } = await mountLibrary()

      const badges = wrapper.get('[data-testid="series-badges-s1"]').findAll('span')
      expect(badges.map((b) => [b.text(), b.attributes('data-tone')])).toEqual([
        ['On 1 card', 'success'],
        ['1 new book', 'warning'],
      ])
      expect(wrapper.html()).not.toMatch(/bg-(red|blue|green)-100/)
    })

    it('gives the filter pills 44px and keeps reduced motion still', async () => {
      const { wrapper } = await mountLibrary()

      expect(wrapper.get('[data-testid="series-filter-all"]').classes()).toContain('min-h-11')
      expect(wrapper.get('[data-testid="series-filter-all"]').classes()).toEqual(
        expect.arrayContaining(FOCUS_OUTLINE),
      )
      expect(wrapper.get('[data-testid="series-card-s1"]').classes()).toContain(
        'motion-reduce:transform-none',
      )
    })

    it('titles each series card with an h2, not an h3, at the same size', async () => {
      const { wrapper } = await mountLibrary()

      const title = wrapper.get('[data-testid="series-card-s1"] h2')
      expect(title.text()).toBe('Harry Potter')
      expect(title.classes()).toContain('text-sm')
      expect(wrapper.find('h3').exists()).toBe(false)
    })

    it('heads the empty series state with an h2', async () => {
      vi.mocked(libraryApi.getSeries).mockResolvedValue(page([]) as never)
      const { wrapper } = await mountLibrary()

      expect(wrapper.get('h2').text()).toBe('No series found')
      expect(wrapper.find('h3').exists()).toBe(false)
    })

    it('names the series page-size select', async () => {
      vi.mocked(libraryApi.getSeries).mockResolvedValue({
        data: { results: SERIES, total: 500, limit: 100, page: 0 },
      } as never)
      const { wrapper } = await mountLibrary()

      expect(wrapper.find('select[aria-label="Series per page"]').exists()).toBe(true)
    })
  })
})
