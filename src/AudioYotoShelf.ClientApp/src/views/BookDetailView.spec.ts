import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { AxiosError, AxiosHeaders } from 'axios'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter, createWebHistory } from 'vue-router'
import { libraryApi, transferApi } from '@/services/api'
import { useToast } from '@/composables/useToast'
import { useConnectionStore } from '@/stores/connectionStore'
import type { BookDetailResponse, ConnectionStatus, TransferProgressUpdate } from '@/types'
import BookDetailView from '@/views/BookDetailView.vue'

// The progress map is shared, so a page left mounted by one test would react to the next test's pushes.
enableAutoUnmount(afterEach)

const signalR = vi.hoisted(() => ({
  updates: new Map<string, unknown>(),
  // The reactive view of updates, so a test can push one after the page has mounted.
  progress: null as unknown as { value: Map<string, unknown> },
  joinTransfer: vi.fn(() => Promise.resolve()),
  leaveTransfer: vi.fn(() => Promise.resolve()),
}))

vi.mock('@/composables/useSignalR', async () => {
  const { ref } = await import('vue')
  signalR.progress = ref(signalR.updates)
  return {
    useSignalR: () => ({
      progressUpdates: signalR.progress,
      connect: vi.fn(() => Promise.resolve()),
      joinTransfer: signalR.joinTransfer,
      leaveTransfer: signalR.leaveTransfer,
    }),
  }
})

vi.mock('@/composables/useConfirm', () => ({
  useConfirm: () => ({ confirm: () => Promise.resolve(true) }),
}))

vi.mock('@/services/api', () => ({
  libraryApi: { getBookDetail: vi.fn(), getCoverUrl: vi.fn(() => '') },
  transferApi: { transferBook: vi.fn() },
  authApi: { getConnectionStatus: vi.fn(), logout: vi.fn() },
}))

const REFUSAL =
  '"Goblet of Fire" is larger than one Yoto card, so it was not sent. Estimated size 868MB exceeds ' +
  'the limit of 500MB. It is in the series "Harry Potter": the card plan on that series page can ' +
  'split it across cards. "Send anyway" on the book page tries it as one card, which Yoto may ' +
  'refuse or not play to the end.'

function conflict(data: object) {
  return new AxiosError('Request failed with status code 409', 'ERR_BAD_REQUEST', undefined, null, {
    status: 409,
    statusText: 'Conflict',
    headers: {},
    config: { headers: new AxiosHeaders() },
    data,
  })
}

const tooBig = () => conflict({ message: REFUSAL, capacity: { withinLimits: false } })

function bookDetail(overrides: Partial<BookDetailResponse> = {}): BookDetailResponse {
  return {
    item: {
      id: 'item-1',
      libraryId: 'lib-1',
      media: {
        metadata: {
          title: 'Goblet of Fire',
          series: [{ id: 'hp', name: 'Harry Potter', sequence: '4' }],
        },
        duration: 72000,
        chapters: [{ id: 0, title: 'The Riddle House', start: 0, end: 600 }],
      },
    },
    ageSuggestion: null,
    existingTransfer: null,
    trackSplits: [],
    ...overrides,
  } as unknown as BookDetailResponse
}

const AGE_SUGGESTION = {
  suggestedMinAge: 8,
  suggestedMaxAge: 12,
  reason: 'Middle grade',
  signals: [],
}

async function mountView() {
  const Blank = { template: '<div />' }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/library', name: 'library', component: Blank },
      { path: '/setup', name: 'setup', component: Blank },
      { path: '/book/:itemId', name: 'book-detail', component: Blank },
      { path: '/series/:seriesId', name: 'series-detail', component: Blank },
    ],
  })
  await router.push('/book/item-1')
  const wrapper = mount(BookDetailView, {
    props: { itemId: 'item-1' },
    global: { plugins: [router] },
  })
  await flushPromises()
  return wrapper
}

async function mountBook(detail: BookDetailResponse = bookDetail()) {
  vi.mocked(libraryApi.getBookDetail).mockResolvedValue({ data: detail } as never)
  return mountView()
}

/** Mounts the page after visiting `from` in a web history, as the browser would. */
async function mountAfter(from: string | null) {
  window.history.replaceState(null, '', '/')
  vi.mocked(libraryApi.getBookDetail).mockResolvedValue({ data: bookDetail() } as never)
  const Blank = { template: '<div />' }
  const router = createRouter({
    history: createWebHistory(),
    routes: [
      { path: '/', component: Blank },
      { path: '/library', name: 'library', component: Blank },
      { path: '/setup', name: 'setup', component: Blank },
      { path: '/book/:itemId', name: 'book-detail', component: Blank },
      { path: '/series/:seriesId', name: 'series-detail', component: Blank },
    ],
  })
  await router.push(from ?? '/book/item-1')
  if (from) await router.push('/book/item-1')
  const wrapper = mount(BookDetailView, {
    props: { itemId: 'item-1' },
    global: { plugins: [router] },
  })
  await flushPromises()
  return { wrapper, router }
}

describe('BookDetailView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    const connection = useConnectionStore()
    connection.userConnectionId = 'c1'
    connection.status = { id: 'c1', yotoConnected: true, absConnected: true } as ConnectionStatus
    signalR.updates.clear()
  })

  it('shows why the server refused a book that is larger than one card, and keeps it on screen', async () => {
    vi.mocked(transferApi.transferBook).mockRejectedValue(tooBig())
    const wrapper = await mountBook()

    await wrapper.find('button.btn-primary').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test="transfer-refusal-message"]').text()).toBe(REFUSAL)
    expect(wrapper.find('[data-test="send-anyway"]').exists()).toBe(true)
  })

  it('sends the book anyway, as one card, when asked', async () => {
    vi.mocked(transferApi.transferBook).mockRejectedValueOnce(tooBig())
    vi.mocked(transferApi.transferBook).mockResolvedValueOnce({ data: {} } as never)
    const wrapper = await mountBook()

    await wrapper.find('button.btn-primary').trigger('click')
    await flushPromises()
    await wrapper.find('[data-test="send-anyway"]').trigger('click')
    await flushPromises()

    expect(vi.mocked(transferApi.transferBook).mock.calls[0]![0].allowOversized).toBeUndefined()
    expect(vi.mocked(transferApi.transferBook).mock.calls[1]![0].allowOversized).toBe(true)
    expect(wrapper.find('[data-test="transfer-refusal"]').exists()).toBe(false)
  })

  it('keeps other conflicts, like a transfer already running, in a toast', async () => {
    vi.mocked(transferApi.transferBook).mockRejectedValue(
      conflict({ message: 'A transfer is already in progress for this book' }),
    )
    const wrapper = await mountBook()

    await wrapper.find('button.btn-primary').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test="transfer-refusal"]').exists()).toBe(false)
    expect(useToast().toasts.value.map((t) => t.message)).toContain(
      'Transfer failed: A transfer is already in progress for this book',
    )
  })

  it('shows a failed load inline and loads the book again on "Try again"', async () => {
    vi.mocked(libraryApi.getBookDetail).mockRejectedValueOnce(new Error('Network Error'))
    vi.mocked(libraryApi.getBookDetail).mockResolvedValueOnce({ data: bookDetail() } as never)
    const wrapper = await mountView()

    const alert = wrapper.get('[data-test="load-error"]')
    expect(alert.attributes('role')).toBe('alert')
    expect(alert.text()).toContain('Could not load this book: Network Error')
    expect(wrapper.find('[data-test="back-to-library"]').exists()).toBe(true)

    await wrapper.get('[data-test="retry"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
    expect(wrapper.find('h1').text()).toBe('Goblet of Fire')
  })

  it('shows the shared spinner with role="status" while loading', async () => {
    vi.mocked(libraryApi.getBookDetail).mockReturnValue(new Promise(() => {}))
    const wrapper = await mountView()

    expect(wrapper.get('[role="status"]').text()).toContain('Loading book…')
  })

  it('links back to the Library and to each series the book is in', async () => {
    const wrapper = await mountBook()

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
    expect(wrapper.get('[data-test="series-chip-hp"]').attributes('href')).toBe(
      '/series/hp?libraryId=lib-1',
    )
    // yoto-blue on its own 10% tint is about 4.1:1; the dark shade reaches 5.5:1.
    expect(wrapper.get('[data-test="series-chip-hp"]').classes()).toContain('text-yoto-blue-dark')
  })

  describe('back link', () => {
    it('goes back to the series the book was opened from, by its name', async () => {
      const { wrapper, router } = await mountAfter('/series/hp?libraryId=lib-1')

      const back = wrapper.get('[data-test="back-to-library"]')
      expect(back.text()).toBe('← Back to Harry Potter')
      expect(back.attributes('href')).toBe('/series/hp?libraryId=lib-1')
      expect(back.classes()).toContain('min-h-11')

      await back.trigger('click')
      await flushPromises()
      expect(router.currentRoute.value.fullPath).toBe('/series/hp?libraryId=lib-1')
    })

    it('says "Back to series" for a series the book does not name', async () => {
      const { wrapper } = await mountAfter('/series/other')

      const back = wrapper.get('[data-test="back-to-library"]')
      expect(back.text()).toBe('← Back to series')
      expect(back.attributes('href')).toBe('/series/other')
    })

    it('goes back to the Library when the book was opened from the Library', async () => {
      const { wrapper } = await mountAfter('/library')

      const back = wrapper.get('[data-test="back-to-library"]')
      expect(back.text()).toBe('← Back to Library')
      expect(back.attributes('href')).toBe('/library')
    })

    it('goes back to the Library on a direct load', async () => {
      const { wrapper } = await mountAfter(null)

      const back = wrapper.get('[data-test="back-to-library"]')
      expect(back.text()).toBe('← Back to Library')
      expect(back.attributes('href')).toBe('/library')
    })
  })

  it('lets a long title break at 375px, and gives the series chips 44px', async () => {
    const wrapper = await mountBook()

    expect(wrapper.get('h1').classes()).toContain('break-words')
    expect(wrapper.get('[data-test="series-chip-hp"]').classes()).toContain('min-h-11')
  })

  it('writes the button states in sentence case with an ellipsis', async () => {
    const wrapper = await mountBook(
      bookDetail({
        existingTransfer: { id: 't1', status: 'UploadingToYoto', yotoCardId: null },
      } as never),
    )

    expect(wrapper.get('button.btn-primary').text()).toBe('Transfer in progress…')
  })

  it('stacks the cover above the details below sm', async () => {
    const wrapper = await mountBook()

    const header = wrapper.get('[data-test="book-cover"]').element.parentElement!
    expect(header.className).toContain('flex-col')
    expect(header.className).toContain('sm:flex-row')
    expect(wrapper.get('[data-test="book-cover"]').classes()).toContain('w-32')
  })

  it('stacks the sliders on a phone, with 44px tracks that read their value in years', async () => {
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))

    const min = wrapper.get('[data-test="min-age"]')
    const max = wrapper.get('[data-test="max-age"]')
    expect(min.element.parentElement!.parentElement!.className).toContain(
      'grid-cols-1 sm:grid-cols-2',
    )
    expect(min.classes()).toContain('h-11')
    expect(max.classes()).toContain('h-11')
    expect(min.attributes('aria-valuetext')).toBe('8 years')
    expect(max.attributes('aria-valuetext')).toBe('12 years')

    await min.setValue('1')
    expect(min.attributes('aria-valuetext')).toBe('1 year')

    const reset = wrapper.get('[data-test="reset-age"]')
    expect(reset.classes()).toEqual(
      expect.arrayContaining([
        'min-h-11',
        'focus-visible:outline-2',
        'focus-visible:outline-yoto-blue',
        'rounded',
      ]),
    )
    await reset.trigger('click')
    expect(min.attributes('aria-valuetext')).toBe('8 years')
  })

  it('heads the age card "Age range", in sentence case as Settings does', async () => {
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))

    const headings = wrapper.findAll('h2').map((h) => h.text())
    expect(headings).toContain('Age range')
    expect(headings).not.toContain('Age Range')
  })

  it('ties the age labels to their sliders', async () => {
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))

    expect(wrapper.get('label[for="book-min-age"]').text()).toBe('Youngest age: 8 years')
    expect(wrapper.find('input#book-min-age[type="range"]').exists()).toBe(true)
    expect(wrapper.get('label[for="book-max-age"]').text()).toBe('Oldest age: 12 years')
    expect(wrapper.find('input#book-max-age[type="range"]').exists()).toBe(true)
  })

  it('refuses a min age that is not below the max age', async () => {
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))

    await wrapper.get('[data-test="min-age"]').setValue('12')

    const error = wrapper.get('[data-test="age-error"]')
    expect(error.attributes('role')).toBe('alert')
    expect(error.text()).toBe('The youngest age must be lower than the oldest age.')
    expect(wrapper.get('[data-test="min-age"]').attributes('aria-invalid')).toBe('true')
    expect(wrapper.get('[data-test="min-age"]').attributes('aria-describedby')).toBe(
      'book-age-error',
    )
    const transfer = wrapper.get('[data-test="transfer-button"]')
    expect(transfer.attributes('disabled')).toBeDefined()
    // The reason sits in the age card, which can be far above the sticky button.
    expect(transfer.attributes('aria-describedby')).toBe('book-age-error')

    await wrapper.get('[data-test="max-age"]').setValue('14')

    expect(wrapper.find('[data-test="age-error"]').exists()).toBe(false)
    expect(transfer.attributes('disabled')).toBeUndefined()
    expect(transfer.attributes('aria-describedby')).toBeUndefined()
  })

  it('says in gray-600 that the age range was changed from the suggestion', async () => {
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))

    await wrapper.get('[data-test="max-age"]').setValue('14')

    const note = wrapper.get('[data-test="age-changed"]')
    expect(note.text()).toBe('You changed this from the suggested 8–12 years.')
    expect(note.classes()).toContain('text-gray-600')
    expect(wrapper.html()).not.toContain('text-yoto-orange')
    expect(wrapper.text()).not.toContain('overridden')
  })

  it('names the Transfer button in sentence case, and "Transfer again" after a finished one', async () => {
    const fresh = await mountBook()
    expect(fresh.get('[data-test="transfer-button"]').text()).toBe('Transfer to Yoto card')
    fresh.unmount()

    const done = await mountBook(
      bookDetail({
        existingTransfer: { id: 't1', status: 'Completed', yotoCardId: 'c', completedAt: null },
      } as never),
    )
    expect(done.get('[data-test="transfer-button"]').text()).toBe('Transfer again')
  })

  it.each([
    [{ tracksWithIcon: 12, distinctIcons: 1 }, '12 tracks share one icon.'],
    [{ tracksWithIcon: 12, distinctIcons: 5 }, null],
    [{ tracksWithIcon: 1, distinctIcons: 1 }, null],
  ])('says whether the last transfer gave the tracks one shared icon (%j)', async (icons, text) => {
    const wrapper = await mountBook(
      bookDetail({
        existingTransfer: {
          id: 't1',
          status: 'Completed',
          yotoCardId: 'c',
          completedAt: null,
          icons,
        },
      }),
    )

    const line = wrapper.find('[data-test="shared-icon"]')
    expect(line.exists()).toBe(text !== null)
    if (text) expect(line.text()).toBe(text)
  })

  it('says before sending which tracks will be split, and into how many parts', async () => {
    const wrapper = await mountBook(
      bookDetail({ trackSplits: [{ trackNumber: 2, durationSeconds: 104520, parts: 30 }] }),
    )

    expect(wrapper.get('[data-test="track-splits"]').text()).toBe(
      "Track 2 (29h 2m) will be split into 30 parts to fit Yoto's per-track limit.",
    )
  })

  it('says nothing about splitting when every track fits', async () => {
    const wrapper = await mountBook()

    expect(wrapper.find('[data-test="track-splits"]').exists()).toBe(false)
  })

  it('uses the singular for one chapter and one file, and says "Unknown author"', async () => {
    const detail = bookDetail()
    Object.assign(detail.item.media!, { numChapters: 1, numAudioFiles: 1 })
    const one = await mountBook(detail)
    expect(one.text()).toContain('1 chapter')
    expect(one.text()).toContain('1 file')
    expect(one.text()).not.toMatch(/1 (chapters|files)/)
    expect(one.text()).toContain('Unknown author')
    expect(one.text()).not.toContain('by Unknown')
    one.unmount()

    const many = bookDetail()
    Object.assign(many.item.media!, { numChapters: 12, numAudioFiles: 3 })
    many.item.media!.metadata.authors = [{ id: 'a', name: 'J.K. Rowling' }] as never
    const wrapper = await mountBook(many)
    expect(wrapper.text()).toContain('12 chapters')
    expect(wrapper.text()).toContain('3 files')
    expect(wrapper.text()).toContain('by J.K. Rowling')
  })

  it('links to Setup when Yoto is not connected, instead of a disabled button', async () => {
    useConnectionStore().status = { id: 'c1', yotoConnected: false, absConnected: true } as never
    const wrapper = await mountBook()

    const link = wrapper.get('[data-test="connect-yoto"]')
    expect(link.element.tagName).toBe('A')
    expect(link.attributes('href')).toBe('/setup')
    expect(link.text()).toBe('Connect Yoto')
  })

  it.each([
    ['Completed', 'On a Yoto card', 'success'],
    ['Pending', 'Transfer queued', 'warning'],
    ['UploadingToYoto', 'Transfer in progress', 'info'],
    ['Failed', 'Last transfer failed', 'danger'],
    ['Cancelled', 'Last transfer cancelled', 'neutral'],
  ])('labels a %s transfer "%s"', async (status, label, tone) => {
    const wrapper = await mountBook(
      bookDetail({
        existingTransfer: { id: 't1', status, yotoCardId: null, completedAt: null },
      } as never),
    )

    const badge = wrapper.get('[data-test="existing-transfer"]')
    expect(badge.text()).toBe(label)
    expect(badge.attributes('data-tone')).toBe(tone)
  })

  it('labels the live transfer badge in words, not the raw status name', async () => {
    signalR.updates.set('t1', {
      transferId: 't1',
      status: 'DownloadingAudio',
      progressPercent: 10,
      currentStep: null,
      errorMessage: null,
    } satisfies Partial<TransferProgressUpdate>)
    const wrapper = await mountBook(
      bookDetail({
        existingTransfer: { id: 't1', status: 'DownloadingAudio', yotoCardId: null },
      } as never),
    )

    const badge = wrapper.get('[data-test="live-status"]')
    expect(badge.text()).toBe('Transfer in progress')
    expect(badge.attributes('data-tone')).toBe('info')
    expect(wrapper.text()).not.toContain('DownloadingAudio')
    expect(wrapper.get('[role="progressbar"] > div').classes()).toContain(
      'motion-reduce:transition-none',
    )
  })

  it('uses no red-100, blue-100 or green-100 badge, and no red-600 or red-700 text', async () => {
    vi.mocked(transferApi.transferBook).mockRejectedValue(tooBig())
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))
    await wrapper.find('button.btn-primary').trigger('click')
    await flushPromises()
    await wrapper.get('[data-test="min-age"]').setValue('12')

    expect(wrapper.find('[data-test="transfer-refusal"]').classes()).toEqual(
      expect.arrayContaining(['text-yoto-red', 'bg-yoto-red/5']),
    )
    expect(wrapper.find('[data-test="age-error"]').exists()).toBe(true)
    expect(wrapper.html()).not.toMatch(/bg-(red|blue|green)-100|text-red-[67]\d\d|bg-red-50/)
  })

  it('announces live transfer progress', async () => {
    signalR.updates.set('t1', {
      transferId: 't1',
      status: 'UploadingToYoto',
      progressPercent: 40,
      currentStep: 'Uploading track 2 of 5',
      errorMessage: null,
    } satisfies Partial<TransferProgressUpdate>)
    const wrapper = await mountBook(
      bookDetail({
        existingTransfer: {
          id: 't1',
          status: 'UploadingToYoto',
          yotoCardId: null,
          completedAt: null,
        },
      } as never),
    )

    const bar = wrapper.get('[role="progressbar"]')
    expect(bar.attributes('aria-valuenow')).toBe('40')
    expect(bar.attributes('aria-valuemin')).toBe('0')
    expect(bar.attributes('aria-valuemax')).toBe('100')
    const status = wrapper.get('[data-test="transfer-status"]')
    expect(status.attributes('aria-live')).toBe('polite')
    expect(status.text()).toBe('Uploading track 2 of 5')
  })

  it('shows live progress straight under the book header, above the age card and chapters', async () => {
    signalR.updates.set('t1', {
      transferId: 't1',
      status: 'UploadingToYoto',
      progressPercent: 40,
      currentStep: null,
      errorMessage: null,
    } satisfies Partial<TransferProgressUpdate>)
    const wrapper = await mountBook(
      bookDetail({
        ageSuggestion: AGE_SUGGESTION,
        existingTransfer: { id: 't1', status: 'UploadingToYoto', yotoCardId: null },
      } as never),
    )

    const card = wrapper.get('[role="progressbar"]').element.parentElement!
    const header = wrapper.get('[data-test="book-cover"]').element.parentElement!
    expect(header.nextElementSibling).toBe(card)
    const heading = card.querySelector('h2')!
    expect(heading.textContent!.trim()).toBe('Transfer progress')
    const chapters = wrapper.findAll('h2').find((h) => h.text().startsWith('Chapters'))!
    expect(
      card.compareDocumentPosition(chapters.element) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy()
    expect(wrapper.find('h3').exists()).toBe(false)
  })

  it('shows a capacity refusal under the book header, above the age card and chapters', async () => {
    vi.mocked(transferApi.transferBook).mockRejectedValue(tooBig())
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))

    await wrapper.get('[data-test="transfer-button"]').trigger('click')
    await flushPromises()

    const refusal = wrapper.get('[data-test="transfer-refusal"]').element
    const header = wrapper.get('[data-test="book-cover"]').element.parentElement!
    expect(header.nextElementSibling).toBe(refusal)
    const age = wrapper.findAll('h2').find((h) => h.text() === 'Age range')!
    expect(
      refusal.compareDocumentPosition(age.element) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy()
  })

  it('does not use gray-400 text', async () => {
    const wrapper = await mountBook(bookDetail({ ageSuggestion: AGE_SUGGESTION } as never))

    expect(wrapper.html()).not.toContain('text-gray-400')
  })

  describe('transfer group', () => {
    const running = () =>
      bookDetail({
        existingTransfer: {
          id: 't1',
          status: 'UploadingToYoto',
          yotoCardId: null,
          completedAt: null,
        },
      } as never)

    it('joins a running transfer and leaves it when the page closes', async () => {
      const wrapper = await mountBook(running())
      expect(signalR.joinTransfer).toHaveBeenCalledWith('t1')
      expect(signalR.leaveTransfer).not.toHaveBeenCalled()

      wrapper.unmount()

      expect(signalR.leaveTransfer).toHaveBeenCalledTimes(1)
      expect(signalR.leaveTransfer).toHaveBeenCalledWith('t1')
    })

    it.each(['Completed', 'Failed', 'Cancelled'])(
      'leaves the group once the transfer is %s, and only once',
      async (status) => {
        const wrapper = await mountBook(running())

        signalR.progress.value.set('t1', {
          transferId: 't1',
          status,
          progressPercent: 100,
          currentStep: null,
          errorMessage: null,
        })
        await flushPromises()
        expect(signalR.leaveTransfer).toHaveBeenCalledWith('t1')

        wrapper.unmount()
        expect(signalR.leaveTransfer).toHaveBeenCalledTimes(1)
      },
    )

    it('joins nothing, and leaves nothing, for a finished transfer', async () => {
      const wrapper = await mountBook(
        bookDetail({
          existingTransfer: { id: 't1', status: 'Completed', yotoCardId: null, completedAt: null },
        } as never),
      )
      wrapper.unmount()

      expect(signalR.joinTransfer).not.toHaveBeenCalled()
      expect(signalR.leaveTransfer).not.toHaveBeenCalled()
    })
  })
})
