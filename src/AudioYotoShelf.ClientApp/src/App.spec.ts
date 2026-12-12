import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import api, { authApi } from '@/services/api'
import { useToast } from '@/composables/useToast'
import App from '@/App.vue'

vi.mock('@/services/api', () => ({
  default: { interceptors: { response: { use: vi.fn() } } },
  authApi: {
    getConnectionStatus: vi.fn(),
    logout: vi.fn(() => Promise.resolve({ data: {} })),
  },
}))

/** A router whose first navigation, triggered when the app mounts, is to `address`. */
function createTestRouter(address: string) {
  const Blank = { template: '<div />' }
  const history = createMemoryHistory()
  history.replace(address)
  return createRouter({
    history,
    routes: [
      { path: '/setup', name: 'setup', component: Blank },
      { path: '/library', name: 'library', component: Blank },
    ],
  })
}

describe('App', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    vi.mocked(authApi.getConnectionStatus).mockRejectedValue(new Error('401'))
  })

  it('leaves someone who is not connected on the setup page with its query intact', async () => {
    // The server sends a person back to /setup?sso=expired when single sign-on did not connect
    // them. Being sent to /setup again would drop the query and, with it, the reason.
    // As in the browser, the app mounts while the router's first navigation is still resolving.
    const router = createTestRouter('/setup?sso=expired')

    mount(App, {
      global: {
        plugins: [router],
        stubs: { AppNav: true, ToastContainer: true, ConfirmDialog: true },
      },
    })
    await flushPromises()

    expect(router.currentRoute.value.fullPath).toBe('/setup?sso=expired')
  })

  it('still sends someone who is not connected to setup from anywhere else', async () => {
    const router = createTestRouter('/library')

    mount(App, {
      global: {
        plugins: [router],
        stubs: { AppNav: true, ToastContainer: true, ConfirmDialog: true },
      },
    })
    await flushPromises()

    expect(router.currentRoute.value.name).toBe('setup')
  })

  describe('server error toast', () => {
    async function mountAndGetErrorHandler() {
      mount(App, {
        global: {
          plugins: [createTestRouter('/setup')],
          stubs: { AppNav: true, ToastContainer: true, ConfirmDialog: true },
        },
      })
      await flushPromises()
      const [, onError] = vi.mocked(api.interceptors.response.use).mock.calls.at(-1)!
      return onError as (error: unknown) => Promise<never>
    }

    const serverError = (config: Record<string, unknown>) => ({
      config: { url: '/libraries', ...config },
      response: { status: 500 },
    })

    beforeEach(() => {
      useToast().toasts.value = []
    })

    it('toasts a 5xx', async () => {
      const onError = await mountAndGetErrorHandler()

      await expect(onError(serverError({}))).rejects.toBeDefined()

      expect(useToast().toasts.value.map((t) => t.message)).toEqual([
        'Server error. Please try again later.',
      ])
    })

    it('does not toast a 5xx for a request whose page shows its own error', async () => {
      const onError = await mountAndGetErrorHandler()

      await expect(onError(serverError({ silentErrors: true }))).rejects.toBeDefined()

      expect(useToast().toasts.value).toEqual([])
    })
  })

  describe('focus after a navigation', () => {
    /** Signed in, on /library, with pages that have a heading, none, or take a query. */
    async function mountSignedIn() {
      vi.mocked(authApi.getConnectionStatus).mockResolvedValue({
        data: { absConnected: true, yotoConnected: true, username: 'reader', isAdmin: false },
      } as never)
      const page = (heading: string | null) => ({
        template: heading ? `<div><h1>${heading}</h1><button>Act</button></div>` : '<div />',
      })
      const history = createMemoryHistory()
      history.replace('/library')
      const router = createRouter({
        history,
        routes: [
          { path: '/setup', name: 'setup', component: page('Connect') },
          { path: '/library', name: 'library', component: page('Library') },
          { path: '/transfers', name: 'transfers', component: page('Transfers') },
          { path: '/blank', name: 'blank', component: page(null) },
        ],
      })
      const wrapper = mount(App, {
        attachTo: document.body,
        global: {
          plugins: [router],
          stubs: { AppNav: true, ToastContainer: true, ConfirmDialog: true },
        },
      })
      await flushPromises()
      return { wrapper, router }
    }

    it('leaves focus alone on the first load', async () => {
      const { wrapper } = await mountSignedIn()

      expect(document.activeElement).toBe(document.body)
      wrapper.unmount()
    })

    it("moves focus to the new page's heading after a navigation", async () => {
      const { wrapper, router } = await mountSignedIn()

      await router.push('/transfers')
      await flushPromises()

      expect(document.activeElement?.tagName).toBe('H1')
      expect(document.activeElement?.textContent).toBe('Transfers')
      expect(document.activeElement?.getAttribute('tabindex')).toBe('-1')
      wrapper.unmount()
    })

    it('moves focus to main when the page has no heading', async () => {
      const { wrapper, router } = await mountSignedIn()

      await router.push('/blank')
      await flushPromises()

      expect(document.activeElement).toBe(wrapper.find('main#main').element)
      wrapper.unmount()
    })

    it('keeps focus where it is when only the query changes', async () => {
      const { wrapper, router } = await mountSignedIn()
      const button = wrapper.find('main button').element as HTMLButtonElement
      button.focus()

      await router.push('/library?search=hobbit')
      await flushPromises()

      expect(document.activeElement).toBe(button)
      wrapper.unmount()
    })

    it('starts with a skip link that moves focus to the main content', async () => {
      const { wrapper } = await mountSignedIn()

      const first = wrapper.element.querySelector('a, button, [tabindex]:not([tabindex="-1"])')
      expect(first?.textContent?.trim()).toBe('Skip to content')
      expect(first?.getAttribute('href')).toBe('#main')
      expect(wrapper.find('main').attributes('tabindex')).toBe('-1')

      await wrapper.find('a[href="#main"]').trigger('click')

      expect(document.activeElement?.textContent).toBe('Library')
      wrapper.unmount()
    })
  })
})
