import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useConfirm } from '@/composables/useConfirm'
import { authApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import type { ConnectionStatus } from '@/types'
import StatusBadge from '@/components/common/StatusBadge.vue'
import SettingsView from '@/views/SettingsView.vue'

const { push, replace, route } = vi.hoisted(() => ({
  push: vi.fn(),
  replace: vi.fn(),
  route: { query: {} as Record<string, string> },
}))

vi.mock('vue-router', () => ({
  useRouter: () => ({ push, replace }),
  useRoute: () => route,
}))

vi.mock('@/services/api', () => ({
  authApi: {
    updateSettings: vi.fn(),
    logout: vi.fn(() => Promise.resolve({ data: {} })),
    getYotoAuthUrl: vi.fn(),
    disconnectYoto: vi.fn(),
  },
}))

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }))
vi.mock('@/composables/useToast', () => ({ useToast: () => toast }))

function status(overrides: Partial<ConnectionStatus> = {}): ConnectionStatus {
  return {
    id: 'c1',
    username: 'alice',
    absConnected: true,
    audiobookshelfUrl: 'http://abs.local',
    yotoConnected: false,
    yotoNeedsReconnect: false,
    yotoTokenExpiresAt: null,
    defaultLibraryId: null,
    defaultMinAge: 3,
    defaultMaxAge: 8,
    isAdmin: false,
    hangfireDashboardEnabled: true,
    ...overrides,
  }
}

async function mountWithStatus(value: ConnectionStatus | null = status()) {
  const store = useConnectionStore()
  store.status = value
  store.userConnectionId = value?.id ?? null
  const wrapper = mount(SettingsView)
  await flushPromises()
  return { wrapper, store }
}

describe('SettingsView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    route.query = {}
  })

  afterEach(() => {
    // useConfirm is a singleton; close any dialog a test left open.
    useConfirm().handleCancel()
    vi.unstubAllEnvs()
  })

  describe('before the status loads', () => {
    it('shows a loading placeholder and none of the fallback values', async () => {
      const { wrapper } = await mountWithStatus(null)

      const loading = wrapper.find('[data-test="status-loading"]')
      expect(loading.attributes('role')).toBe('status')
      expect(loading.text()).toBe('Loading settings…')
      expect(wrapper.text()).not.toContain('Not connected')
      expect(wrapper.text()).not.toContain('Youngest age')
      expect(wrapper.find('input').exists()).toBe(false)
    })

    it('shows the settings once the status arrives', async () => {
      const { wrapper, store } = await mountWithStatus(null)

      store.status = status()
      await flushPromises()

      expect(wrapper.find('[data-test="status-loading"]').exists()).toBe(false)
      expect(wrapper.find('[data-test="abs-badge"]').text()).toBe('Connected')
    })
  })

  describe('connections', () => {
    it('shows Yoto as a neutral "Not connected", because it is optional', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: false }))

      const badge = wrapper.find('[data-test="yoto-badge"]')
      expect(badge.text()).toBe('Not connected')
      expect(badge.attributes('data-tone')).toBe('neutral')
    })

    it('keeps red for a disconnected Audiobookshelf, with a dash icon', async () => {
      const { wrapper } = await mountWithStatus(status({ absConnected: false }))

      const badge = wrapper.find('[data-test="abs-badge"]')
      expect(badge.text()).toBe('Not connected')
      expect(badge.attributes('data-tone')).toBe('danger')
      expect(badge.find('svg path').attributes('d')).toBe('M5 12h14')
      expect(badge.find('svg').attributes('aria-hidden')).toBe('true')
    })

    it('shows connected services in yoto green with a check icon', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: true }))

      for (const id of ['abs-badge', 'yoto-badge']) {
        const badge = wrapper.find(`[data-test="${id}"]`)
        expect(badge.text()).toBe('Connected')
        expect(badge.attributes('data-tone')).toBe('success')
        expect(badge.classes()).toEqual(expect.arrayContaining(['text-sm', 'px-3']))
        expect(badge.find('svg path').attributes('d')).toBe('M4.5 12.75l6 6 9-13.5')
        expect(badge.find('svg').attributes('aria-hidden')).toBe('true')
      }
      expect(wrapper.text()).toContain('Signed in to Yoto')
      expect(wrapper.text()).not.toContain('OAuth')
    })

    it('shows a dash icon for a Yoto that is not connected', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: false }))

      const badge = wrapper.find('[data-test="yoto-badge"]')
      expect(badge.find('svg path').attributes('d')).toBe('M5 12h14')
      expect(badge.find('svg').attributes('aria-hidden')).toBe('true')
    })

    it('draws both badges with the shared StatusBadge at the larger size', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: true }))

      const badges = wrapper.findAllComponents(StatusBadge)
      expect(badges.map((b) => b.attributes('data-test'))).toEqual(['abs-badge', 'yoto-badge'])
      expect(badges.every((b) => b.props('size') === 'md')).toBe(true)
    })

    it('uses no Tailwind red or light green', async () => {
      const { wrapper } = await mountWithStatus(status({ absConnected: false }))

      expect(wrapper.html()).not.toMatch(/(text|bg|border)-red-|bg-green-100/)
    })

    it('uses no text lighter than gray-500', async () => {
      const { wrapper } = await mountWithStatus()

      expect(wrapper.html()).not.toContain('text-gray-400')
    })
  })

  describe('Yoto connection', () => {
    it('offers Reconnect and Disconnect when connected, as 44px buttons', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: true }))

      const reconnect = wrapper.find('[data-test="yoto-reconnect"]')
      const disconnect = wrapper.find('[data-test="yoto-disconnect"]')
      expect(reconnect.text()).toBe('Reconnect')
      expect(disconnect.text()).toBe('Disconnect')
      for (const button of [reconnect, disconnect])
        expect(button.classes()).toContain('btn-secondary')
      // yoto-red is 3.9:1 on the gray-300 hover; the dark shade stays above 4.5:1.
      expect(disconnect.classes()).toContain('text-yoto-red-dark')
      expect(disconnect.classes()).not.toContain('text-yoto-red')
      expect(wrapper.find('[data-test="yoto-connect"]').exists()).toBe(false)
    })

    it('says the Yoto sign-in expired and makes Reconnect the main action when Yoto refused the refresh token', async () => {
      const { wrapper } = await mountWithStatus(
        status({ yotoConnected: true, yotoNeedsReconnect: true }),
      )

      const badge = wrapper.find('[data-test="yoto-badge"]')
      expect(badge.text()).toBe('Reconnect needed')
      expect(badge.attributes('data-tone')).toBe('warning')
      expect(badge.find('svg').attributes('aria-hidden')).toBe('true')
      expect(wrapper.text()).toContain('Yoto sign-in expired')
      expect(wrapper.find('[data-test="yoto-reconnect"]').classes()).toContain('btn-primary')
      expect(wrapper.find('[data-test="yoto-disconnect"]').exists()).toBe(true)
      expect(wrapper.find('[data-test="yoto-connect"]').exists()).toBe(false)
    })

    it('offers Connect Yoto when not connected', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: false }))

      const connect = wrapper.find('[data-test="yoto-connect"]')
      expect(connect.text()).toBe('Connect Yoto')
      expect(connect.classes()).toContain('btn-primary')
      expect(wrapper.find('[data-test="yoto-reconnect"]').exists()).toBe(false)
      expect(wrapper.find('[data-test="yoto-disconnect"]').exists()).toBe(false)
    })

    it('no longer sends the person to Setup to manage connections', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: true }))

      expect(wrapper.text()).not.toContain('Manage Connections')
    })

    it.each([
      ['yoto-reconnect', true],
      ['yoto-connect', false],
    ])('%s starts Yoto sign-in in one step, returning to Settings', async (id, yotoConnected) => {
      vi.mocked(authApi.getYotoAuthUrl).mockReturnValue(new Promise(() => {}))
      const { wrapper } = await mountWithStatus(status({ yotoConnected }))

      await wrapper.find(`[data-test="${id}"]`).trigger('click')
      await flushPromises()

      expect(authApi.getYotoAuthUrl).toHaveBeenCalledWith('settings')
      expect(useConfirm().isOpen.value).toBe(false)
      const button = wrapper.find(`[data-test="${id}"]`)
      expect(button.text()).toBe('Opening Yoto…')
      expect(button.attributes('disabled')).toBeDefined()
    })

    it('shows why Yoto could not be opened and brings the button back', async () => {
      vi.mocked(authApi.getYotoAuthUrl).mockRejectedValue(new Error('Network Error'))
      const { wrapper } = await mountWithStatus(status({ yotoConnected: true }))

      await wrapper.find('[data-test="yoto-reconnect"]').trigger('click')
      await flushPromises()

      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe('Network Error')
      expect(wrapper.find('[data-test="yoto-error"]').attributes('role')).toBe('alert')
      expect(wrapper.find('[data-test="yoto-reconnect"]').text()).toBe('Reconnect')
    })

    it('asks before disconnecting, as a danger, and says cards on Yoto stay there', async () => {
      const { wrapper, store } = await mountWithStatus(status({ yotoConnected: true }))

      await wrapper.find('[data-test="yoto-disconnect"]').trigger('click')
      const dialog = useConfirm()
      expect(dialog.isOpen.value).toBe(true)
      expect(dialog.options.value.title).toBe('Disconnect Yoto')
      expect(dialog.options.value.variant).toBe('danger')
      expect(dialog.options.value.confirmText).toBe('Disconnect')
      expect(dialog.options.value.message).toContain('Cards already on Yoto stay there')

      dialog.handleCancel()
      await flushPromises()

      expect(authApi.disconnectYoto).not.toHaveBeenCalled()
      expect(store.isYotoConnected).toBe(true)
    })

    it('disconnects once confirmed, shows Connect Yoto and moves focus to it', async () => {
      vi.mocked(authApi.disconnectYoto).mockResolvedValue({
        data: status({ yotoConnected: false }),
      } as Awaited<ReturnType<typeof authApi.disconnectYoto>>)
      const { wrapper, store } = await mountWithStatus(status({ yotoConnected: true }))
      document.body.appendChild(wrapper.element)

      await wrapper.find('[data-test="yoto-disconnect"]').trigger('click')
      useConfirm().handleConfirm()
      await flushPromises()

      expect(authApi.disconnectYoto).toHaveBeenCalledOnce()
      expect(store.isYotoConnected).toBe(false)
      expect(store.isAbsConnected).toBe(true)
      expect(wrapper.find('[data-test="yoto-badge"]').text()).toBe('Not connected')
      expect(toast.success).toHaveBeenCalledWith('Yoto disconnected')
      expect(document.activeElement).toBe(wrapper.find('[data-test="yoto-connect"]').element)
      wrapper.element.remove()
    })

    it('says so when the disconnect fails and keeps Yoto shown as connected', async () => {
      vi.mocked(authApi.disconnectYoto).mockRejectedValue(new Error('boom'))
      const { wrapper, store } = await mountWithStatus(status({ yotoConnected: true }))

      await wrapper.find('[data-test="yoto-disconnect"]').trigger('click')
      useConfirm().handleConfirm()
      await flushPromises()

      expect(toast.error).toHaveBeenCalledWith('Could not disconnect Yoto. Try again.')
      expect(store.isYotoConnected).toBe(true)
      expect(wrapper.find('[data-test="yoto-disconnect"]').text()).toBe('Disconnect')
    })

    it('says Yoto is connected after coming back from Yoto, and clears the address', async () => {
      route.query = { yoto: 'connected', other: 'kept' }
      await mountWithStatus(status({ yotoConnected: true }))

      expect(toast.success).toHaveBeenCalledWith('Yoto connected')
      expect(replace).toHaveBeenCalledWith({ query: { other: 'kept' } })
    })

    it('says in plain words that Yoto refused the sign-in, and clears the address', async () => {
      route.query = { yotoError: 'access_denied' }
      const { wrapper } = await mountWithStatus(status({ yotoConnected: false }))

      const error = wrapper.find('[data-test="yoto-error"]')
      expect(error.text()).toBe('You cancelled the Yoto sign-in, or Yoto refused it. Try again.')
      expect(error.attributes('role')).toBe('alert')
      expect(replace).toHaveBeenCalledWith({ query: {} })
    })

    it('shows the plain sentence for a known code even when Yoto also sent a description, and clears both', async () => {
      route.query = { yotoError: 'access_denied', yotoErrorDetail: 'The user denied access' }
      const { wrapper } = await mountWithStatus(status({ yotoConnected: false }))

      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe(
        'You cancelled the Yoto sign-in, or Yoto refused it. Try again.',
      )
      expect(replace).toHaveBeenCalledWith({ query: {} })
    })

    it('shows the description Yoto sent for a code it does not know', async () => {
      route.query = { yotoError: 'consent_required', yotoErrorDetail: 'Consent is required' }
      const { wrapper } = await mountWithStatus(status({ yotoConnected: false }))

      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe(
        'Yoto sign-in failed: Consent is required',
      )
    })

    it('shows a reason Yoto described in its own words as it came', async () => {
      route.query = { yotoError: 'The user did not authorize the request' }
      const { wrapper } = await mountWithStatus(status({ yotoConnected: false }))

      expect(wrapper.find('[data-test="yoto-error"]').text()).toBe(
        'Yoto sign-in failed: The user did not authorize the request',
      )
    })

    it('leaves the address alone on an ordinary visit', async () => {
      await mountWithStatus()

      expect(replace).not.toHaveBeenCalled()
      expect(toast.success).not.toHaveBeenCalled()
    })
  })

  describe('Audiobookshelf account', () => {
    it('offers Change account as a 44px secondary button', async () => {
      const { wrapper } = await mountWithStatus()

      const button = wrapper.find('[data-test="abs-change-account"]')
      expect(button.text()).toBe('Change account')
      expect(button.classes()).toContain('btn-secondary')
    })

    it('stays signed in when the person cancels', async () => {
      const { wrapper, store } = await mountWithStatus()

      await wrapper.find('[data-test="abs-change-account"]').trigger('click')
      expect(useConfirm().options.value.title).toBe('Change Audiobookshelf account')
      useConfirm().handleCancel()
      await flushPromises()

      expect(authApi.logout).not.toHaveBeenCalled()
      expect(store.status).not.toBeNull()
      expect(push).not.toHaveBeenCalled()
    })

    it('logs out and opens Setup with the server URL kept', async () => {
      const { wrapper, store } = await mountWithStatus(
        status({ audiobookshelfUrl: 'https://abs.example.com' }),
      )

      await wrapper.find('[data-test="abs-change-account"]').trigger('click')
      useConfirm().handleConfirm()
      await flushPromises()

      expect(authApi.logout).toHaveBeenCalled()
      expect(store.status).toBeNull()
      expect(push).toHaveBeenCalledWith({
        path: '/setup',
        query: { absUrl: 'https://abs.example.com' },
      })
    })
  })

  describe('default age range', () => {
    it('ties a label to each slider and starts them at the saved values', async () => {
      const { wrapper } = await mountWithStatus()

      for (const [id, value] of [
        ['default-min-age', '3'],
        ['default-max-age', '8'],
      ]) {
        const input = wrapper.find<HTMLInputElement>(`#${id}`)
        expect(wrapper.find(`label[for="${id}"]`).exists()).toBe(true)
        expect(input.attributes('disabled')).toBeUndefined()
        expect(input.element.value).toBe(value)
      }
    })

    it('stacks the sliders on a phone and gives each a 44px hit area', async () => {
      const { wrapper } = await mountWithStatus()

      const grid = wrapper.find('#default-min-age').element.parentElement!.parentElement!
      expect(grid.classList).toContain('grid-cols-1')
      expect(grid.classList).toContain('sm:grid-cols-2')
      for (const id of ['default-min-age', 'default-max-age']) {
        expect(wrapper.find(`#${id}`).classes()).toContain('h-11')
      }
    })

    it('labels the sliders in sentence case, with the value in years', async () => {
      const { wrapper } = await mountWithStatus()

      expect(wrapper.find('form h2').text()).toBe('Default age range')
      expect(wrapper.find('label[for="default-min-age"]').text()).toBe('Youngest age: 3 years')
      expect(wrapper.find('label[for="default-max-age"]').text()).toBe('Oldest age: 8 years')
      expect(wrapper.text()).toContain('Used for a book when its details do not give an age range.')
      expect(wrapper.text()).not.toContain('metadata')
    })

    it('reads the slider values out in years', async () => {
      const { wrapper } = await mountWithStatus()

      expect(wrapper.find('#default-min-age').attributes('aria-valuetext')).toBe('3 years')
      expect(wrapper.find('#default-max-age').attributes('aria-valuetext')).toBe('8 years')

      await wrapper.find('#default-min-age').setValue('1')

      expect(wrapper.find('#default-min-age').attributes('aria-valuetext')).toBe('1 year')
    })

    it('saves a changed range', async () => {
      vi.mocked(authApi.updateSettings).mockResolvedValue({
        data: status({ defaultMinAge: 4, defaultMaxAge: 12 }),
      } as never)
      const { wrapper } = await mountWithStatus()
      const save = wrapper.find('[data-test="save-ages"]')
      expect(save.attributes('disabled')).toBeDefined()

      await wrapper.find('#default-min-age').setValue('4')
      await wrapper.find('#default-max-age').setValue('12')
      expect(save.attributes('disabled')).toBeUndefined()
      await wrapper.find('form').trigger('submit')
      await flushPromises()

      expect(authApi.updateSettings).toHaveBeenCalledWith({ defaultMinAge: 4, defaultMaxAge: 12 })
      expect(wrapper.find('label[for="default-max-age"]').text()).toBe('Oldest age: 12 years')
      expect(save.attributes('disabled')).toBeDefined()
    })

    it('says "Saving…" while the save is in flight', async () => {
      let resolveSave: (value: unknown) => void = () => {}
      vi.mocked(authApi.updateSettings).mockReturnValue(
        new Promise((resolve) => (resolveSave = resolve)) as never,
      )
      const { wrapper } = await mountWithStatus()

      await wrapper.find('#default-max-age').setValue('9')
      await wrapper.find('form').trigger('submit')

      const save = wrapper.find('[data-test="save-ages"]')
      expect(save.text()).toBe('Saving…')
      expect(save.attributes('disabled')).toBeDefined()
      resolveSave({ data: status({ defaultMaxAge: 9 }) })
      await flushPromises()
      expect(save.text()).toBe('Save age range')
    })

    it('announces a minimum that is not below the maximum and does not send it', async () => {
      const { wrapper } = await mountWithStatus()

      await wrapper.find('#default-min-age').setValue('8')

      const error = wrapper.find('[data-test="age-error"]')
      expect(error.attributes('role')).toBe('alert')
      expect(wrapper.find('#default-min-age').attributes('aria-invalid')).toBe('true')
      expect(wrapper.find('#default-min-age').attributes('aria-describedby')).toBe('age-error')
      expect(wrapper.find('[data-test="save-ages"]').attributes('disabled')).toBeDefined()
      await wrapper.find('form').trigger('submit')
      expect(authApi.updateSettings).not.toHaveBeenCalled()
    })

    it('announces a failed save', async () => {
      vi.mocked(authApi.updateSettings).mockRejectedValue(new Error('500'))
      const { wrapper } = await mountWithStatus()

      await wrapper.find('#default-max-age').setValue('9')
      await wrapper.find('form').trigger('submit')
      await flushPromises()

      const error = wrapper.find('[data-test="age-error"]')
      expect(error.attributes('role')).toBe('alert')
      expect(error.text()).toContain('Could not save')
    })
  })

  describe('about', () => {
    it('shows the version the build was made from', async () => {
      vi.stubEnv('VITE_APP_VERSION', '1.2.3')
      const { wrapper } = await mountWithStatus()

      expect(wrapper.find('[data-test="app-version"]').text()).toBe('Version 1.2.3')
    })

    it('opens Hangfire in a new tab safely and says so, for an admin', async () => {
      const { wrapper } = await mountWithStatus(status({ isAdmin: true }))

      const link = wrapper.find('[data-test="hangfire-link"]')
      expect(link.attributes('target')).toBe('_blank')
      expect(link.attributes('rel')).toBe('noopener')
      expect(link.text()).toBe('Background jobs (Hangfire, opens in a new tab)')
      expect(link.classes()).toEqual(
        expect.arrayContaining([
          'inline-flex',
          'min-h-11',
          'focus-visible:outline-2',
          'focus-visible:outline-yoto-blue',
          'rounded',
        ]),
      )
    })
  })

  describe('Hangfire link', () => {
    // The dashboard has no login of its own (Program.cs), so only admins are pointed at it.
    it('is hidden from a user who is not an admin', async () => {
      const { wrapper } = await mountWithStatus(status({ isAdmin: false }))

      expect(wrapper.find('[data-test="hangfire-link"]').exists()).toBe(false)
    })

    it('is hidden from an admin when the dashboard is turned off', async () => {
      const { wrapper } = await mountWithStatus(
        status({ isAdmin: true, hangfireDashboardEnabled: false }),
      )

      expect(wrapper.find('[data-test="hangfire-link"]').exists()).toBe(false)
    })
  })

  describe('log out', () => {
    it('sits in an Account section as a secondary button', async () => {
      const { wrapper } = await mountWithStatus()

      const section = wrapper.find('[data-test="account"]')
      expect(section.find('h2').text()).toBe('Account')
      expect(wrapper.text()).not.toContain('Danger Zone')
      const button = section.find('[data-test="log-out"]')
      expect(button.classes()).toContain('btn-secondary')
      expect(button.classes()).not.toContain('btn-danger')
    })

    it('asks first and stays signed in when the person cancels', async () => {
      const { wrapper, store } = await mountWithStatus()

      await wrapper.find('[data-test="log-out"]').trigger('click')
      const dialog = useConfirm()
      expect(dialog.isOpen.value).toBe(true)
      expect(dialog.options.value.confirmText).toBe('Log out')
      // Log out loses nothing, so its button is the ordinary blue one, not red.
      expect(dialog.options.value.variant).toBe('primary')

      dialog.handleCancel()
      await flushPromises()

      expect(authApi.logout).not.toHaveBeenCalled()
      expect(store.status).not.toBeNull()
      expect(push).not.toHaveBeenCalled()
    })

    it('logs out and returns to setup once confirmed', async () => {
      const { wrapper, store } = await mountWithStatus()

      expect(wrapper.find('[data-test="log-out"]').text()).toBe('Log out')
      await wrapper.find('[data-test="log-out"]').trigger('click')
      useConfirm().handleConfirm()
      await flushPromises()

      expect(authApi.logout).toHaveBeenCalled()
      expect(store.status).toBeNull()
      expect(push).toHaveBeenCalledWith('/setup')
    })
  })
})
