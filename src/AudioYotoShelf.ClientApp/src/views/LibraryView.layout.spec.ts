import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { cardSetApi, libraryApi, transferApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import type { AbsLibraryItem, ConnectionStatus } from '@/types'
import LibraryView from '@/views/LibraryView.vue'

// The card and list layouts of Books view. The rest of LibraryView is in LibraryView.spec.ts.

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
    media: {
      metadata: { title: 'Goblet of Fire', authors: [{ name: 'J.K.' }], series: [] },
      duration: 3600,
      numChapters: 37,
    },
  },
  {
    id: 'b2',
    libraryId: 'lib-1',
    media: {
      metadata: { title: 'Order of the Phoenix', authors: [], series: [] },
      duration: 7200,
      numChapters: 38,
    },
  },
] as unknown as AbsLibraryItem[]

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

const button = (wrapper: Awaited<ReturnType<typeof mountLibrary>>['wrapper'], text: string) =>
  wrapper.findAll('button').find((b) => b.text() === text)!

describe('LibraryView book layouts', () => {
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
    vi.mocked(libraryApi.getLibraryItems).mockResolvedValue({
      data: { results: BOOKS, total: BOOKS.length, limit: 100, page: 0 },
    } as never)
    vi.mocked(libraryApi.getSeries).mockResolvedValue({
      data: { results: [], total: 0, limit: 100, page: 0 },
    } as never)
    vi.mocked(cardSetApi.status).mockResolvedValue({ data: [] } as never)
    vi.mocked(cardSetApi.limits).mockResolvedValue({ data: null } as never)
    vi.mocked(transferApi.transferBatch).mockResolvedValue({ data: { queued: 2 } } as never)
  })

  it('opens in Cards and switches to a list of rows', async () => {
    const { wrapper } = await mountLibrary()
    expect(wrapper.find('[data-testid="book-card-b1"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="book-row-b1"]').exists()).toBe(false)

    await wrapper.get('button[aria-label="List view"]').trigger('click')

    expect(wrapper.find('[data-testid="book-card-b1"]').exists()).toBe(false)
    const list = wrapper.get('ul[aria-label="Books"]')
    expect(list.findAll('li')).toHaveLength(2)
    expect(list.get('[data-testid="book-row-b1"]').attributes('href')).toBe('/book/b1')
  })

  it('reopens in the layout chosen last time', async () => {
    localStorage.setItem('ays:library:bookLayout', 'list')
    const { wrapper } = await mountLibrary()

    expect(wrapper.find('[data-testid="book-row-b1"]').exists()).toBe(true)
    expect(wrapper.get('button[aria-label="List view"]').attributes('aria-pressed')).toBe('true')
  })

  it('shows the layout switch only in Books view', async () => {
    const { wrapper } = await mountLibrary()
    expect(wrapper.find('button[aria-label="Card view"]').exists()).toBe(true)

    await button(wrapper, 'Series').trigger('click')
    await flushPromises()

    expect(wrapper.find('button[aria-label="Card view"]').exists()).toBe(false)
    expect(wrapper.find('button[aria-label="List view"]').exists()).toBe(false)
  })

  it('selects rows, Selects All and transfers the batch in List layout', async () => {
    localStorage.setItem('ays:library:bookLayout', 'list')
    const { wrapper } = await mountLibrary()

    await button(wrapper, 'Select').trigger('click')
    const row = wrapper.get('[data-testid="book-row-b1"]')
    expect(row.element.tagName).toBe('BUTTON')
    expect(row.attributes('aria-pressed')).toBe('false')

    await row.trigger('click')
    expect(wrapper.get('[data-testid="book-row-b1"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.text()).toContain('1 selected')

    await button(wrapper, 'Select All').trigger('click')
    expect(wrapper.get('[data-testid="book-row-b2"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.text()).toContain('2 selected')

    const transfer = wrapper.get('button[aria-label="Transfer 2 to Yoto"]')
    expect(transfer.classes()).toEqual(expect.arrayContaining(['min-h-11', 'whitespace-nowrap']))
    expect(transfer.get('span').classes()).toEqual(['hidden', 'sm:inline'])
    await transfer.trigger('click')
    await flushPromises()
    expect(transferApi.transferBatch).toHaveBeenCalledWith({ absLibraryItemIds: ['b1', 'b2'] })
  })

  it('keeps the selection when the layout changes', async () => {
    const { wrapper } = await mountLibrary()
    await button(wrapper, 'Select').trigger('click')
    await wrapper.get('[data-testid="book-card-b2"]').trigger('click')

    await wrapper.get('button[aria-label="List view"]').trigger('click')

    expect(wrapper.get('[data-testid="book-row-b2"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.text()).toContain('1 selected')
  })

  it('shows the same empty state in List layout', async () => {
    localStorage.setItem('ays:library:bookLayout', 'list')
    vi.mocked(libraryApi.getLibraryItems).mockResolvedValue({
      data: { results: [], total: 0, limit: 100, page: 0 },
    } as never)
    const { wrapper } = await mountLibrary()

    expect(wrapper.text()).toContain('No books in this library')
    expect(wrapper.find('ul[aria-label="Books"]').exists()).toBe(false)
  })

  it('shows the same error state in List layout', async () => {
    localStorage.setItem('ays:library:bookLayout', 'list')
    vi.mocked(libraryApi.getLibraryItems).mockRejectedValueOnce(new Error('Network Error'))
    const { wrapper } = await mountLibrary()

    expect(wrapper.get('[data-test="load-error"]').text()).toContain('Could not load books')
    expect(wrapper.find('ul[aria-label="Books"]').exists()).toBe(false)
  })

  it('does not use gray-400 text in List layout', async () => {
    localStorage.setItem('ays:library:bookLayout', 'list')
    const { wrapper } = await mountLibrary()

    expect(wrapper.html()).not.toContain('text-gray-400')
  })
})
