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
    const { wrapper } = await mountNav({ yotoNeedsReconnect: true })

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
    expect(menu.text()).toContain('Log out')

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

    expect(nav.wrapper.find('[data-test="status-dot"]').classes()).toContain(dot)
    expect(nav.wrapper.text()).toContain(text)
    expect(nav.wrapper.text()).not.toContain('ABS Only')
  })

  it.each([
    [{ yotoConnected: true }, false],
    [{ yotoConnected: false }, false],
    [{ yotoConnected: true, yotoNeedsReconnect: true }, true],
    [{ absConnected: false, yotoConnected: false }, true],
  ])('pings the status dot only when the person must act (%o)', async (status, pings) => {
    const nav = await mountNav(status)

    expect(nav.wrapper.find('[data-test="status-ping"]').exists()).toBe(pings)
    expect(nav.wrapper.find('[data-test="status-dot"]').exists()).toBe(true)
  })

  it('says "Not connected" in sentence case', async () => {
    const nav = await mountNav({ absConnected: false, yotoConnected: false })

    expect(nav.wrapper.text()).toContain('Not connected')
  })

  it('links the status to Settings when Yoto needs a reconnect', async () => {
    const nav = await mountNav({ yotoConnected: true, yotoNeedsReconnect: true })

    const status = nav.wrapper.find('[data-test="nav-status"]')
    expect(status.element.tagName).toBe('A')
    expect(status.attributes('href')).toBe('/settings')
    // On a phone only the dot shows: the link needs a 44px target and keeps the words as its name.
    expect(status.classes()).toEqual(expect.arrayContaining(['min-h-11', 'min-w-11']))
    expect(status.text()).toBe('Reconnect Yoto')
    expect(status.find('.sr-only').exists()).toBe(true)
    // The words read as a link, not as the plain status text of the other states.
    expect(status.find('.sr-only').classes()).toContain('underline')

    await status.trigger('click')
    await flushPromises()
    expect(nav.router.currentRoute.value.path).toBe('/settings')
  })

  it.each([[{ yotoConnected: true }], [{ yotoConnected: false }]])(
    'leaves every other status as plain text (%o)',
    async (status) => {
      const nav = await mountNav(status)

      const el = nav.wrapper.find('[data-test="nav-status"]')
      expect(el.element.tagName).toBe('DIV')
      expect(el.attributes('href')).toBeUndefined()
    },
  )

  it('gives the logo, the page links and the desktop Log out the same focus outline', async () => {
    const nav = await mountNav()

    const logo = nav.wrapper.find('a[href="/"]')
    const desktopLinks = nav.wrapper.findAll('a.md\\:inline-flex')
    const logout = nav.wrapper.findAll('button').find((b) => b.classes('md:inline-flex'))!
    expect(desktopLinks.length).toBeGreaterThan(0)
    for (const el of [logo, ...desktopLinks, logout]) {
      expect(el.classes()).toContain('focus-visible:outline-yoto-blue')
    }
    expect(logout.text()).toBe('Log out')
    expect(logout.classes()).toEqual(expect.arrayContaining(['min-h-11', 'px-2']))
  })

  it('gives the phone menu button, its links and its Log out the same focus outline', async () => {
    const nav = await mountNav({ isAdmin: true })

    const menuButton = nav.wrapper.find('button[aria-label="Menu"]')
    const menuLinks = nav.wrapper.findAll('#app-nav-menu a')
    const logout = nav.wrapper.find('#app-nav-menu button')
    expect(menuLinks.map((a) => a.text())).toEqual([
      'Library',
      'Transfers',
      'My Cards',
      'Admin',
      'Settings',
    ])
    for (const el of [menuButton, ...menuLinks, logout]) {
      expect(el.classes()).toEqual(
        expect.arrayContaining(['focus-visible:outline-2', 'focus-visible:outline-yoto-blue']),
      )
    }
    // Padding keeps the outline off the text.
    expect(logout.classes()).toEqual(
      expect.arrayContaining(['inline-flex', 'items-center', 'px-2', 'rounded-lg', 'min-h-11']),
    )
  })

  it('says "Log out" on desktop and phone and does not turn it red on hover', async () => {
    const nav = await mountNav()

    const logouts = nav.wrapper.findAll('button').filter((b) => b.text().includes('Log'))
    expect(logouts).toHaveLength(2)
    for (const logout of logouts) {
      expect(logout.text()).toBe('Log out')
      expect(logout.classes()).toContain('hover:text-gray-900')
      expect(logout.classes().some((c) => c.includes('yoto-red'))).toBe(false)
    }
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
