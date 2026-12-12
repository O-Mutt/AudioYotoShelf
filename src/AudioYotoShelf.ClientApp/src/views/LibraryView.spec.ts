import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { cardSetApi, libraryApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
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

const page = <T>(results: T[]) => ({
  data: { results, total: results.length, limit: 100, page: 0 },
})

async function mountLibrary() {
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
  const wrapper = mount(LibraryView, { global: { plugins: [router] } })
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
      const { wrapper } = await mountLibrary()

      expect(wrapper.find('select[aria-label="Library"]').exists()).toBe(true)
      const search = wrapper.get('input[aria-label="Search books"]')
      expect(search.classes()).toContain('placeholder:text-gray-500')
      expect(wrapper.get('label[for="library-sort"]').text()).toBe('Sort by')
      expect(wrapper.find('select#library-sort').exists()).toBe(true)
      expect(wrapper.find('button[aria-label="Sort ascending"]').exists()).toBe(true)

      // Typing starts the store's 300 ms search debounce. Fake timers keep it from firing during
      // a later test and adding to that test's request count.
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
      await search.setValue('goblet')
      const clear = wrapper.get('button[aria-label="Clear search"]')
      expect(clear.get('svg').attributes('aria-hidden')).toBe('true')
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

      expect(wrapper.get('[role="status"]').text()).toContain('Loading library...')
    })

    it('shows a failed load inline, keeps the header usable, and loads again on "Try again"', async () => {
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

    it('names the series page-size select', async () => {
      vi.mocked(libraryApi.getSeries).mockResolvedValue({
        data: { results: SERIES, total: 500, limit: 100, page: 0 },
      } as never)
      const { wrapper } = await mountLibrary()

      expect(wrapper.find('select[aria-label="Series per page"]').exists()).toBe(true)
    })
  })
})
