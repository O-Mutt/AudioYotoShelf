import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AxiosError, AxiosHeaders } from 'axios'
import { authApi, cardsApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import { useConfirm } from '@/composables/useConfirm'
import type { ConnectionStatus, YotoCardDetail, YotoCardSummary } from '@/types'
import CardsView from '@/views/CardsView.vue'

enableAutoUnmount(afterEach)

vi.mock('@/services/api', () => ({
  cardsApi: { getCards: vi.fn(), getCard: vi.fn(), deleteCard: vi.fn() },
  authApi: { getConnectionStatus: vi.fn(), logout: vi.fn(), getYotoAuthUrl: vi.fn() },
}))

const { replace, route } = vi.hoisted(() => ({
  replace: vi.fn(),
  route: { query: {} as Record<string, string> },
}))

vi.mock('vue-router', () => ({
  useRouter: () => ({ replace }),
  useRoute: () => route,
}))

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }))
vi.mock('@/composables/useToast', () => ({ useToast: () => toast }))

const api = vi.mocked(cardsApi)

const RouterLinkStub = {
  props: ['to'],
  template: '<a :data-to="to"><slot /></a>',
}

function summary(cardId: string, extra: Partial<YotoCardSummary> = {}): YotoCardSummary {
  return {
    cardId,
    title: null,
    metadata: null,
    chapterCount: 0,
    trackCount: 0,
    fromAudioYotoShelf: false,
    sourceBookTitle: null,
    sourceBookAuthor: null,
    ...extra,
  }
}

function detail(cardId: string, chapterTitles: string[]): YotoCardDetail {
  return {
    cardId,
    metadata: null,
    content: {
      playbackType: null,
      chapters: chapterTitles.map((title, i) => ({
        key: `${cardId}-${i}`,
        title,
        tracks: [],
        display: null,
      })),
    },
  }
}

function httpError(status: number, message = 'Server unavailable', code?: string) {
  return new AxiosError(message, String(status), undefined, undefined, {
    status,
    statusText: '',
    headers: {},
    config: { headers: new AxiosHeaders() },
    data: { message, code },
  })
}

/** A promise the test settles by hand, to hold a request in flight. */
function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((r) => (resolve = r))
  return { promise, resolve }
}

async function mountView() {
  const wrapper = mount(CardsView, { global: { stubs: { 'router-link': RouterLinkStub } } })
  await flushPromises()
  return wrapper
}

const toggles = (wrapper: Awaited<ReturnType<typeof mountView>>) =>
  wrapper.findAll('[data-test="card-toggle"]')

describe('CardsView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    route.query = {}
    const connection = useConnectionStore()
    connection.userConnectionId = 'c1'
    connection.status = { yotoConnected: true, absConnected: true } as ConnectionStatus
  })

  it('opens and closes a card from a native button that says whether it is expanded', async () => {
    api.getCards.mockResolvedValue({ data: [summary('a', { title: 'Bluey' })] } as never)
    api.getCard.mockResolvedValue({ data: detail('a', ['Chapter One']) } as never)
    const wrapper = await mountView()

    const toggle = toggles(wrapper)[0]!
    // A real <button type="button"> is what makes Enter and Space open it.
    expect(toggle.element.tagName).toBe('BUTTON')
    expect(toggle.attributes('type')).toBe('button')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    const panelId = toggle.attributes('aria-controls')!

    await toggle.trigger('click')
    await flushPromises()

    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(wrapper.find(`#${panelId}`).text()).toContain('Chapter One')

    await toggle.trigger('click')
    await flushPromises()

    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(wrapper.find(`#${panelId}`).exists()).toBe(false)
  })

  it('shows an error with a retry, not the empty state, when the cards fail to load', async () => {
    api.getCards.mockRejectedValueOnce(httpError(500))
    const wrapper = await mountView()

    expect(wrapper.find('[data-test="load-error"]').text()).toContain('Server unavailable')
    expect(wrapper.text()).not.toContain('No MYO cards yet')

    api.getCards.mockResolvedValueOnce({ data: [summary('a', { title: 'Bluey' })] } as never)
    await wrapper.find('[data-test="retry"]').trigger('click')
    await flushPromises()

    expect(api.getCards).toHaveBeenCalledTimes(2)
    expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="card-name"]').text()).toBe('Bluey')
  })

  it('shows the empty state only after a load that found no cards', async () => {
    api.getCards.mockResolvedValue({ data: [] } as never)
    const wrapper = await mountView()

    expect(wrapper.find('[data-test="cards-empty"]').text()).toContain('No MYO cards yet')
    expect(wrapper.find('[data-test="load-error"]').exists()).toBe(false)
  })

  it('stops loading when there is no connection to load cards for', async () => {
    useConnectionStore().userConnectionId = null
    const wrapper = await mountView()

    expect(api.getCards).not.toHaveBeenCalled()
    expect(wrapper.find('[role="status"]').exists()).toBe(false)
  })

  it('never shows one card’s details under another opened after it', async () => {
    api.getCards.mockResolvedValue({
      data: [summary('a', { title: 'Card A' }), summary('b', { title: 'Card B' })],
    } as never)
    const slowA = deferred<{ data: YotoCardDetail }>()
    api.getCard.mockImplementation(((id: string) =>
      id === 'a'
        ? slowA.promise
        : Promise.resolve({ data: detail('b', ['Chapter of B']) })) as never)
    const wrapper = await mountView()

    await toggles(wrapper)[0]!.trigger('click')
    await toggles(wrapper)[1]!.trigger('click')
    await flushPromises()
    slowA.resolve({ data: detail('a', ['Chapter of A']) })
    await flushPromises()

    const panel = wrapper.find('[data-test="card-detail"]')
    expect(panel.text()).toContain('Chapter of B')
    expect(panel.text()).not.toContain('Chapter of A')
    expect(toggles(wrapper)[0]!.attributes('aria-expanded')).toBe('false')
  })

  it('shows a details error with a retry inside the panel', async () => {
    api.getCards.mockResolvedValue({ data: [summary('a', { title: 'Bluey' })] } as never)
    api.getCard.mockRejectedValueOnce(httpError(502, 'Yoto did not answer'))
    const wrapper = await mountView()

    await toggles(wrapper)[0]!.trigger('click')
    await flushPromises()

    const panel = wrapper.find('[data-test="card-detail"]')
    expect(panel.find('[data-test="load-error"]').text()).toContain('Yoto did not answer')

    api.getCard.mockResolvedValueOnce({ data: detail('a', ['Chapter One']) } as never)
    await panel.find('[data-test="retry"]').trigger('click')
    await flushPromises()

    expect(api.getCard).toHaveBeenCalledTimes(2)
    expect(wrapper.find('[data-test="card-detail"]').text()).toContain('Chapter One')
  })

  it('announces the details while they load, and says when a card has no chapters', async () => {
    api.getCards.mockResolvedValue({ data: [summary('a', { title: 'Bluey' })] } as never)
    const pending = deferred<{ data: YotoCardDetail }>()
    api.getCard.mockReturnValueOnce(pending.promise as never)
    const wrapper = await mountView()

    await toggles(wrapper)[0]!.trigger('click')
    expect(wrapper.find('[data-test="card-detail"] [role="status"]').text()).toBe(
      'Loading details...',
    )

    pending.resolve({ data: detail('a', []) })
    await flushPromises()

    expect(wrapper.find('[data-test="no-chapters"]').text()).toBe('This card has no chapters')
  })

  it('names the card in the delete dialog as the list does', async () => {
    api.getCards.mockResolvedValue({
      data: [
        summary('a', {
          title: 'Bluey',
          sourceBookTitle: 'Bluey: The Book',
          metadata: {
            description: 'A long description of the card',
            author: null,
            category: null,
            genre: null,
            languages: null,
            minAge: null,
            maxAge: null,
            readBy: null,
            cover: null,
          },
        }),
      ],
    } as never)
    api.getCard.mockResolvedValue({ data: detail('a', ['Chapter One']) } as never)
    const wrapper = await mountView()
    const { options, handleCancel } = useConfirm()

    await toggles(wrapper)[0]!.trigger('click')
    await flushPromises()
    await wrapper.find('[data-test="delete-card"]').trigger('click')

    expect(wrapper.find('[data-test="card-name"]').text()).toBe('Bluey')
    expect(options.value.message).toContain('"Bluey"')
    handleCancel()
  })

  it('wraps the meta row and spells out chapters', async () => {
    api.getCards.mockResolvedValue({
      data: [summary('a', { title: 'Bluey', chapterCount: 1, trackCount: 12 })],
    } as never)
    const wrapper = await mountView()

    const meta = wrapper.find('[data-test="card-meta"]')
    expect(meta.classes()).toContain('flex-wrap')
    expect(meta.text()).toContain('1 chapter')
    expect(meta.text()).toContain('12 tracks')
    expect(meta.text()).not.toContain('ch.')
  })

  it('sends a person without Yoto to the Setup page and says so', async () => {
    useConnectionStore().status = { yotoConnected: false } as ConnectionStatus
    api.getCards.mockResolvedValue({ data: [] } as never)
    const wrapper = await mountView()

    expect(wrapper.text()).toContain('on the Setup page')
    expect(wrapper.text()).not.toContain('in Settings')
    expect(wrapper.find('[data-to="/setup"]').text()).toBe('Connect Yoto')
  })

  describe('Yoto session expired', () => {
    const expired = () => httpError(403, 'Your Yoto session has expired.', 'yoto_session_expired')

    beforeEach(() => {
      // The page reloads the status after a refusal; the server then reports the reconnect state.
      vi.mocked(authApi.getConnectionStatus).mockResolvedValue({
        data: { id: 'c1', absConnected: true, yotoConnected: true, yotoNeedsReconnect: true },
      } as never)
    })

    it('reloads the status so the nav and Settings also ask to reconnect, without logging out', async () => {
      api.getCards.mockRejectedValue(expired())
      const wrapper = await mountView()

      expect(authApi.getConnectionStatus).toHaveBeenCalledTimes(1)
      expect(useConnectionStore().yotoNeedsReconnect).toBe(true)
      expect(authApi.logout).not.toHaveBeenCalled()
      expect(wrapper.text()).toContain('Yoto session expired')
    })

    it('does not reload the status when it already asks to reconnect', async () => {
      useConnectionStore().status = {
        yotoConnected: true,
        yotoNeedsReconnect: true,
      } as ConnectionStatus
      api.getCards.mockRejectedValue(expired())
      await mountView()

      expect(authApi.getConnectionStatus).not.toHaveBeenCalled()
    })

    it('reloads a stale reconnect state once the cards load, as the server renewed the session', async () => {
      useConnectionStore().status = {
        yotoConnected: true,
        yotoNeedsReconnect: true,
      } as ConnectionStatus
      vi.mocked(authApi.getConnectionStatus).mockResolvedValue({
        data: { id: 'c1', absConnected: true, yotoConnected: true, yotoNeedsReconnect: false },
      } as never)
      api.getCards.mockResolvedValue({ data: [] } as never)
      await mountView()

      expect(authApi.getConnectionStatus).toHaveBeenCalledTimes(1)
      expect(useConnectionStore().yotoNeedsReconnect).toBe(false)
    })

    it('offers Reconnect Yoto, which goes straight to Yoto and back to Cards', async () => {
      api.getCards.mockRejectedValue(expired())
      vi.mocked(authApi.getYotoAuthUrl).mockReturnValue(new Promise(() => {}))
      const wrapper = await mountView()

      expect(wrapper.text()).toContain('Yoto session expired')
      expect(wrapper.find('[data-test="cards-count"]').exists()).toBe(false)
      expect(wrapper.find('[data-to="/settings"]').exists()).toBe(false)
      const button = wrapper.find('[data-test="cards-reconnect-yoto"]')
      expect(button.element.tagName).toBe('BUTTON')
      expect(button.classes()).toContain('btn-primary')

      await button.trigger('click')
      await flushPromises()

      expect(authApi.getYotoAuthUrl).toHaveBeenCalledWith('cards')
      expect(button.text()).toBe('Opening Yoto…')
      expect(button.attributes('disabled')).toBeDefined()
    })

    it('shows why Yoto could not be opened and brings the button back', async () => {
      api.getCards.mockRejectedValue(expired())
      vi.mocked(authApi.getYotoAuthUrl).mockRejectedValue(new Error('Network Error'))
      const wrapper = await mountView()

      await wrapper.find('[data-test="cards-reconnect-yoto"]').trigger('click')
      await flushPromises()

      expect(wrapper.find('[data-test="cards-yoto-start-error"]').text()).toBe('Network Error')
      expect(wrapper.find('[data-test="cards-reconnect-yoto"]').text()).toBe('Reconnect Yoto')
    })

    it('shows Yoto not connected when Yoto was disconnected since the status loaded', async () => {
      api.getCards.mockRejectedValue(httpError(403, 'Yoto is not connected.', 'yoto_not_connected'))
      vi.mocked(authApi.getConnectionStatus).mockResolvedValue({
        data: { id: 'c1', absConnected: true, yotoConnected: false },
      } as never)
      const wrapper = await mountView()

      expect(authApi.getConnectionStatus).toHaveBeenCalled()
      expect(wrapper.text()).toContain('Yoto not connected')
      expect(wrapper.text()).not.toContain('Yoto session expired')
    })

    it('treats a 403 without a Yoto code as a load error', async () => {
      api.getCards.mockRejectedValue(httpError(403, 'Forbidden'))
      const wrapper = await mountView()

      expect(wrapper.find('[data-test="load-error"]').text()).toContain('Forbidden')
      expect(wrapper.text()).not.toContain('Yoto session expired')
    })

    it('says Yoto is connected after coming back from Yoto, and clears the address', async () => {
      route.query = { yoto: 'connected' }
      api.getCards.mockResolvedValue({ data: [] } as never)
      await mountView()

      expect(toast.success).toHaveBeenCalledWith('Yoto connected')
      expect(replace).toHaveBeenCalledWith({ query: {} })
    })

    it('shows the reason Yoto refused the sign-in after coming back', async () => {
      route.query = { yotoError: 'access denied' }
      api.getCards.mockRejectedValue(expired())
      const wrapper = await mountView()

      const error = wrapper.find('[data-test="cards-yoto-error"]')
      expect(error.text()).toBe('Yoto sign-in failed: access denied')
      expect(error.attributes('role')).toBe('alert')
    })
  })
})
