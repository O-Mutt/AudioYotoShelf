import { flushPromises, mount } from '@vue/test-utils'
import { AxiosError, AxiosHeaders } from 'axios'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { libraryApi, transferApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import type { AbsSeriesItem, ConnectionStatus } from '@/types'
import SeriesDetailView from '@/views/SeriesDetailView.vue'

vi.mock('@/services/api', () => ({
  libraryApi: { getSeriesDetail: vi.fn(), getCoverUrl: vi.fn(() => '') },
  transferApi: { transferSeries: vi.fn() },
  authApi: { getConnectionStatus: vi.fn(), logout: vi.fn() },
}))

const QUEUED =
  'Series transfer queued. A book larger than one Yoto card is not sent; it shows on the ' +
  'Transfers page as failed, with the reason.'

const HARRY_POTTER = {
  id: 's1',
  name: 'Harry Potter',
  description: null,
  books: [
    {
      id: 'b1',
      sequence: '1',
      media: {
        metadata: { title: "Philosopher's Stone", authors: [{ name: 'J.K.' }] },
        duration: 30000,
        numChapters: 17,
      },
    },
  ],
  totalDuration: 30000,
} as unknown as AbsSeriesItem

async function mountSeries() {
  const Blank = { template: '<div />' }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/library', name: 'library', component: Blank },
      { path: '/settings', name: 'settings', component: Blank },
      { path: '/book/:itemId', name: 'book-detail', component: Blank },
      { path: '/series/:seriesId', name: 'series-detail', component: Blank },
    ],
  })
  await router.push('/series/s1')
  const wrapper = mount(SeriesDetailView, {
    props: { seriesId: 's1', libraryId: 'lib-1' },
    global: {
      plugins: [router],
      stubs: { CardPlanPanel: { template: '<div><slot name="secondary-actions" /></div>' } },
    },
  })
  await flushPromises()
  return { wrapper, router }
}

function httpError(status: number) {
  return new AxiosError(
    `Request failed with status code ${status}`,
    'ERR_BAD_REQUEST',
    undefined,
    null,
    {
      status,
      statusText: '',
      headers: {},
      config: { headers: new AxiosHeaders() },
      data: {},
    },
  )
}

describe('SeriesDetailView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    const connection = useConnectionStore()
    connection.userConnectionId = 'c1'
    connection.status = { id: 'c1', yotoConnected: true, absConnected: true } as ConnectionStatus
  })

  it('shows what the server says after "One card per book" is queued', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({
      data: {
        id: 's1',
        name: 'Harry Potter',
        description: null,
        books: [],
        totalDuration: 0,
      } as AbsSeriesItem,
    } as never)
    vi.mocked(transferApi.transferSeries).mockResolvedValue({
      data: { jobId: 'job-1', message: QUEUED },
    } as never)
    const { wrapper } = await mountSeries()

    await wrapper.find('button.btn-secondary').trigger('click')
    await flushPromises()

    const message = wrapper.get('[data-test="transfer-message"]')
    expect(message.text()).toBe(QUEUED)
    expect(message.attributes('role')).toBe('status')
    expect(message.classes()).toContain('text-yoto-green-dark')
  })

  it('announces a failed "One card per book" as an alert', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    vi.mocked(transferApi.transferSeries).mockRejectedValue(new Error('Yoto is down'))
    const { wrapper } = await mountSeries()

    await wrapper.find('button.btn-secondary').trigger('click')
    await flushPromises()

    const message = wrapper.get('[data-test="transfer-message"]')
    expect(message.text()).toBe('Could not queue the series: Yoto is down')
    expect(message.attributes('role')).toBe('alert')
    expect(message.classes()).toContain('text-yoto-red')
  })

  it('points a disabled "One card per book" at the card plan\'s Yoto hint', async () => {
    useConnectionStore().status = { id: 'c1', yotoConnected: false, absConnected: true } as never
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    const { wrapper } = await mountSeries()

    const button = wrapper.get('button.btn-secondary')
    expect(button.attributes('disabled')).toBeDefined()
    expect(button.classes()).not.toContain('min-h-11')
    // The card plan panel shows the one hint, with id connect-yoto-hint and a link to Settings.
    expect(button.attributes('aria-describedby')).toBe('connect-yoto-hint')
    expect(wrapper.find('[data-test="yoto-hint"]').exists()).toBe(false)
  })

  it('enables "One card per book" with no hint reference when Yoto is connected', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    const { wrapper } = await mountSeries()

    const button = wrapper.get('button.btn-secondary')
    expect(button.attributes('disabled')).toBeUndefined()
    expect(button.attributes('aria-describedby')).toBeUndefined()
  })

  it('writes "1 chapter" in the singular, "Unknown title" for a missing title, and a gray cover', async () => {
    const one = structuredClone(HARRY_POTTER)
    one.books[0]!.media!.numChapters = 1
    one.books.push({ id: 'b2', sequence: '2', media: null } as never)
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: one } as never)
    const { wrapper } = await mountSeries()

    const row = wrapper.get('[data-testid="series-book-b1"]')
    expect(row.text()).toContain('1 chapter')
    expect(row.text()).not.toContain('1 chapters')
    expect(row.get('img').classes()).toContain('bg-gray-100')
    expect(wrapper.get('[data-testid="series-book-b2"]').text()).toContain('Unknown title')
  })

  it('makes each book a link to the book, and writes "1 book" in the singular', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    const { wrapper, router } = await mountSeries()

    expect(wrapper.text()).toContain('1 book ·')
    const row = wrapper.get('[data-testid="series-book-b1"]')
    expect(row.element.tagName).toBe('A')
    expect(row.attributes('href')).toBe('/book/b1')
    expect(row.get('img').attributes('alt')).toBe('')
    expect(row.get('svg').attributes('aria-hidden')).toBe('true')
    expect(row.classes()).toContain('focus-visible:outline-2')
    expect(row.text()).toContain('#1')
    expect(row.find('.text-yoto-blue-dark').text()).toBe('#1')

    await row.trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.fullPath).toBe('/book/b1')
  })

  it('reads name, description, card plan, then the books', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({
      data: { ...HARRY_POTTER, description: 'A boy finds out he is a wizard.' },
    } as never)
    const { wrapper } = await mountSeries()

    const html = wrapper.html()
    const order = [
      html.indexOf('<h1'),
      html.indexOf('data-test="series-description"'),
      html.indexOf('One card per book'),
      html.indexOf('data-testid="series-book-b1"'),
    ]
    expect(order.every((i) => i >= 0)).toBe(true)
    expect([...order].sort((a, b) => a - b)).toEqual(order)
  })

  it('says "Queueing…" while "One card per book" is on its way', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    vi.mocked(transferApi.transferSeries).mockReturnValue(new Promise(() => {}))
    const { wrapper } = await mountSeries()

    await wrapper.find('button.btn-secondary').trigger('click')

    expect(wrapper.find('button.btn-secondary').text()).toBe('Queueing…')
  })

  it('links back to the Library', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    const { wrapper } = await mountSeries()

    const back = wrapper.get('[data-test="back-to-library"]')
    expect(back.attributes('href')).toBe('/library')
    expect(back.text()).toContain('Back to Library')
    expect(back.classes()).toEqual(
      expect.arrayContaining([
        'focus-visible:outline-2',
        'focus-visible:outline-yoto-blue',
        'rounded',
      ]),
    )
  })

  it('shows the shared spinner with role="status" while loading', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockReturnValue(new Promise(() => {}))
    const { wrapper } = await mountSeries()

    expect(wrapper.get('[role="status"]').text()).toContain('Loading series…')
  })

  it('stops loading when there is no session', async () => {
    useConnectionStore().userConnectionId = null
    const { wrapper } = await mountSeries()

    expect(wrapper.find('[role="status"]').exists()).toBe(false)
    expect(wrapper.get('[data-test="load-error"]').text()).toContain(
      'Connect to Audiobookshelf to see this series.',
    )
    expect(libraryApi.getSeriesDetail).not.toHaveBeenCalled()
  })

  it('says "Series not found" with a way back when the server has no such series', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockRejectedValue(httpError(404))
    const { wrapper } = await mountSeries()

    const notFound = wrapper.get('[data-test="series-not-found"]')
    expect(notFound.text()).toContain('Series not found')
    expect(notFound.get('a').attributes('href')).toBe('/library')
  })

  it('shows a failed load inline and loads again on "Try again"', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockRejectedValueOnce(httpError(502))
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValueOnce({ data: HARRY_POTTER } as never)
    const { wrapper } = await mountSeries()

    const alert = wrapper.get('[data-test="load-error"]')
    expect(alert.attributes('role')).toBe('alert')
    expect(alert.text()).toContain('Could not load this series')

    await wrapper.get('[data-test="retry"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
    expect(wrapper.get('h1').text()).toBe('Harry Potter')
  })

  it('asks the API not to toast a failed load, because the page shows its own error', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    await mountSeries()

    expect(vi.mocked(libraryApi.getSeriesDetail).mock.calls[0]!.at(-1)).toEqual({
      silentErrors: true,
    })
  })

  it('does not use gray-400 text', async () => {
    vi.mocked(libraryApi.getSeriesDetail).mockResolvedValue({ data: HARRY_POTTER } as never)
    const { wrapper } = await mountSeries()

    expect(wrapper.html()).not.toContain('text-gray-400')
  })
})
