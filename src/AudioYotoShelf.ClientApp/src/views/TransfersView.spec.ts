import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { ref, type Ref } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { cardSetApi, transferApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import type {
  CardSetProgressUpdate,
  CardSetSend,
  FailedTrackAction,
  TransferProgressUpdate,
  TransferResponse,
  TransferStatus,
} from '@/types'
import StatusBadge from '@/components/common/StatusBadge.vue'
import TransfersView from '@/views/TransfersView.vue'

// The SignalR refs are shared, so a page left mounted by one test would react to the next test's pushes.
enableAutoUnmount(afterEach)

const signalR = vi.hoisted(() => ({
  progressUpdates: null as never,
  trackStates: null as never,
  listChangedAt: null as never,
  cardSetUpdate: null as never,
  isConnected: null as never,
  reconnectedAt: null as never,
  joinCardSet: vi.fn(),
  leaveCardSet: vi.fn(),
  joinTransfer: vi.fn(() => Promise.resolve()),
  leaveTransfer: vi.fn(() => Promise.resolve()),
  stopReconnecting: vi.fn(),
}))

vi.mock('@/composables/useSignalR', async () => {
  const { ref } = await import('vue')
  signalR.progressUpdates = ref(new Map()) as never
  signalR.trackStates = ref({}) as never
  signalR.listChangedAt = ref(0) as never
  signalR.cardSetUpdate = ref(null) as never
  signalR.isConnected = ref(true) as never
  signalR.reconnectedAt = ref(0) as never
  return {
    useSignalR: () => ({
      progressUpdates: signalR.progressUpdates,
      trackStates: signalR.trackStates,
      listChangedAt: signalR.listChangedAt,
      cardSetUpdate: signalR.cardSetUpdate,
      joinCardSet: signalR.joinCardSet,
      leaveCardSet: signalR.leaveCardSet,
      isConnected: signalR.isConnected,
      reconnectedAt: signalR.reconnectedAt,
      stopReconnecting: signalR.stopReconnecting,
      connect: vi.fn(() => Promise.resolve()),
      joinTransfer: signalR.joinTransfer,
      leaveTransfer: signalR.leaveTransfer,
    }),
  }
})

vi.mock('@/services/api', () => ({
  transferApi: {
    getTransfers: vi.fn(),
    clearCompleted: vi.fn(),
    retryTransfer: vi.fn(),
    resolveFailedTrack: vi.fn(),
  },
  cardSetApi: { sends: vi.fn() },
  authApi: { getConnectionStatus: vi.fn(), logout: vi.fn() },
}))

const TRANSFER_ID = 't-1'

function transfer(status: TransferStatus, uploadedTracks = 1, trackCount = 3): TransferResponse {
  return {
    id: TRANSFER_ID,
    absLibraryItemId: 'item-1',
    bookTitle: "Harry Potter and the Philosopher's Stone",
    bookAuthor: 'J.K. Rowling',
    seriesName: null,
    seriesSequence: null,
    absSeriesId: null,
    absLibraryId: null,
    status,
    progressPercent: 21,
    errorMessage: null,
    ageRange: {
      suggestedMin: 8,
      suggestedMax: 15,
      suggestionReason: '',
      effectiveMin: 8,
      effectiveMax: 15,
    },
    yotoCardId: null,
    createdAt: '2026-09-20T19:11:22Z',
    completedAt: null,
    currentStep: null,
    lastProgressAt: null,
    tracks: Array.from({ length: trackCount }, (_, i) => ({
      id: `track-${i}`,
      chapterTitle: `Chapter ${i + 1}`,
      chapterIndex: i,
      duration: 600,
      isUploaded: i < uploadedTracks,
      iconUrl: null,
    })),
  } as TransferResponse
}

// Renders its slot and its target, so a test can read both.
const RouterLinkStub = {
  props: ['to'],
  template: '<a :data-to="JSON.stringify(to)"><slot /></a>',
}

function mountView() {
  return mount(TransfersView, { global: { stubs: { 'router-link': RouterLinkStub } } })
}

async function mountWith(t: TransferResponse | null, sets: CardSetSend[] = [], olderCount = 0) {
  vi.mocked(transferApi.getTransfers).mockResolvedValue({
    data: { results: t ? [t] : [], total: t ? 1 : 0 },
  } as never)
  vi.mocked(cardSetApi.sends).mockResolvedValue({ data: { sets, olderCount } } as never)
  const wrapper = mountView()
  await flushPromises()
  return wrapper
}

const SET_ID = 'set-1'

function cardSet(status: CardSetSend['status'], extra: Partial<CardSetSend> = {}): CardSetSend {
  return {
    id: SET_ID,
    name: 'PAW Patrol',
    absSeriesId: 'ser-1',
    absLibraryId: 'lib-1',
    status,
    cardCount: 2,
    sentCount: 0,
    lastActivityAt: new Date().toISOString(),
    cards: [
      {
        playlistId: 'card-1',
        index: 0,
        title: 'PAW Patrol · Books 1–5',
        status: 'Transferring',
        yotoCardId: null,
        errorMessage: null,
        transferredAt: null,
        currentStep: null,
        lastProgressAt: null,
        bookTitles: ['Pups Save the Day', 'Ready for Action'],
      },
      {
        playlistId: 'card-2',
        index: 1,
        title: 'PAW Patrol · Books 6–9',
        status: 'Queued',
        yotoCardId: null,
        errorMessage: null,
        transferredAt: null,
        currentStep: null,
        lastProgressAt: null,
        bookTitles: ['Pups Save Christmas'],
      },
    ],
    ...extra,
  }
}

function pushLiveUpdate(update: Partial<TransferProgressUpdate>) {
  const updates = signalR.progressUpdates as unknown as ReturnType<
    typeof ref<Map<string, TransferProgressUpdate>>
  >
  updates.value = new Map([
    [
      TRANSFER_ID,
      {
        transferId: TRANSFER_ID,
        status: 'UploadingToYoto',
        progressPercent: 24,
        currentStep: null,
        errorMessage: null,
        ...update,
      },
    ],
  ])
}

describe('TransfersView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
    const updates = signalR.progressUpdates as unknown as ReturnType<
      typeof ref<Map<string, unknown>>
    >
    updates.value = new Map()
  })

  it('does not call an upload that is mostly Yoto transcoding just "Uploading"', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    expect(wrapper.text()).toContain('Uploading & transcoding')
  })

  it('shows what the server says it is doing, live, under the progress bar', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    pushLiveUpdate({ currentStep: 'Transcoding track 2/17 on Yoto… 55%' })
    await flushPromises()

    expect(wrapper.find('[data-test="transfer-step"]').text()).toBe(
      'Transcoding track 2/17 on Yoto… 55%',
    )
  })

  it('keeps showing the latest step as new ones arrive', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    pushLiveUpdate({ currentStep: 'Transcoding track 2/17 on Yoto… 55%' })
    await flushPromises()
    pushLiveUpdate({ currentStep: 'Uploading track 3/17…' })
    await flushPromises()

    expect(wrapper.find('[data-test="transfer-step"]').text()).toBe('Uploading track 3/17…')
  })

  it('shows no step line until the server has said something', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    expect(wrapper.find('[data-test="transfer-step"]').exists()).toBe(false)
  })

  it('says how many tracks are on Yoto, and opens to show each one', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto', 1, 3))

    expect(wrapper.find('[data-test="tracks-toggle"]').text()).toContain('1 of 3 tracks on Yoto')
    await wrapper.find('[data-test="tracks-toggle"]').trigger('click')
    expect(wrapper.findAll('[data-test="track-row"]')).toHaveLength(3)
  })

  it('shows what Yoto is doing with a track as soon as the server says it, without a reload', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto', 1, 3))
    await wrapper.find('[data-test="tracks-toggle"]').trigger('click')

    const states = signalR.trackStates as unknown as ReturnType<typeof ref<Record<string, unknown>>>
    states.value = { [TRANSFER_ID]: { 'track-1': { phase: 'Transcoding', percent: 55 } } }
    await flushPromises()

    const second = wrapper.findAll('[data-test="track-row"]')[1]
    expect(second.text()).toContain('Yoto is processing')
    expect(second.text()).toContain('55%')
  })

  it("still shows a failed transfer's tracks, so you can see where it stopped", async () => {
    const wrapper = await mountWith(transfer('Failed', 1, 3))
    await wrapper.find('[data-test="tracks-toggle"]').trigger('click')

    expect(wrapper.findAll('[data-test="track-row"]')[1].text()).toContain('Stopped here')
  })

  it('shows no step line for a transfer that is not running', async () => {
    const wrapper = await mountWith(transfer('Failed'))

    expect(wrapper.find('[data-test="transfer-step"]').exists()).toBe(false)
  })
})

describe('TransfersView card sets', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
    ;(signalR.cardSetUpdate as unknown as { value: unknown }).value = null
  })

  function pushCardUpdate(update: Partial<CardSetProgressUpdate>) {
    ;(signalR.cardSetUpdate as unknown as { value: CardSetProgressUpdate }).value = {
      cardSetId: SET_ID,
      playlistId: 'card-1',
      cardIndex: 0,
      status: 'Transferred',
      errorMessage: null,
      ...update,
    }
  }

  it('hides the section when no set was ever sent', async () => {
    const wrapper = await mountWith(transfer('Completed'))

    expect(wrapper.find('[data-test="card-sets"]').exists()).toBe(false)
  })

  it('lists a sending set next to the book transfers, with how many cards are sent', async () => {
    const wrapper = await mountWith(transfer('Completed'), [cardSet('Sending')])

    const row = wrapper.find('[data-test="card-set"]')
    expect(row.text()).toContain('PAW Patrol')
    expect(row.find('[data-test="card-set-count"]').text()).toBe('0 of 2 cards sent')
    expect(row.find('[data-test="card-set-status"]').text()).toBe('Sending')
    expect(wrapper.text()).toContain("Harry Potter and the Philosopher's Stone")
  })

  it('shows a set even when there are no book transfers', async () => {
    const wrapper = await mountWith(null, [cardSet('Complete')])

    expect(wrapper.find('[data-test="card-set"]').exists()).toBe(true)
    expect(wrapper.text()).not.toContain('No transfers yet')
  })

  it('opens a set to show each card with its books, its Yoto card and its error', async () => {
    const set = cardSet('NeedsAttention')
    set.cards[0] = { ...set.cards[0], status: 'Transferred', yotoCardId: 'hLH5V' }
    set.cards[1] = { ...set.cards[1], status: 'Failed', errorMessage: 'Yoto said no' }
    const wrapper = await mountWith(null, [set])

    expect(wrapper.find('[data-test="card-set-cards"]').exists()).toBe(false)
    await wrapper.find('[data-test="card-set"] button').trigger('click')

    const cards = wrapper.findAll('[data-test="card-set-card"]')
    expect(cards).toHaveLength(2)
    expect(cards[0].text()).toContain('hLH5V')
    expect(cards[0].text()).toContain('Pups Save the Day · Ready for Action')
    expect(cards[0].find('[data-test="card-status"]').text()).toBe('On Yoto')
    expect(cards[1].find('[data-test="card-error"]').text()).toBe('Yoto said no')
  })

  it('listens for progress on a sending set, and only on that one', async () => {
    await mountWith(null, [cardSet('Sending'), cardSet('Complete', { id: 'set-2' })])

    expect(signalR.joinCardSet).toHaveBeenCalledTimes(1)
    expect(signalR.joinCardSet).toHaveBeenCalledWith(SET_ID)
  })

  it('updates a card in place when its progress is pushed', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])
    await wrapper.find('[data-test="card-set"] button').trigger('click')

    pushCardUpdate({ playlistId: 'card-1', status: 'Transferred' })
    await flushPromises()

    const first = wrapper.findAll('[data-test="card-set-card"]')[0]
    expect(first.find('[data-test="card-status"]').text()).toBe('On Yoto')
    expect(wrapper.find('[data-test="card-set-count"]').text()).toBe('1 of 2 cards sent')
  })

  it('shows a pushed failure with its message', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])
    await wrapper.find('[data-test="card-set"] button').trigger('click')

    pushCardUpdate({
      playlistId: 'card-2',
      status: 'Failed',
      errorMessage: 'No valid Yoto connection',
    })
    await flushPromises()

    expect(wrapper.find('[data-test="card-error"]').text()).toBe('No valid Yoto connection')
  })

  it('ignores progress for a set it does not show', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])

    pushCardUpdate({ cardSetId: 'another-set', status: 'Transferred' })
    await flushPromises()

    expect(wrapper.find('[data-test="card-set-count"]').text()).toBe('0 of 2 cards sent')
  })

  it('re-reads the sets when the list changes, and stops listening to a set that finished', async () => {
    await mountWith(null, [cardSet('Sending')])
    vi.mocked(cardSetApi.sends).mockResolvedValue({
      data: { sets: [cardSet('Complete')], olderCount: 0 },
    } as never)

    ;(signalR.listChangedAt as unknown as { value: number }).value = Date.now()
    await flushPromises()

    expect(cardSetApi.sends).toHaveBeenCalledTimes(2)
    expect(signalR.leaveCardSet).toHaveBeenCalledWith(SET_ID)
  })

  it('leaves the set groups it joined when the page closes', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])

    wrapper.unmount()
    await flushPromises()

    expect(signalR.leaveCardSet).toHaveBeenCalledWith(SET_ID)
  })

  it('maps the status filter onto set status', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])

    await wrapper.find('select').setValue('Failed')
    await flushPromises()
    expect(cardSetApi.sends).toHaveBeenLastCalledWith('NeedsAttention', false)

    vi.mocked(cardSetApi.sends).mockClear()
    await wrapper.find('select').setValue('Cancelled')
    await flushPromises()
    expect(cardSetApi.sends).not.toHaveBeenCalled()
    expect(wrapper.find('[data-test="card-sets"]').exists()).toBe(false)
  })

  it('asks for every set when the filter is cleared', async () => {
    await mountWith(null, [])

    expect(cardSetApi.sends).toHaveBeenCalledWith(undefined, false)
  })

  it('offers the older complete sets it left out, and fetches them on request', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')], 3)

    const toggle = wrapper.find('[data-test="older-card-sets"]')
    expect(toggle.text()).toBe('Show 3 older complete sets')

    await toggle.trigger('click')
    await flushPromises()

    expect(cardSetApi.sends).toHaveBeenLastCalledWith(undefined, true)
    expect(wrapper.find('[data-test="older-card-sets"]').text()).toBe('Hide older complete sets')
  })

  it('keeps the section, not the empty message, when only older sets exist', async () => {
    const wrapper = await mountWith(null, [], 1)

    expect(wrapper.find('[data-test="older-card-sets"]').text()).toBe('Show 1 older complete set')
    expect(wrapper.text()).not.toContain('No transfers yet')
  })

  it('has no older-sets toggle when nothing was left out', async () => {
    const wrapper = await mountWith(null, [cardSet('Complete')])

    expect(wrapper.find('[data-test="older-card-sets"]').exists()).toBe(false)
  })

  it('draws the set badge with StatusBadge, in the tone of the set', async () => {
    const queued = (c: CardSetSend['cards'][number]) => ({ ...c, status: 'Queued' as const })
    const cases: [CardSetSend, string, string][] = [
      [cardSet('Sending'), 'info', 'Sending'],
      [cardSet('NeedsAttention'), 'danger', 'Needs attention'],
      [cardSet('Complete'), 'success', 'Complete'],
      [cardSet('Draft'), 'neutral', 'Partly sent'],
      [
        cardSet('Sending', { cards: cardSet('Sending').cards.map(queued) }),
        'neutral',
        'Waiting to start',
      ],
    ]
    for (const [set, tone, label] of cases) {
      const wrapper = await mountWith(null, [set])
      const badge = wrapper.findComponent(StatusBadge)
      expect(badge.attributes('data-test')).toBe('card-set-status')
      expect(badge.props('tone')).toBe(tone)
      expect(badge.text()).toBe(label)
      wrapper.unmount()
    }
  })

  it('shows a chevron that turns when the set opens, and points the toggle at its cards', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])

    const toggle = wrapper.find('[data-test="card-set-toggle"]')
    const chevron = toggle.find('[data-test="card-set-chevron"]')
    expect(chevron.attributes('aria-hidden')).toBe('true')
    expect(chevron.classes()).not.toContain('rotate-90')
    expect(chevron.classes()).toContain('motion-reduce:transition-none')
    expect(toggle.attributes('aria-expanded')).toBe('false')

    await toggle.trigger('click')

    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(chevron.classes()).toContain('rotate-90')
    const cards = wrapper.find('[data-test="card-set-cards"]')
    expect(toggle.attributes('aria-controls')).toBe(cards.attributes('id'))
    expect(cards.attributes('id')).toBe(`card-set-cards-${SET_ID}`)

    await toggle.trigger('click')
    expect(chevron.classes()).not.toContain('rotate-90')
  })

  it('puts the heading around the toggle, with only phrasing content inside the button', async () => {
    const wrapper = await mountWith(null, [cardSet('NeedsAttention')])

    const heading = wrapper.get('[data-test="card-set-heading"]')
    expect(heading.element.tagName).toBe('H3')
    const toggle = heading.get('[data-test="card-set-toggle"]')
    expect(toggle.element.parentElement).toBe(heading.element)
    expect(toggle.text()).toContain('PAW Patrol')
    expect(toggle.text()).toContain('Needs attention')
    expect(toggle.find('h1, h2, h3, h4, h5, h6, div, p').exists()).toBe(false)
  })

  it('keeps the transfer title a heading outside any button', async () => {
    const wrapper = await mountWith(transfer('Completed'))

    const title = wrapper.get('[data-test="transfer"] h3')
    expect(title.text()).toBe(TITLE)
    expect(title.element.closest('button')).toBeNull()
  })

  it('marks the last activity up as a machine-readable time, with the exact time on hover', async () => {
    const at = '2026-12-12T14:00:00.000Z'
    const wrapper = await mountWith(null, [cardSet('Complete', { lastActivityAt: at })])

    const time = wrapper.find('[data-test="card-set"] time')
    expect(time.attributes('datetime')).toBe(at)
    expect(time.attributes('title')).toBeTruthy()
  })

  it('makes View series and the older-sets toggle 44px tall, in readable text', async () => {
    const wrapper = await mountWith(null, [cardSet('Complete')], 2)

    expect(wrapper.get('[data-test="card-set-series"]').classes()).toEqual(
      expect.arrayContaining([
        'focus-visible:outline-2',
        'focus-visible:outline-yoto-blue',
        'rounded',
      ]),
    )

    for (const target of ['[data-test="card-set-series"]', '[data-test="older-card-sets"]']) {
      const el = wrapper.find(target)
      expect(el.classes()).toEqual(expect.arrayContaining(['min-h-11', 'text-sm']))
      expect(el.classes()).not.toContain('text-xs')
    }
  })

  it('colours a sending card in the app blue and a failed one in the app red', async () => {
    const set = cardSet('NeedsAttention')
    set.cards[1] = { ...set.cards[1], status: 'Failed', errorMessage: 'Yoto said no' }
    const wrapper = await mountWith(null, [set])
    await wrapper.find('[data-test="card-set-toggle"]').trigger('click')

    const statuses = wrapper.findAll('[data-test="card-status"]')
    expect(statuses[0].classes()).toContain('text-yoto-blue-dark')
    expect(statuses[1].classes()).toContain('text-yoto-red')
    expect(wrapper.find('[data-test="card-error"]').classes()).toEqual(
      expect.arrayContaining(['text-yoto-red', 'bg-yoto-red/5']),
    )
  })
})

const TITLE = "Harry Potter and the Philosopher's Stone"

function announcement(wrapper: Awaited<ReturnType<typeof mountWith>>): string {
  return wrapper.find('[data-test="live-announcement"]').text()
}

describe('TransfersView actions', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
  })

  it('names the book on Retry and Delete, and makes each 44px tall', async () => {
    const wrapper = await mountWith(transfer('Failed'))

    const retry = wrapper.find('[data-test="retry-transfer"]')
    const remove = wrapper.find('[data-test="delete-transfer"]')
    expect(retry.attributes('aria-label')).toBe(`Retry ${TITLE}`)
    expect(remove.attributes('aria-label')).toBe(`Delete ${TITLE}`)
    expect(retry.classes()).toContain('min-h-11')
    expect(remove.classes()).toContain('min-h-11')
    expect(retry.classes()).toContain('hover:text-yoto-blue-dark')
    expect(remove.classes()).toContain('text-gray-600')
  })

  it('names the book on Cancel for a running transfer', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    const cancel = wrapper.find('[data-test="cancel-transfer"]')
    expect(cancel.attributes('aria-label')).toBe(`Cancel ${TITLE}`)
    expect(cancel.classes()).toContain('min-h-11')
    expect(cancel.classes()).toEqual(
      expect.arrayContaining(['text-yoto-red', 'hover:text-yoto-red-dark']),
    )
  })

  // Clear removes the record and leaves the Yoto card, as Delete does, so it looks like Delete:
  // an action, not a green "done" state.
  it('styles Clear and Clear completed as actions, like Delete, with no check mark', async () => {
    const wrapper = await mountWith(transfer('Completed'))

    const clear = wrapper.find('[data-test="clear-transfer"]')
    const clearAll = wrapper.find('[data-test="clear-completed"]')
    expect(clear.attributes('aria-label')).toBe(`Clear ${TITLE}`)
    expect(clear.text()).toBe('Clear')
    expect(clearAll.text()).toBe('Clear completed')
    for (const button of [clear, clearAll]) {
      expect(button.classes()).toEqual(
        expect.arrayContaining(['min-h-11', 'text-gray-600', 'hover:text-gray-800']),
      )
      expect(button.classes().join(' ')).not.toMatch(/green/)
      expect(button.find('svg').exists()).toBe(false)
    }
  })
})

describe('TransfersView progress and announcements', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
    ;(signalR.progressUpdates as unknown as { value: Map<string, unknown> }).value = new Map()
    ;(signalR.cardSetUpdate as unknown as { value: unknown }).value = null
  })

  it('exposes the progress value and the book to assistive technology', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    const bar = wrapper.find('[data-test="transfer-progress"]')
    expect(bar.attributes('role')).toBe('progressbar')
    expect(bar.attributes('aria-valuenow')).toBe('21')
    expect(bar.attributes('aria-valuemin')).toBe('0')
    expect(bar.attributes('aria-valuemax')).toBe('100')
    expect(bar.attributes('aria-label')).toBe(`Sending ${TITLE} to Yoto`)

    pushLiveUpdate({ progressPercent: 64 })
    await flushPromises()
    expect(bar.attributes('aria-valuenow')).toBe('64')
  })

  it('has one polite live region for the page', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    const regions = wrapper.findAll('[aria-live]')
    expect(regions).toHaveLength(1)
    expect(regions[0].attributes('aria-live')).toBe('polite')
    expect(regions[0].classes()).toContain('sr-only')
  })

  it('does not announce a percent change', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    pushLiveUpdate({ progressPercent: 30, currentStep: 'Uploading track 1/3…' })
    await flushPromises()
    pushLiveUpdate({ progressPercent: 60, currentStep: 'Uploading track 2/3…' })
    await flushPromises()

    expect(announcement(wrapper)).toBe('')
  })

  it('announces a transfer that completes', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    pushLiveUpdate({ status: 'Completed', progressPercent: 100 })
    await flushPromises()

    expect(announcement(wrapper)).toBe(`${TITLE} is on Yoto`)
  })

  it('announces a transfer that fails', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    pushLiveUpdate({ status: 'Failed', errorMessage: 'Yoto said no' })
    await flushPromises()

    expect(announcement(wrapper)).toBe(`${TITLE} failed`)
  })

  it('announces a card that fails in a set', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])

    ;(signalR.cardSetUpdate as unknown as { value: CardSetProgressUpdate }).value = {
      cardSetId: SET_ID,
      playlistId: 'card-1',
      cardIndex: 0,
      status: 'Failed',
      errorMessage: 'Yoto said no',
    }
    await flushPromises()

    expect(announcement(wrapper)).toBe('PAW Patrol · Books 1–5 failed')
  })

  it('announces a set once its last card is on Yoto, not each card before', async () => {
    const wrapper = await mountWith(null, [cardSet('Sending')])
    const push = (playlistId: string) => {
      ;(signalR.cardSetUpdate as unknown as { value: CardSetProgressUpdate }).value = {
        cardSetId: SET_ID,
        playlistId,
        cardIndex: 0,
        status: 'Transferred',
        errorMessage: null,
      }
    }

    push('card-1')
    await flushPromises()
    expect(announcement(wrapper)).toBe('')

    push('card-2')
    await flushPromises()
    expect(announcement(wrapper)).toBe('PAW Patrol is on Yoto')
  })

  it('stops the activity dots pulsing with reduced motion, and hides them from screen readers', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'), [cardSet('Sending')])

    const dots = wrapper.findAll('[data-test="activity-dot"]')
    expect(dots).toHaveLength(2)
    for (const dot of dots) {
      expect(dot.classes()).toContain('motion-reduce:animate-none')
      expect(dot.attributes('aria-hidden')).toBe('true')
    }
  })
})

describe('TransfersView filter, loading, empty and error states', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
  })

  it('labels the status filter and lists every status a transfer can show', async () => {
    const wrapper = await mountWith(null)

    const select = wrapper.find('select')
    const label = wrapper.find(`label[for="${select.attributes('id')}"]`)
    expect(label.text()).toBe('Status')
    const options = select.findAll('option').map((o) => o.text())
    expect(options).toEqual([
      'All statuses',
      'Pending',
      'Downloading',
      'Uploading & transcoding',
      'Transcoding',
      'Generating icons',
      'Creating card',
      'Completed',
      'Failed',
      'Cancelled',
    ])
  })

  it('shows a spinner, and no card sets, until the first load ends', async () => {
    let finish: (v: unknown) => void = () => {}
    vi.mocked(transferApi.getTransfers).mockReturnValue(
      new Promise((resolve) => (finish = resolve)) as never,
    )
    vi.mocked(cardSetApi.sends).mockResolvedValue({
      data: { sets: [cardSet('Sending')], olderCount: 0 },
    } as never)
    const wrapper = mountView()
    await flushPromises()

    // The live-updates region is a status too, so pick the spinner's.
    const spinner = '[role="status"]:not([data-test="live-updates-status"])'
    expect(wrapper.find(spinner).text()).toContain('Loading transfers…')
    expect(wrapper.find('[data-test="card-sets"]').exists()).toBe(false)

    finish({ data: { results: [], total: 0 } })
    await flushPromises()

    expect(wrapper.find(spinner).exists()).toBe(false)
    expect(wrapper.find('[data-test="card-sets"]').exists()).toBe(true)
  })

  it('shows an inline error with Try again when the load fails, and reloads from it', async () => {
    vi.mocked(transferApi.getTransfers).mockRejectedValueOnce(new Error('Network Error'))
    vi.mocked(cardSetApi.sends).mockResolvedValue({ data: { sets: [], olderCount: 0 } } as never)
    const wrapper = mountView()
    await flushPromises()

    const error = wrapper.find('[data-test="load-error"]')
    expect(error.attributes('role')).toBe('alert')
    expect(error.text()).toContain('Could not load transfers: Network Error')
    expect(wrapper.text()).not.toContain('No transfers yet')

    vi.mocked(transferApi.getTransfers).mockResolvedValue({
      data: { results: [transfer('Completed')], total: 1 },
    } as never)
    await wrapper.find('[data-test="retry"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
    expect(wrapper.text()).toContain(TITLE)
  })

  it('keeps the list when a background refresh fails', async () => {
    const wrapper = await mountWith(transfer('Completed'))
    vi.mocked(transferApi.getTransfers).mockRejectedValueOnce(new Error('Network Error'))

    ;(signalR.listChangedAt as unknown as { value: number }).value = Date.now()
    await flushPromises()

    expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
    expect(wrapper.text()).toContain(TITLE)
  })

  it('links the empty page to the Library', async () => {
    const wrapper = await mountWith(null)

    const empty = wrapper.find('[data-test="transfers-empty"]')
    expect(empty.text()).toContain('No transfers yet')
    const link = empty.find('[data-test="browse-library"]')
    expect(link.text()).toBe('Browse your library')
    expect(JSON.parse(link.attributes('data-to')!)).toEqual({ name: 'library' })
    expect(link.classes()).toEqual(
      expect.arrayContaining([
        'focus-visible:outline-2',
        'focus-visible:outline-yoto-blue',
        'rounded',
      ]),
    )
    expect(empty.find('[data-test="reset-filter"]').exists()).toBe(false)
  })

  it('says a filter matched nothing, and resets it to all statuses', async () => {
    const wrapper = await mountWith(null)

    await wrapper.find('select').setValue('Failed')
    await flushPromises()

    const empty = wrapper.find('[data-test="transfers-empty"]')
    expect(empty.text()).toContain('No transfers are failed.')
    expect(empty.text()).not.toContain('No transfers yet')

    await empty.find('[data-test="reset-filter"]').trigger('click')
    await flushPromises()

    expect((wrapper.find('select').element as HTMLSelectElement).value).toBe('')
    expect(transferApi.getTransfers).toHaveBeenLastCalledWith(0, 20, undefined)
    expect(wrapper.text()).toContain('No transfers yet')
  })
})

describe('TransfersView details', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
  })

  it('draws the transfer badge with StatusBadge, in the tone of its status', async () => {
    const tones: [TransferStatus, string][] = [
      ['AwaitingTranscode', 'warning'],
      ['UploadingToYoto', 'info'],
      ['Completed', 'success'],
      ['Failed', 'danger'],
      ['Cancelled', 'neutral'],
    ]
    for (const [status, tone] of tones) {
      const wrapper = await mountWith(transfer(status))
      const badge = wrapper.findComponent(StatusBadge)
      expect(badge.attributes('data-test')).toBe('transfer-status')
      expect(badge.props('tone')).toBe(tone)
      wrapper.unmount()
    }
  })

  it('shows the error in the app red, as Book detail does', async () => {
    const wrapper = await mountWith({ ...transfer('Failed'), errorMessage: 'Yoto said no' })

    expect(wrapper.find('[data-test="transfer-error"]').classes()).toEqual(
      expect.arrayContaining(['text-yoto-red', 'bg-yoto-red/5']),
    )
  })

  it('marks the date up as a machine-readable time', async () => {
    const wrapper = await mountWith(transfer('Completed'))

    expect(wrapper.find('[data-test="transfer"] time').attributes('datetime')).toBe(
      '2026-09-20T19:11:22Z',
    )
  })

  it('shows its time as a card set does: how long ago, with the exact time on hover', async () => {
    const at = new Date(Date.now() - 5 * 60_000).toISOString()
    const wrapper = await mountWith({ ...transfer('Completed'), createdAt: at }, [
      cardSet('Complete', { lastActivityAt: at }),
    ])

    const transferTime = wrapper.get('[data-test="transfer"] time')
    const setTime = wrapper.get('[data-test="card-set"] time')
    expect(transferTime.text()).toBe('5m ago')
    expect(transferTime.text()).toBe(setTime.text())
    expect(transferTime.attributes('title')).toBe(setTime.attributes('title'))
    expect(transferTime.attributes('title')).toBeTruthy()
  })

  it('says "1 track" for one track and "3 tracks" for more', async () => {
    const one = await mountWith(transfer('Completed', 1, 1))
    expect(one.get('[data-test="transfer-track-count"]').text()).toBe('1 track')
    one.unmount()

    const three = await mountWith(transfer('Completed', 1, 3))
    expect(three.get('[data-test="transfer-track-count"]').text()).toBe('3 tracks')
  })

  it('uses the colour tokens, not a hand-written red, blue or badge tint', async () => {
    const set = cardSet('NeedsAttention')
    set.cards[1] = { ...set.cards[1], status: 'Failed', errorMessage: 'Yoto said no' }
    const wrapper = await mountWith({ ...transfer('Failed'), errorMessage: 'No' }, [set])
    await wrapper.find('[data-test="card-set-toggle"]').trigger('click')
    await wrapper.find('[data-test="tracks-toggle"]').trigger('click')

    expect(wrapper.html()).not.toMatch(/text-(red|blue)-\d|bg-\w+-100 text-/)
  })

  it('shows the whole Yoto card ID', async () => {
    const wrapper = await mountWith({ ...transfer('Completed'), yotoCardId: 'hLH5Vabcdef123' })

    const id = wrapper.find('[data-test="transfer-card-id"]')
    expect(id.text()).toBe('Yoto card hLH5Vabcdef123')
    expect(id.find('.sr-only').text()).toBe('Yoto card')
  })

  it('links the series name to Series detail in its library when the transfer has both ids', async () => {
    const wrapper = await mountWith({
      ...transfer('Completed'),
      seriesName: 'Harry Potter',
      seriesSequence: 1,
      absSeriesId: 'ser-hp',
      absLibraryId: 'lib-2',
    })

    const series = wrapper.find('[data-test="transfer-series"]')
    expect(series.element.tagName).toBe('A')
    expect(series.text()).toBe('Harry Potter #1')
    expect(JSON.parse(series.attributes('data-to')!)).toEqual({
      name: 'series-detail',
      params: { seriesId: 'ser-hp' },
      query: { libraryId: 'lib-2' },
    })
  })

  it('shows the series name of an older transfer, with no ids, as plain grey text', async () => {
    const wrapper = await mountWith({
      ...transfer('Completed'),
      seriesName: 'Harry Potter',
      seriesSequence: 1,
    })

    const series = wrapper.find('[data-test="transfer-series"]')
    expect(series.element.tagName).toBe('SPAN')
    expect(series.text()).toBe('Harry Potter #1')
    expect(series.classes()).not.toContain('text-yoto-blue')
  })

  it('keeps the series name plain when only the series id is known', async () => {
    const wrapper = await mountWith({
      ...transfer('Completed'),
      seriesName: 'Harry Potter',
      absSeriesId: 'ser-hp',
    })

    expect(wrapper.find('[data-test="transfer-series"]').element.tagName).toBe('SPAN')
  })

  it('shows no series for a book with no series', async () => {
    const wrapper = await mountWith({ ...transfer('Completed'), absLibraryId: 'lib-2' })

    expect(wrapper.find('[data-test="transfer-series"]').exists()).toBe(false)
  })

  it('links to the book by route name, with the arrow hidden from screen readers', async () => {
    const wrapper = await mountWith(transfer('Completed'))

    const link = wrapper.get('[data-test="view-in-library"]')
    expect(link.text()).toMatch(/^View in library/)
    expect(JSON.parse(link.attributes('data-to')!)).toEqual({
      name: 'book-detail',
      params: { itemId: 'item-1' },
    })
    expect(link.find('[aria-hidden="true"]').text()).toBe('→')
  })

  it('puts View in library in the action row, 44px tall and named for its book', async () => {
    const wrapper = await mountWith(transfer('Completed'))

    const link = wrapper.get('[data-test="view-in-library"]')
    const clear = wrapper.get('[data-test="clear-transfer"]')
    expect(link.element.parentElement).toBe(clear.element.parentElement)
    expect(link.attributes('aria-label')).toBe(`View in library: ${TITLE}`)
    expect(link.classes()).toEqual(
      expect.arrayContaining(['min-h-11', 'text-sm', 'focus-visible:outline-2']),
    )
    expect(link.classes()).not.toContain('text-xs')
  })

  it('makes the series link 44px tall with a focus outline', async () => {
    const wrapper = await mountWith({
      ...transfer('Completed'),
      seriesName: 'Harry Potter',
      absSeriesId: 'ser-hp',
      absLibraryId: 'lib-2',
    })

    expect(wrapper.get('[data-test="transfer-series"]').classes()).toEqual(
      expect.arrayContaining([
        'inline-flex',
        'min-h-11',
        'items-center',
        'focus-visible:outline-2',
      ]),
    )
  })

  it('gives the single books their own heading when card sets show above them', async () => {
    const wrapper = await mountWith(transfer('Completed'), [cardSet('Complete')])

    const heading = wrapper.get('[data-test="single-books-heading"]')
    expect(heading.element.tagName).toBe('H2')
    expect(heading.text()).toBe('Single books')
    expect(heading.classes()).toEqual(wrapper.get('[data-test="card-sets"] h2').classes())
    // The book's h3 comes after "Single books", not straight after "Series card sets".
    const headings = wrapper.findAll('h2, h3').map((h) => h.text())
    expect(headings.indexOf('Single books')).toBeLessThan(headings.indexOf(TITLE))
    expect(headings.indexOf('Single books')).toBeGreaterThan(headings.indexOf('Series card sets'))
  })

  it('shows the single-books heading for older card sets alone too', async () => {
    const wrapper = await mountWith(transfer('Completed'), [], 2)

    expect(wrapper.find('[data-test="single-books-heading"]').exists()).toBe(true)
  })

  it('has no single-books heading without card sets, or without single books', async () => {
    const noSets = await mountWith(transfer('Completed'))
    expect(noSets.find('[data-test="single-books-heading"]').exists()).toBe(false)
    noSets.unmount()

    const noBooks = await mountWith(null, [cardSet('Complete')])
    expect(noBooks.find('[data-test="single-books-heading"]').exists()).toBe(false)
  })

  it('rounds both error boxes like Book detail', async () => {
    const set = cardSet('NeedsAttention')
    set.cards[1] = { ...set.cards[1], status: 'Failed', errorMessage: 'Yoto said no' }
    const wrapper = await mountWith({ ...transfer('Failed'), errorMessage: 'No' }, [set])
    await wrapper.get('[data-test="card-set-toggle"]').trigger('click')

    for (const target of ['[data-test="transfer-error"]', '[data-test="card-error"]']) {
      expect(wrapper.get(target).classes()).toContain('rounded-lg')
      expect(wrapper.get(target).classes()).not.toContain('rounded')
    }
  })

  it('uses no text lighter than gray-500', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'), [cardSet('Sending')])
    await wrapper.find('[data-test="card-set"] button').trigger('click')

    expect(wrapper.html()).not.toMatch(/text-gray-[34]00/)
  })
})

describe('TransfersView while the hub is disconnected', () => {
  const isConnected = () => signalR.isConnected as unknown as Ref<boolean>
  const reconnectedAt = () => signalR.reconnectedAt as unknown as Ref<number>

  beforeEach(() => {
    vi.useFakeTimers()
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
    isConnected().value = true
    reconnectedAt().value = 0
  })

  afterEach(() => {
    vi.useRealTimers()
    isConnected().value = true
  })

  function loads() {
    return {
      transfers: vi.mocked(transferApi.getTransfers).mock.calls.length,
      sets: vi.mocked(cardSetApi.sends).mock.calls.length,
    }
  }

  it('shows no notice and does not poll while connected', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'), [cardSet('Sending')])
    const before = loads()

    await vi.advanceTimersByTimeAsync(60_000)

    expect(wrapper.find('[data-test="live-updates-paused"]').exists()).toBe(false)
    expect(loads()).toEqual(before)
  })

  it('says live updates paused, in a status region, and reloads every 15 seconds', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'), [cardSet('Sending')])
    const region = wrapper.get('[data-test="live-updates-status"]')
    expect(region.attributes('role')).toBe('status')
    const before = loads()

    isConnected().value = false
    await flushPromises()
    expect(region.text()).toBe('Live updates paused. Reconnecting…')
    expect(wrapper.get('[data-test="live-updates-paused"]').classes()).toContain('rounded-lg')

    await vi.advanceTimersByTimeAsync(14_999)
    expect(loads()).toEqual(before)
    await vi.advanceTimersByTimeAsync(1)
    expect(loads()).toEqual({ transfers: before.transfers + 1, sets: before.sets + 1 })
    await vi.advanceTimersByTimeAsync(15_000)
    expect(loads()).toEqual({ transfers: before.transfers + 2, sets: before.sets + 2 })
  })

  it('refreshes the numbers it shows from each poll', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))
    isConnected().value = false
    await flushPromises()

    vi.mocked(transferApi.getTransfers).mockResolvedValue({
      data: { results: [{ ...transfer('UploadingToYoto'), progressPercent: 64 }], total: 1 },
    } as never)
    await vi.advanceTimersByTimeAsync(15_000)

    expect(wrapper.get('[role="progressbar"]').attributes('aria-valuenow')).toBe('64')
  })

  it('stops polling and hides the notice when the hub is back', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))
    isConnected().value = false
    await flushPromises()

    isConnected().value = true
    await flushPromises()
    const before = loads()
    await vi.advanceTimersByTimeAsync(60_000)

    expect(wrapper.find('[data-test="live-updates-paused"]').exists()).toBe(false)
    expect(loads()).toEqual(before)
  })

  it('reloads once after a reconnect', async () => {
    await mountWith(transfer('UploadingToYoto'), [cardSet('Sending')])
    const before = loads()

    reconnectedAt().value++
    await flushPromises()
    await vi.advanceTimersByTimeAsync(60_000)

    expect(loads()).toEqual({ transfers: before.transfers + 1, sets: before.sets + 1 })
  })

  it('stops polling and restarting when it leaves the page', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))
    isConnected().value = false
    await flushPromises()

    wrapper.unmount()
    const before = loads()
    await vi.advanceTimersByTimeAsync(60_000)

    expect(loads()).toEqual(before)
    expect(signalR.stopReconnecting).toHaveBeenCalled()
  })
})

describe('TransfersView failed track', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
  })

  function failedOnTrack(actions: FailedTrackAction[]): TransferResponse {
    return {
      ...transfer('Failed'),
      errorMessage: "Yoto did not transcode track 2 'Chapter 2' (29 h, 1.69 GB) within 2 h.",
      failedTrack: {
        trackId: 'track-1',
        trackNumber: 2,
        title: 'Chapter 2',
        duration: 104400,
        sizeBytes: 1_690_000_000,
        actions,
      },
    }
  }

  it('offers each action the server lists for the track, naming the track and the book', async () => {
    const wrapper = await mountWith(failedOnTrack(['Skip']))

    const skip = wrapper.find('[data-test="failed-track-skip"]')
    expect(skip.text()).toBe('Skip this track')
    expect(skip.attributes('aria-label')).toBe(`Skip this track: track 2 of ${TITLE}`)
    expect(skip.classes()).toContain('min-h-11')
    expect(wrapper.find('[data-test="failed-track-split"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="retry-transfer"]').exists()).toBe(true)
  })

  it('shows Split and retry once the server offers it', async () => {
    const wrapper = await mountWith(failedOnTrack(['Skip', 'Split']))

    expect(wrapper.find('[data-test="failed-track-split"]').text()).toBe('Split and retry')
  })

  it('says what Split and retry does, and ties the sentence to its button', async () => {
    const wrapper = await mountWith(failedOnTrack(['Skip', 'Split']))

    const help = wrapper.find('[data-test="failed-track-help"]')
    expect(help.text()).toContain('cuts this track into shorter pieces')
    expect(wrapper.find('[data-test="failed-track-split"]').attributes('aria-describedby')).toBe(
      help.attributes('id'),
    )
    expect(wrapper.find('[data-test="failed-track-skip"]').attributes('aria-describedby')).toBe(
      undefined,
    )
  })

  it('shows no description when Split is not offered', async () => {
    const wrapper = await mountWith(failedOnTrack(['Skip']))

    expect(wrapper.find('[data-test="failed-track-help"]').exists()).toBe(false)
  })

  it('sends Split and shows the transfer queued again', async () => {
    vi.mocked(transferApi.resolveFailedTrack).mockResolvedValue({ data: {} } as never)
    const wrapper = await mountWith(failedOnTrack(['Skip', 'Split']))

    await wrapper.find('[data-test="failed-track-split"]').trigger('click')
    await flushPromises()

    expect(transferApi.resolveFailedTrack).toHaveBeenCalledWith(TRANSFER_ID, 'Split')
    expect(wrapper.find('[data-test="failed-track-split"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="failed-track-help"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="transfer-error"]').exists()).toBe(false)
    expect(signalR.joinTransfer).toHaveBeenCalledWith(TRANSFER_ID)
  })

  it('shows no track actions on a transfer that failed for another reason', async () => {
    const wrapper = await mountWith({ ...transfer('Failed'), failedTrack: null })

    expect(wrapper.find('[data-test="failed-track-skip"]').exists()).toBe(false)
  })

  it('sends the choice and shows the transfer queued again', async () => {
    vi.mocked(transferApi.resolveFailedTrack).mockResolvedValue({ data: {} } as never)
    const wrapper = await mountWith(failedOnTrack(['Skip']))

    await wrapper.find('[data-test="failed-track-skip"]').trigger('click')
    await flushPromises()

    expect(transferApi.resolveFailedTrack).toHaveBeenCalledWith(TRANSFER_ID, 'Skip')
    expect(wrapper.find('[data-test="failed-track-skip"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="transfer-error"]').exists()).toBe(false)
    expect(signalR.joinTransfer).toHaveBeenCalledWith(TRANSFER_ID)
  })

  it('keeps the transfer as it was when the server refuses the choice', async () => {
    vi.mocked(transferApi.resolveFailedTrack).mockRejectedValue(new Error('409'))
    const wrapper = await mountWith(failedOnTrack(['Skip']))

    await wrapper.find('[data-test="failed-track-skip"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-test="failed-track-skip"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="transfer-error"]').exists()).toBe(true)
  })
})

describe('TransfersView transfer groups', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
  })

  function serve(t: TransferResponse) {
    vi.mocked(transferApi.getTransfers).mockResolvedValue({
      data: { results: [t], total: 1 },
    } as never)
  }

  async function listChanged() {
    const at = signalR.listChangedAt as unknown as Ref<number>
    at.value++
    await flushPromises()
  }

  it('joins an active transfer once, however often the list reloads', async () => {
    await mountWith(transfer('UploadingToYoto'))
    await listChanged()
    await listChanged()

    expect(signalR.joinTransfer).toHaveBeenCalledTimes(1)
    expect(signalR.joinTransfer).toHaveBeenCalledWith(TRANSFER_ID)
    expect(signalR.leaveTransfer).not.toHaveBeenCalled()
  })

  it('leaves a transfer when a reload shows it has ended', async () => {
    await mountWith(transfer('UploadingToYoto'))

    serve(transfer('Completed'))
    await listChanged()

    expect(signalR.leaveTransfer).toHaveBeenCalledTimes(1)
    expect(signalR.leaveTransfer).toHaveBeenCalledWith(TRANSFER_ID)
  })

  it('leaves a transfer the filter takes off the page', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    vi.mocked(transferApi.getTransfers).mockResolvedValue({
      data: { results: [], total: 0 },
    } as never)
    await wrapper.get('[data-test="status-filter"]').setValue('Failed')
    await flushPromises()

    expect(signalR.leaveTransfer).toHaveBeenCalledWith(TRANSFER_ID)
  })

  it('leaves every joined transfer when the page closes', async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto'))

    wrapper.unmount()

    expect(signalR.leaveTransfer).toHaveBeenCalledTimes(1)
    expect(signalR.leaveTransfer).toHaveBeenCalledWith(TRANSFER_ID)
  })

  it('joins nothing for a page of ended transfers', async () => {
    const wrapper = await mountWith(transfer('Completed'))
    wrapper.unmount()

    expect(signalR.joinTransfer).not.toHaveBeenCalled()
    expect(signalR.leaveTransfer).not.toHaveBeenCalled()
  })
})

// A running transfer looked stuck: the step and the time came only from live messages, and a card
// set counted as sending while no worker had it (#186). Time is vitest's fake clock.
describe('TransfersView progress, step and quiet warning', () => {
  const NOW = new Date('2026-12-12T15:00:00Z')
  const minutesAgo = (m: number) => new Date(NOW.getTime() - m * 60_000).toISOString()
  const isConnected = () => signalR.isConnected as unknown as Ref<boolean>

  beforeEach(() => {
    vi.useFakeTimers()
    vi.setSystemTime(NOW)
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
    isConnected().value = true
    ;(signalR.progressUpdates as unknown as Ref<Map<string, unknown>>).value = new Map()
    ;(signalR.trackStates as unknown as Ref<Record<string, unknown>>).value = {}
    ;(signalR.cardSetUpdate as unknown as Ref<unknown>).value = null
  })

  afterEach(() => {
    vi.useRealTimers()
    isConnected().value = true
  })

  function running(extra: Partial<TransferResponse> = {}): TransferResponse {
    return { ...transfer('DownloadingAudio', 0, 0), progressPercent: 14, ...extra }
  }

  it('shows the stored step and last progress on load, before any live message', async () => {
    const wrapper = await mountWith(
      running({ currentStep: 'Cutting chapter 12 of 39', lastProgressAt: minutesAgo(4) }),
    )

    expect(wrapper.get('[data-test="transfer-step"]').text()).toBe('Cutting chapter 12 of 39')
    expect(wrapper.get('[data-test="last-progress"]').text()).toBe('Last progress 4m ago')
  })

  it('takes the live step and time over the stored ones once a message arrives', async () => {
    const wrapper = await mountWith(
      running({ currentStep: 'Cutting chapter 12 of 39', lastProgressAt: minutesAgo(4) }),
    )

    pushLiveUpdate({ status: 'DownloadingAudio', currentStep: 'Cutting chapter 13 of 39' })
    await flushPromises()

    expect(wrapper.get('[data-test="transfer-step"]').text()).toBe('Cutting chapter 13 of 39')
    expect(wrapper.get('[data-test="last-progress"]').text()).toBe('Last progress just now')
  })

  it('counts the time since the last progress up as the page stays open', async () => {
    const wrapper = await mountWith(running({ lastProgressAt: minutesAgo(0) }))

    await vi.advanceTimersByTimeAsync(3 * 60_000)

    expect(wrapper.get('[data-test="last-progress"]').text()).toBe('Last progress 3m ago')
  })

  it('warns in yoto-orange-dark, without a live region, after 10 minutes with no progress', async () => {
    const wrapper = await mountWith(running({ lastProgressAt: minutesAgo(9) }))
    expect(wrapper.find('[data-test="no-progress"]').exists()).toBe(false)

    await vi.advanceTimersByTimeAsync(3 * 60_000)

    const warning = wrapper.get('[data-test="no-progress"]')
    expect(warning.text()).toBe('No progress for 12 minutes')
    expect(warning.classes()).toContain('text-yoto-orange-dark')
    expect(warning.attributes('role')).toBeUndefined()
    expect(wrapper.find('[data-test="last-progress"]').exists()).toBe(false)
  })

  it('drops the warning when progress comes back', async () => {
    const wrapper = await mountWith(running({ lastProgressAt: minutesAgo(15) }))
    expect(wrapper.find('[data-test="no-progress"]').exists()).toBe(true)

    pushLiveUpdate({ status: 'DownloadingAudio', currentStep: 'Cutting chapter 14 of 39' })
    await flushPromises()

    expect(wrapper.find('[data-test="no-progress"]').exists()).toBe(false)
  })

  it('says a queued transfer is waiting to start, with no time and no warning', async () => {
    const wrapper = await mountWith(
      running({ status: 'Pending', currentStep: null, lastProgressAt: minutesAgo(45) }),
    )

    expect(wrapper.get('[data-test="transfer-step"]').text()).toBe('Waiting to start')
    expect(wrapper.find('[data-test="last-progress"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="no-progress"]').exists()).toBe(false)
  })

  it('shows no step, time or warning for a transfer that ended', async () => {
    const wrapper = await mountWith({
      ...transfer('Failed'),
      currentStep: 'Cutting chapter 12 of 39',
      lastProgressAt: minutesAgo(45),
    })

    expect(wrapper.find('[data-test="transfer-step"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="no-progress"]').exists()).toBe(false)
  })

  it('shows the stored values again while the hub is down, not the last live ones', async () => {
    const wrapper = await mountWith(
      running({ currentStep: 'Cutting chapter 12 of 39', lastProgressAt: minutesAgo(1) }),
    )
    pushLiveUpdate({ status: 'DownloadingAudio', currentStep: 'Cutting chapter 13 of 39' })
    await flushPromises()

    isConnected().value = false
    await flushPromises()

    expect(wrapper.get('[data-test="transfer-step"]').text()).toBe('Cutting chapter 12 of 39')
    expect(wrapper.get('[data-test="last-progress"]').text()).toBe('Last progress 1m ago')
  })

  it("shows a thin bar for the current track's percent while Yoto transcodes it", async () => {
    const wrapper = await mountWith(transfer('UploadingToYoto', 1, 3))
    expect(wrapper.find('[data-test="track-progress"]').exists()).toBe(false)

    ;(signalR.trackStates as unknown as Ref<Record<string, unknown>>).value = {
      [TRANSFER_ID]: { 'track-1': { phase: 'Transcoding', percent: 45 } },
    }
    await flushPromises()

    const bar = wrapper.get('[data-test="track-progress"]')
    expect(bar.attributes('role')).toBe('progressbar')
    expect(bar.attributes('aria-valuenow')).toBe('45')
    expect(bar.attributes('aria-label')).toBe('Track 2 of 3, Chapter 2')
    expect(bar.get('div').attributes('style')).toContain('width: 45%')
  })

  it('announces no step change', async () => {
    const wrapper = await mountWith(running())

    pushLiveUpdate({ status: 'DownloadingAudio', currentStep: 'Cutting chapter 1 of 39' })
    await flushPromises()
    pushLiveUpdate({ status: 'DownloadingAudio', currentStep: 'Cutting chapter 2 of 39' })
    await flushPromises()

    expect(wrapper.get('[data-test="live-announcement"]').text()).toBe('')
  })

  describe('card sets', () => {
    function queued(): CardSetSend {
      const set = cardSet('Sending')
      return { ...set, cards: set.cards.map((c) => ({ ...c, status: 'Queued' as const })) }
    }

    function pushCard(update: Partial<CardSetProgressUpdate>) {
      ;(signalR.cardSetUpdate as unknown as Ref<CardSetProgressUpdate>).value = {
        cardSetId: SET_ID,
        playlistId: 'card-1',
        cardIndex: 0,
        status: 'Transferring',
        errorMessage: null,
        ...update,
      }
    }

    it('says a set whose cards are all queued is waiting to start, not sending', async () => {
      const wrapper = await mountWith(null, [queued()])

      const row = wrapper.get('[data-test="card-set"]')
      expect(row.get('[data-test="card-set-status"]').text()).toBe('Waiting to start')
      expect(row.find('[data-test="activity-dot"]').exists()).toBe(false)
      expect(row.find('[data-test="card-set-step"]').exists()).toBe(false)
    })

    it('says which card is going, with its stored step and last progress', async () => {
      const set = cardSet('Sending')
      set.cards[0] = {
        ...set.cards[0],
        currentStep: 'Book 2 of 5: uploading track 4 of 9',
        lastProgressAt: minutesAgo(2),
      }
      const wrapper = await mountWith(null, [set])

      const row = wrapper.get('[data-test="card-set"]')
      expect(row.get('[data-test="card-set-status"]').text()).toBe('Sending')
      expect(row.get('[data-test="card-set-step"]').text()).toBe(
        'Sending card 1 of 2 · Book 2 of 5: uploading track 4 of 9',
      )
      expect(row.get('[data-test="last-progress"]').text()).toBe('Last progress 2m ago')
    })

    it('moves from waiting to sending on the first push, and shows each pushed step', async () => {
      const wrapper = await mountWith(null, [queued()])

      pushCard({ currentStep: 'Book 1 of 5: downloading from Audiobookshelf' })
      await flushPromises()

      const row = wrapper.get('[data-test="card-set"]')
      expect(row.get('[data-test="card-set-status"]').text()).toBe('Sending')
      expect(row.get('[data-test="card-set-step"]').text()).toBe(
        'Sending card 1 of 2 · Book 1 of 5: downloading from Audiobookshelf',
      )
      expect(row.get('[data-test="last-progress"]').text()).toBe('Last progress just now')
      expect(wrapper.get('[data-test="live-announcement"]').text()).toBe('')
    })

    it('does not take a card back from On Yoto for a step push that arrives late', async () => {
      const wrapper = await mountWith(null, [cardSet('Sending')])
      pushCard({ status: 'Transferred' })
      await flushPromises()

      pushCard({ currentStep: 'Creating the Yoto card' })
      await flushPromises()
      await wrapper.get('[data-test="card-set"] button').trigger('click')

      expect(wrapper.findAll('[data-test="card-status"]')[0].text()).toBe('On Yoto')
    })

    it('warns when the card being sent has made no progress for 10 minutes', async () => {
      const set = cardSet('Sending')
      set.cards[0] = { ...set.cards[0], lastProgressAt: minutesAgo(11) }
      const wrapper = await mountWith(null, [set])

      expect(wrapper.get('[data-test="card-set"] [data-test="no-progress"]').text()).toBe(
        'No progress for 11 minutes',
      )
    })

    it('uses no text lighter than gray-500 in any of these states', async () => {
      const set = cardSet('Sending')
      set.cards[0] = { ...set.cards[0], lastProgressAt: minutesAgo(11) }
      const wrapper = await mountWith(running({ lastProgressAt: minutesAgo(12) }), [
        set,
        { ...queued(), id: 'set-2' },
      ])

      expect(wrapper.html()).not.toMatch(/text-gray-[34]00/)
    })
  })
})

describe('TransfersView pagination', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useConnectionStore().userConnectionId = 'c1'
    vi.mocked(cardSetApi.sends).mockResolvedValue({ data: { sets: [], olderCount: 0 } } as never)
  })

  async function mountManyPages() {
    vi.mocked(transferApi.getTransfers).mockResolvedValue({
      data: { results: [transfer('Completed')], total: 45 },
    } as never)
    const wrapper = mount(TransfersView, {
      attachTo: document.body,
      global: { stubs: { 'router-link': RouterLinkStub } },
    })
    await flushPromises()
    return wrapper
  }

  const button = (wrapper: Awaited<ReturnType<typeof mountManyPages>>, name: string) =>
    wrapper.findAll('[data-test="pagination"] button').find((b) => b.text() === name)!

  it('wraps the row on a narrow screen instead of spacing it in one line', async () => {
    const wrapper = await mountManyPages()

    const row = wrapper.get('[data-test="pagination"]')
    expect(row.classes()).toEqual(expect.arrayContaining(['flex-wrap', 'gap-2', 'justify-center']))
    expect(row.classes()).not.toContain('space-x-2')
    expect(row.text()).toContain('Page 1 of 3')
  })

  it('moves to the top of the list once the next page has loaded', async () => {
    const wrapper = await mountManyPages()
    const results = wrapper.get('[data-test="transfer-results"]')
    expect(results.attributes('tabindex')).toBe('-1')
    const scrollIntoView = vi.fn()
    results.element.scrollIntoView = scrollIntoView

    let resolvePage!: (value: unknown) => void
    vi.mocked(transferApi.getTransfers).mockReturnValueOnce(
      new Promise((resolve) => (resolvePage = resolve)) as never,
    )
    await button(wrapper, 'Next').trigger('click')

    // Not before the page is in: the list is still the spinner.
    expect(scrollIntoView).not.toHaveBeenCalled()
    expect(document.activeElement).not.toBe(results.element)

    resolvePage({ data: { results: [transfer('Failed')], total: 45 } })
    await flushPromises()

    expect(vi.mocked(transferApi.getTransfers).mock.lastCall![0]).toBe(1)
    expect(scrollIntoView).toHaveBeenCalledWith({ block: 'start' })
    expect(document.activeElement).toBe(results.element)
    expect(wrapper.get('[data-test="pagination"]').text()).toContain('Page 2 of 3')
  })

  it('moves to the top of the list after Previous too', async () => {
    const wrapper = await mountManyPages()
    const results = wrapper.get('[data-test="transfer-results"]')
    results.element.scrollIntoView = vi.fn()
    await button(wrapper, 'Next').trigger('click')
    await flushPromises()
    ;(document.activeElement as HTMLElement | null)?.blur()

    await button(wrapper, 'Previous').trigger('click')
    await flushPromises()

    expect(vi.mocked(transferApi.getTransfers).mock.lastCall![0]).toBe(0)
    expect(document.activeElement).toBe(results.element)
  })
})
