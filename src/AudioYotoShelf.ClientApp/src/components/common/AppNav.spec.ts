import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { useConnectionStore } from '@/stores/connectionStore'
import AppNav from '@/components/common/AppNav.vue'

vi.mock('@/services/api', () => ({
  authApi: { logout: vi.fn(() => Promise.resolve({ data: {} })) },
}))

const mounted: VueWrapper[] = []

async function mountNav(status: Record<string, unknown> = {}) {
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
    ...status,
  } as never
  const wrapper = mount(AppNav, { attachTo: document.body, global: { plugins: [router] } })
  await flushPromises()
  mounted.push(wrapper)
  return { wrapper, router }
}

describe('AppNav', () => {
  beforeEach(() => setActivePinia(createPinia()))
  // Attached to the document for focus; unmount so no keydown listener outlives its test.
  afterEach(() => mounted.splice(0).forEach((wrapper) => wrapper.unmount()))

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

  it('marks the current page by more than colour, on desktop and in the phone menu', async () => {
    const nav = await mountNav()
    await nav.router.push('/transfers')
    await flushPromises()

    const current = nav.wrapper.findAll('a[aria-current="page"]')
    // The desktop link and the phone menu link.
    expect(current).toHaveLength(2)
    expect(current.every((link) => link.text() === 'Transfers')).toBe(true)
    const [desktop, phone] = current.map((link) => link.classes())
    expect(desktop).toContain('aria-[current=page]:border-b-yoto-blue')
    expect(phone).toContain('aria-[current=page]:bg-yoto-blue/10')
    // A plain text-yoto-blue next to text-gray-600 left the winner to CSS order.
    for (const link of nav.wrapper.findAll('a').filter((a) => a.classes('text-gray-600'))) {
      expect(link.classes()).not.toContain('text-yoto-blue')
    }
  })

  it.each([
    [{ yotoConnected: true }, 'bg-yoto-green', 'Connected'],
    [{ yotoConnected: false }, 'bg-yoto-orange', 'Yoto not connected'],
    [{ yotoConnected: true, yotoNeedsReconnect: true }, 'bg-yoto-orange', 'Reconnect Yoto'],
  ])('shows the connection with theme tokens (%o)', async (status, dot, text) => {
    const nav = await mountNav(status)

    expect(nav.wrapper.find('.animate-ping').classes()).toContain(dot)
    expect(nav.wrapper.text()).toContain(text)
    expect(nav.wrapper.text()).not.toContain('ABS Only')
  })

  it('keeps My Cards while Yoto needs a reconnect, so the page can offer it', async () => {
    const nav = await mountNav({ yotoConnected: true, yotoNeedsReconnect: true })

    expect(nav.wrapper.findAll('a').map((a) => a.text())).toContain('My Cards')
  })

  it('gives the menu button, the menu links and the settings icon a 44px target', async () => {
    const nav = await mountNav()

    // p-2.5 around the 24px icon is 44px.
    expect(nav.wrapper.find('button[aria-label="Menu"]').classes()).toContain('p-2.5')
    for (const link of nav.wrapper.findAll('#app-nav-menu a')) {
      expect(link.classes()).toContain('min-h-11')
    }
    const settings = nav.wrapper.find('a[aria-label="Settings"]')
    expect(settings.classes()).toEqual(expect.arrayContaining(['p-2', '-my-2']))
    expect(settings.classes()).toContain('focus-visible:outline-yoto-blue')
  })

  it('closes the phone menu on Escape and returns focus to its button', async () => {
    const nav = await mountNav()
    const button = nav.wrapper.find('button[aria-label="Menu"]')
    await button.trigger('click')
    ;(nav.wrapper.find('#app-nav-menu a').element as HTMLElement).focus()

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))
    await flushPromises()

    expect(button.attributes('aria-expanded')).toBe('false')
    expect(document.activeElement).toBe(button.element)
  })

  it('leaves focus alone on Escape when the menu is closed', async () => {
    const nav = await mountNav()
    const link = nav.wrapper.find('a[aria-label="Settings"]').element as HTMLElement
    link.focus()

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))
    await flushPromises()

    expect(document.activeElement).toBe(link)
  })
})
