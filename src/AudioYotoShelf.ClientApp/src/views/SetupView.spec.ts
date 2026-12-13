import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { authApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import type { ConnectionStatus } from '@/types'
import SetupView from '@/views/SetupView.vue'

const { route, replace } = vi.hoisted(() => ({
  route: { query: {} as Record<string, string> },
  replace: vi.fn(),
}))

vi.mock('vue-router', () => ({
  useRouter: () => ({ push: vi.fn(), replace }),
  useRoute: () => route,
}))

vi.mock('@/services/api', () => ({
  authApi: {
    getAbsConnectOptions: vi.fn(),
    connectAbs: vi.fn(),
    getConnectionStatus: vi.fn(),
    getYotoAuthUrl: vi.fn(),
    logout: vi.fn(() => Promise.resolve({ data: {} })),
  },
}))

async function mountWithServerUrlLocked(isServerUrlLocked: boolean) {
  vi.mocked(authApi.getAbsConnectOptions).mockResolvedValue({
    data: { isServerUrlLocked },
  } as never)
  const wrapper = mount(SetupView)
  await flushPromises()
  return wrapper
}

async function mountWithFailedOptions() {
  vi.mocked(authApi.getAbsConnectOptions).mockRejectedValue(new Error('404'))
  const wrapper = mount(SetupView)
  await flushPromises()
  return wrapper
}

describe('SetupView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    route.query = {}
    vi.mocked(authApi.connectAbs).mockResolvedValue({ data: { userConnectionId: 'c1' } } as never)
    vi.mocked(authApi.getConnectionStatus).mockRejectedValue(new Error('401'))
  })

  it('asks for the server URL when the server has none configured', async () => {
    const wrapper = await mountWithServerUrlLocked(false)

    expect(wrapper.find('[data-test="abs-url"]').exists()).toBe(true)
  })

  it('hides the server URL when the server has one configured', async () => {
    const wrapper = await mountWithServerUrlLocked(true)

    expect(wrapper.find('[data-test="abs-url"]').exists()).toBe(false)
  })

  it('connects with only an API key when that method is chosen on a locked server', async () => {
    const wrapper = await mountWithServerUrlLocked(true)

    await wrapper.find('[data-test="other-methods"]').trigger('click')
    await wrapper.find('[data-test="method-api-key"]').trigger('click')
    await wrapper.find('[data-test="abs-api-key"]').setValue('abs-key')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(authApi.connectAbs).toHaveBeenCalledWith({ apiKey: 'abs-key' })
  })

  it('never sends a guessed server URL when the options call fails', async () => {
    // Defaulting to localhost here made a locked server reject the connect with a 400 the person
    // could do nothing about. The field is theirs to fill in.
    const wrapper = await mountWithFailedOptions()

    expect(wrapper.find('[data-test="abs-url"]').exists()).toBe(true)
    expect(wrapper.find<HTMLInputElement>('[data-test="abs-url"]').element.value).toBe('')

    await wrapper.find('[data-test="abs-username"]').setValue('alice')
    await wrapper.find('[data-test="abs-password"]').setValue('pw')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(authApi.connectAbs).not.toHaveBeenCalled()
    expect(wrapper.find('[data-test="abs-error"]').text()).toContain('server URL')
  })

  it('fills in the server URL Settings passed for a change of account', async () => {
    route.query = { absUrl: 'https://abs.example.com' }
    const wrapper = await mountWithServerUrlLocked(false)

    expect(wrapper.find<HTMLInputElement>('[data-test="abs-url"]').element.value).toBe(
      'https://abs.example.com',
    )
    await wrapper.find('[data-test="abs-username"]').setValue('bob')
    await wrapper.find('[data-test="abs-password"]').setValue('pw')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(authApi.connectAbs).toHaveBeenCalledWith({
      baseUrl: 'https://abs.example.com',
      username: 'bob',
      password: 'pw',
    })
  })

  it('names the sign-in methods short enough to fit on one line on a phone', async () => {
    const wrapper = await mountWithServerUrlLocked(false)

    // "Username & password" wrapped to two lines at 375px.
    expect(wrapper.find('[data-test="method-password"]').text()).toBe('Password')
    expect(wrapper.find('[data-test="method-api-key"]').text()).toBe('API key')
  })

  it('connects with username and password by default', async () => {
    const wrapper = await mountWithServerUrlLocked(false)

    await wrapper.find('[data-test="abs-url"]').setValue('http://abs.local')
    await wrapper.find('[data-test="abs-username"]').setValue('alice')
    await wrapper.find('[data-test="abs-password"]').setValue('pw')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(authApi.connectAbs).toHaveBeenCalledWith({
      baseUrl: 'http://abs.local',
      username: 'alice',
      password: 'pw',
    })
  })
  describe('single sign-on', () => {
    it('offers single sign-on first when the server is locked, with the form out of the way', async () => {
      const wrapper = await mountWithServerUrlLocked(true)

      expect(wrapper.find('[data-test="sso-connect"]').exists()).toBe(true)
      expect(wrapper.find('form').exists()).toBe(false)
    })

    it('sends the browser to the start endpoint, so nothing is typed', async () => {
      const wrapper = await mountWithServerUrlLocked(true)

      // A plain link: this is a top-level navigation to Authentik and back, not an API call.
      expect(wrapper.find('[data-test="sso-connect"]').attributes('href')).toBe(
        '/api/auth/abs/sso/start',
      )
    })

    it('does not offer single sign-on when the server is not locked', async () => {
      const wrapper = await mountWithServerUrlLocked(false)

      expect(wrapper.find('[data-test="sso-connect"]').exists()).toBe(false)
      expect(wrapper.find('form').exists()).toBe(true)
      expect(wrapper.find('[data-test="other-methods"]').exists()).toBe(false)
    })

    it('does not offer single sign-on when the options call fails', async () => {
      const wrapper = await mountWithFailedOptions()

      expect(wrapper.find('[data-test="sso-connect"]').exists()).toBe(false)
    })

    it('reveals the password form behind a button that names the other methods', async () => {
      const wrapper = await mountWithServerUrlLocked(true)

      const other = wrapper.find('[data-test="other-methods"]')
      expect(other.text()).toBe('Sign in with a password or API key instead')
      expect(other.classes()).toEqual(
        expect.arrayContaining(['focus-visible:outline-2', 'focus-visible:outline-yoto-blue']),
      )
      await other.trigger('click')

      expect(wrapper.find('[data-test="abs-username"]').exists()).toBe(true)
    })

    it('still connects with username and password once the other methods are shown', async () => {
      const wrapper = await mountWithServerUrlLocked(true)

      await wrapper.find('[data-test="other-methods"]').trigger('click')
      await wrapper.find('[data-test="abs-username"]').setValue('alice')
      await wrapper.find('[data-test="abs-password"]').setValue('pw')
      await wrapper.find('form').trigger('submit')
      await flushPromises()

      expect(authApi.connectAbs).toHaveBeenCalledWith({ username: 'alice', password: 'pw' })
    })

    it('says the sign-in expired and keeps single sign-on ready to try again', async () => {
      route.query = { sso: 'expired' }

      const wrapper = await mountWithServerUrlLocked(true)

      const notice = wrapper.get('[data-test="sso-notice"]')
      expect(notice.text()).toContain('expired')
      expect(notice.classes()).toContain('text-yoto-orange-dark')
      expect(wrapper.find('[data-test="sso-connect"]').exists()).toBe(true)
    })

    it('says single sign-on is unavailable and shows the other methods straight away', async () => {
      route.query = { sso: 'unavailable' }

      const wrapper = await mountWithServerUrlLocked(true)

      expect(wrapper.find('[data-test="sso-notice"]').text()).toContain('API key or password')
      expect(wrapper.find('[data-test="abs-username"]').exists()).toBe(true)
    })

    it('shows no notice on an ordinary visit', async () => {
      const wrapper = await mountWithServerUrlLocked(true)

      expect(wrapper.find('[data-test="sso-notice"]').exists()).toBe(false)
    })
  })

  describe('accessibility', () => {
    it.each(['abs-url', 'abs-username', 'abs-password'])(
      'ties a label to the %s input',
      async (id) => {
        const wrapper = await mountWithServerUrlLocked(false)

        expect(wrapper.find(`#${id}`).exists()).toBe(true)
        expect(wrapper.find(`label[for="${id}"]`).exists()).toBe(true)
      },
    )

    it('ties a label and its help text to the API key input', async () => {
      const wrapper = await mountWithServerUrlLocked(false)

      await wrapper.find('[data-test="method-api-key"]').trigger('click')

      const input = wrapper.find('#abs-api-key')
      expect(wrapper.find('label[for="abs-api-key"]').exists()).toBe(true)
      expect(input.attributes('aria-describedby')).toBe('abs-api-key-help')
      expect(wrapper.find('#abs-api-key-help').text()).toContain('single sign-on')
      expect(input.attributes('autocomplete')).toBe('off')
    })

    it('gives password managers the hints they need', async () => {
      const wrapper = await mountWithServerUrlLocked(false)

      expect(wrapper.find('#abs-url').attributes('autocomplete')).toBe('url')
      expect(wrapper.find('#abs-username').attributes('autocomplete')).toBe('username')
      expect(wrapper.find('#abs-password').attributes('autocomplete')).toBe('current-password')
    })

    it('announces a missing URL and marks the URL field invalid', async () => {
      const wrapper = await mountWithServerUrlLocked(false)

      await wrapper.find('form').trigger('submit')

      const error = wrapper.find('[data-test="abs-error"]')
      expect(error.attributes('role')).toBe('alert')
      expect(wrapper.find('#abs-url').attributes('aria-invalid')).toBe('true')
      expect(wrapper.find('#abs-url').attributes('aria-describedby')).toBe(error.attributes('id'))
      expect(wrapper.find('#abs-username').attributes('aria-invalid')).toBe('false')
    })

    it('marks the credentials invalid when the server rejects them', async () => {
      vi.mocked(authApi.connectAbs).mockRejectedValue({ response: { data: 'Invalid password' } })
      const wrapper = await mountWithServerUrlLocked(false)

      await wrapper.find('[data-test="abs-url"]').setValue('http://abs.local')
      await wrapper.find('[data-test="abs-username"]').setValue('alice')
      await wrapper.find('[data-test="abs-password"]').setValue('wrong')
      await wrapper.find('form').trigger('submit')
      await flushPromises()

      expect(wrapper.find('[data-test="abs-error"]').text()).toBe('Invalid password')
      expect(wrapper.find('#abs-username').attributes('aria-invalid')).toBe('true')
      expect(wrapper.find('#abs-password').attributes('aria-invalid')).toBe('true')
      expect(wrapper.find('#abs-password').attributes('aria-describedby')).toBe('abs-error')
      expect(wrapper.find('#abs-url').attributes('aria-invalid')).toBe('false')
    })
  })

  describe('focus after connecting', () => {
    function connectedStatus(): ConnectionStatus {
      return {
        id: 'c1',
        username: 'alice',
        absConnected: true,
        audiobookshelfUrl: 'http://abs.local',
        yotoConnected: false,
        yotoNeedsReconnect: false,
        yotoTokenExpiresAt: null,
        defaultLibraryId: null,
        defaultMinAge: 5,
        defaultMaxAge: 10,
        isAdmin: false,
        hangfireDashboardEnabled: false,
      }
    }

    async function submitPassword(wrapper: Awaited<ReturnType<typeof mountWithServerUrlLocked>>) {
      await wrapper.find('[data-test="abs-url"]').setValue('http://abs.local')
      await wrapper.find('[data-test="abs-username"]').setValue('alice')
      await wrapper.find('[data-test="abs-password"]').setValue('pw')
      wrapper.find<HTMLButtonElement>('[type="submit"]').element.focus()
      await wrapper.find('form').trigger('submit')
      await flushPromises()
    }

    it('leaves focus alone when the page loads', async () => {
      vi.mocked(authApi.getAbsConnectOptions).mockResolvedValue({
        data: { isServerUrlLocked: false },
      } as never)
      const wrapper = mount(SetupView, { attachTo: document.body })
      await flushPromises()

      expect(document.activeElement).toBe(document.body)
      wrapper.unmount()
    })

    it('moves focus to the Yoto step heading once Audiobookshelf connects', async () => {
      vi.mocked(authApi.getConnectionStatus).mockResolvedValue({
        data: connectedStatus(),
      } as never)
      vi.mocked(authApi.getAbsConnectOptions).mockResolvedValue({
        data: { isServerUrlLocked: false },
      } as never)
      const wrapper = mount(SetupView, { attachTo: document.body })
      await flushPromises()

      await submitPassword(wrapper)

      const heading = wrapper.find('[data-test="yoto-heading"]')
      expect(heading.attributes('tabindex')).toBe('-1')
      expect(document.activeElement).toBe(heading.element)
      wrapper.unmount()
    })

    it('keeps focus in the form when the connect fails', async () => {
      vi.mocked(authApi.connectAbs).mockRejectedValue({ response: { data: 'Invalid password' } })
      vi.mocked(authApi.getAbsConnectOptions).mockResolvedValue({
        data: { isServerUrlLocked: false },
      } as never)
      const wrapper = mount(SetupView, { attachTo: document.body })
      await flushPromises()

      await submitPassword(wrapper)

      expect(document.activeElement).toBe(wrapper.find('[type="submit"]').element)
      wrapper.unmount()
    })
  })

  describe('show and hide', () => {
    it.each([
      { field: 'abs-password', toggle: 'toggle-password', autocomplete: 'current-password' },
      { field: 'abs-api-key', toggle: 'toggle-api-key', autocomplete: 'off' },
    ])(
      'switches $field between hidden and shown text and keeps what was typed',
      async ({ field, toggle, autocomplete }) => {
        const wrapper = await mountWithServerUrlLocked(false)
        if (field === 'abs-api-key')
          await wrapper.find('[data-test="method-api-key"]').trigger('click')

        const input = () => wrapper.find<HTMLInputElement>(`#${field}`)
        const button = wrapper.find(`[data-test="${toggle}"]`)
        await input().setValue('typed-secret')

        expect(input().attributes('type')).toBe('password')
        expect(button.attributes('type')).toBe('button')
        expect(button.attributes('aria-controls')).toBe(field)
        expect(button.attributes('aria-pressed')).toBe('false')
        expect(button.classes()).toEqual(
          expect.arrayContaining([
            'h-11',
            'min-w-11',
            'focus-visible:outline-2',
            'focus-visible:outline-yoto-blue',
          ]),
        )
        expect(button.text()).toContain('Show')

        await button.trigger('click')

        expect(input().attributes('type')).toBe('text')
        expect(input().attributes('autocomplete')).toBe(autocomplete)
        expect(input().element.value).toBe('typed-secret')
        expect(button.attributes('aria-pressed')).toBe('true')
        expect(button.text()).toContain('Hide')

        await button.trigger('click')

        expect(input().attributes('type')).toBe('password')
        expect(input().element.value).toBe('typed-secret')
        expect(button.attributes('aria-pressed')).toBe('false')
      },
    )

    it('does not submit the form when the toggle is pressed', async () => {
      const wrapper = await mountWithServerUrlLocked(false)

      await wrapper.find('[data-test="toggle-password"]').trigger('click')

      expect(authApi.connectAbs).not.toHaveBeenCalled()
    })
  })

  describe('loading', () => {
    it('shows neither the form nor single sign-on until the connect options load', async () => {
      let resolveOptions: (value: unknown) => void = () => {}
      vi.mocked(authApi.getAbsConnectOptions).mockReturnValue(
        new Promise((resolve) => (resolveOptions = resolve)) as never,
      )
      const wrapper = mount(SetupView)
      await flushPromises()

      expect(wrapper.find('[data-test="options-loading"]').text()).toBe('Checking server…')
      expect(wrapper.find('form').exists()).toBe(false)
      expect(wrapper.find('[data-test="sso-connect"]').exists()).toBe(false)

      resolveOptions({ data: { isServerUrlLocked: true } })
      await flushPromises()

      expect(wrapper.find('[data-test="options-loading"]').exists()).toBe(false)
      expect(wrapper.find('[data-test="sso-connect"]').exists()).toBe(true)
    })
  })

  describe('Yoto step', () => {
    function connectedStatus(overrides: Partial<ConnectionStatus> = {}): ConnectionStatus {
      return {
        id: 'c1',
        username: 'alice',
        absConnected: true,
        audiobookshelfUrl: 'http://abs.local',
        yotoConnected: false,
        yotoNeedsReconnect: false,
        yotoTokenExpiresAt: null,
        defaultLibraryId: null,
        defaultMinAge: 5,
        defaultMaxAge: 10,
        isAdmin: false,
        hangfireDashboardEnabled: false,
        ...overrides,
      }
    }

    it('keeps the card readable and the button disabled before Audiobookshelf connects', async () => {
      const wrapper = await mountWithServerUrlLocked(false)

      expect(wrapper.html()).not.toContain('opacity-50')
      const hint = wrapper.find('[data-test="yoto-hint"]')
      expect(hint.classes()).toContain('text-gray-500')
      const button = wrapper.find('[data-test="yoto-connect"]')
      expect(button.attributes('disabled')).toBeDefined()
      expect(button.attributes('aria-describedby')).toBe(hint.attributes('id'))
    })

    it('says it is opening Yoto while the redirect starts', async () => {
      let resolveUrl: (value: unknown) => void = () => {}
      vi.mocked(authApi.getYotoAuthUrl).mockReturnValue(
        new Promise((resolve) => (resolveUrl = resolve)) as never,
      )
      const wrapper = await mountWithServerUrlLocked(false)
      const store = useConnectionStore()
      store.status = connectedStatus()
      store.userConnectionId = 'c1'
      await flushPromises()

      const button = wrapper.find('[data-test="yoto-connect"]')
      expect(button.text()).toBe('Authorize with Yoto')
      await button.trigger('click')

      expect(button.text()).toBe('Opening Yoto…')
      expect(button.attributes('disabled')).toBeDefined()
      resolveUrl({ data: { authUrl: '#' } })
      await flushPromises()
    })

    it('brings the button back and announces the error when the redirect fails', async () => {
      vi.mocked(authApi.getYotoAuthUrl).mockRejectedValue(new Error('Yoto is down'))
      const wrapper = await mountWithServerUrlLocked(false)
      const store = useConnectionStore()
      store.status = connectedStatus()
      store.userConnectionId = 'c1'
      await flushPromises()

      await wrapper.find('[data-test="yoto-connect"]').trigger('click')
      await flushPromises()

      expect(wrapper.find('[data-test="yoto-connect"]').text()).toBe('Authorize with Yoto')
      const error = wrapper.find('[data-test="yoto-error"]')
      expect(error.attributes('role')).toBe('alert')
      expect(error.text()).toBe('Yoto is down')
      expect(wrapper.find('[data-test="abs-error"]').exists()).toBe(false)
    })

    it('announces the error Yoto sent back in plain words', async () => {
      route.query = { yotoError: 'access_denied' }
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus()
      await flushPromises()

      expect(wrapper.find('[data-test="yoto-error"]').attributes('role')).toBe('alert')
      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe(
        'You cancelled the Yoto sign-in, or Yoto refused it. Try again.',
      )
    })

    it('shows a reason Yoto described in its own words as it came', async () => {
      route.query = { yotoError: 'The user did not authorize the request' }
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus()
      await flushPromises()

      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe(
        'Yoto sign-in failed: The user did not authorize the request',
      )
    })

    it('shows the plain sentence for a known code even when Yoto also sent a description', async () => {
      route.query = { yotoError: 'access_denied', yotoErrorDetail: 'The user denied access' }
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus()
      await flushPromises()

      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe(
        'You cancelled the Yoto sign-in, or Yoto refused it. Try again.',
      )
    })

    it('shows the description Yoto sent for a code it does not know', async () => {
      route.query = { yotoError: 'consent_required', yotoErrorDetail: 'Consent is required' }
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus()
      await flushPromises()

      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe(
        'Yoto sign-in failed: Consent is required',
      )
    })

    it('drops the Yoto error from the address, so a reload does not show it again', async () => {
      route.query = {
        yotoError: 'access_denied',
        yotoErrorDetail: 'The user denied access',
        absUrl: 'http://abs.local',
      }
      await mountWithServerUrlLocked(false)

      expect(replace).toHaveBeenCalledWith({ query: { absUrl: 'http://abs.local' } })
    })

    it('leaves the address alone on an ordinary visit', async () => {
      await mountWithServerUrlLocked(false)

      expect(replace).not.toHaveBeenCalled()
    })

    it('clears the Yoto error when the person tries again', async () => {
      route.query = { yotoError: 'access_denied' }
      vi.mocked(authApi.getYotoAuthUrl).mockReturnValue(new Promise(() => {}))
      const wrapper = await mountWithServerUrlLocked(false)
      const store = useConnectionStore()
      store.status = connectedStatus()
      store.userConnectionId = 'c1'
      await flushPromises()

      await wrapper.find('[data-test="yoto-connect"]').trigger('click')

      expect(wrapper.find('[data-test="yoto-error"]').exists()).toBe(false)
    })

    it('says plainly that Yoto is signed in, and offers to continue', async () => {
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus({ yotoConnected: true })
      await flushPromises()

      expect(wrapper.text()).toContain('Signed in to Yoto.')
      expect(wrapper.text()).not.toContain('authorized')
    })

    it('offers to continue without Yoto before it is connected', async () => {
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus()
      await flushPromises()

      expect(wrapper.text()).toContain('Continue without Yoto')
    })

    it('shows "Connected" in a colour that is readable on white', async () => {
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus({ yotoConnected: true })
      await flushPromises()

      const badges = wrapper.findAll('span').filter((s) => s.text() === 'Connected')
      expect(badges).toHaveLength(2)
      for (const badge of badges) expect(badge.classes()).toContain('text-yoto-green-dark')
    })

    it('shows a check icon with "Connected", so the state does not rest on colour', async () => {
      const wrapper = await mountWithServerUrlLocked(false)
      useConnectionStore().status = connectedStatus({ yotoConnected: true })
      await flushPromises()

      for (const id of ['abs-connected', 'yoto-connected']) {
        const icon = wrapper.find(`[data-test="${id}"] svg`)
        expect(icon.exists()).toBe(true)
        expect(icon.attributes('aria-hidden')).toBe('true')
      }
    })
  })
})
