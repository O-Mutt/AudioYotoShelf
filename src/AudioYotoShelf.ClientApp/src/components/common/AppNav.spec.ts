import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { useConnectionStore } from '@/stores/connectionStore'
import AppNav from '@/components/common/AppNav.vue'

vi.mock('@/services/api', () => ({
  authApi: { logout: vi.fn(() => Promise.resolve({ data: {} })) },
}))

async function mountNav() {
  const Blank = { template: '<div />' }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: ['/', '/library', '/transfers', '/cards', '/admin', '/settings', '/setup'].map(
      (path) => ({ path, component: Blank }),
    ),
  })
  await router.push('/')
  const store = useConnectionStore()
  store.status = {
    absConnected: true,
    yotoConnected: true,
    username: 'reader',
    isAdmin: false,
  } as never
  const wrapper = mount(AppNav, { global: { plugins: [router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('AppNav', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('names the icon-only settings link for screen readers', async () => {
    const { wrapper } = await mountNav()

    const settings = wrapper.find('a[aria-label="Settings"]')
    expect(settings.exists()).toBe(true)
    expect(settings.find('svg').attributes('aria-hidden')).toBe('true')
  })

  it('stops the status ping when reduced motion is requested', async () => {
    const { wrapper } = await mountNav()

    expect(wrapper.find('.animate-ping').classes()).toContain('motion-reduce:animate-none')
  })

  it('does not use gray-400 text', async () => {
    const { wrapper } = await mountNav()

    expect(wrapper.html()).not.toContain('text-gray-400')
  })

  it('opens and closes the narrow-screen menu from its button', async () => {
    const { wrapper } = await mountNav()
    const button = wrapper.find('button[aria-label="Menu"]')
    const menu = wrapper.find(`#${button.attributes('aria-controls')}`)
    // v-show toggles inline display; md:hidden only applies once Tailwind's CSS is loaded.
    const shown = () => (menu.element as HTMLElement).style.display !== 'none'

    expect(button.attributes('aria-expanded')).toBe('false')
    expect(shown()).toBe(false)

    await button.trigger('click')
    expect(button.attributes('aria-expanded')).toBe('true')
    expect(shown()).toBe(true)
    expect(menu.text()).toContain('Library')
    expect(menu.text()).toContain('My Cards')
    expect(menu.text()).toContain('Logout')

    await button.trigger('click')
    expect(button.attributes('aria-expanded')).toBe('false')
    expect(shown()).toBe(false)
  })

  it('closes the menu after navigating', async () => {
    const { wrapper, router } = await mountNav()
    await wrapper.find('button[aria-label="Menu"]').trigger('click')

    await router.push('/library')
    await flushPromises()

    expect(wrapper.find('button[aria-label="Menu"]').attributes('aria-expanded')).toBe('false')
  })
})
