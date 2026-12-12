import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useConfirm } from '@/composables/useConfirm'
import { authApi } from '@/services/api'
import { useConnectionStore } from '@/stores/connectionStore'
import type { ConnectionStatus } from '@/types'
import SettingsView from '@/views/SettingsView.vue'

const push = vi.hoisted(() => vi.fn())

vi.mock('vue-router', () => ({
  useRouter: () => ({ push }),
}))

vi.mock('@/services/api', () => ({
  authApi: {
    updateSettings: vi.fn(),
    logout: vi.fn(() => Promise.resolve({ data: {} })),
  },
}))

function status(overrides: Partial<ConnectionStatus> = {}): ConnectionStatus {
  return {
    id: 'c1',
    username: 'alice',
    absConnected: true,
    audiobookshelfUrl: 'http://abs.local',
    yotoConnected: false,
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
      expect(wrapper.text()).not.toContain('Disconnected')
      expect(wrapper.text()).not.toContain('Min Age')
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
      expect(badge.classes()).toContain('bg-gray-100')
      expect(badge.classes()).not.toContain('bg-red-100')
    })

    it('keeps red for a disconnected Audiobookshelf, with a dash icon', async () => {
      const { wrapper } = await mountWithStatus(status({ absConnected: false }))

      const badge = wrapper.find('[data-test="abs-badge"]')
      expect(badge.text()).toBe('Disconnected')
      expect(badge.classes()).toEqual(expect.arrayContaining(['bg-yoto-red/10', 'text-yoto-red']))
      expect(badge.find('svg path').attributes('d')).toBe('M5 12h14')
      expect(badge.find('svg').attributes('aria-hidden')).toBe('true')
    })

    it('shows connected services in yoto green with a check icon', async () => {
      const { wrapper } = await mountWithStatus(status({ yotoConnected: true }))

      for (const id of ['abs-badge', 'yoto-badge']) {
        const badge = wrapper.find(`[data-test="${id}"]`)
        expect(badge.text()).toBe('Connected')
        expect(badge.classes()).toEqual(
          expect.arrayContaining(['bg-yoto-green/15', 'text-green-700']),
        )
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

    it('uses no Tailwind red or light green', async () => {
      const { wrapper } = await mountWithStatus(status({ absConnected: false }))

      expect(wrapper.html()).not.toMatch(/(text|bg|border)-red-|bg-green-100/)
    })

    it('uses no text lighter than gray-500', async () => {
      const { wrapper } = await mountWithStatus()

      expect(wrapper.html()).not.toContain('text-gray-400')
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
      expect(wrapper.find('label[for="default-max-age"]').text()).toBe('Max Age: 12')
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

    it('opens Hangfire in a new tab safely and says so', async () => {
      const { wrapper } = await mountWithStatus()

      const link = wrapper.find('[data-test="hangfire-link"]')
      expect(link.attributes('target')).toBe('_blank')
      expect(link.attributes('rel')).toBe('noopener')
      expect(link.text()).toContain('opens in a new tab')
      expect(link.classes()).toEqual(expect.arrayContaining(['inline-flex', 'min-h-11']))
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
      expect(dialog.options.value.variant).toBe('danger')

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
