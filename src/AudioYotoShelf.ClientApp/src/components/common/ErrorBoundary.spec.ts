import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import ErrorBoundary from '@/components/common/ErrorBoundary.vue'

async function mountBoundary() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      {
        path: '/broken',
        component: {
          setup() {
            throw new Error('books is undefined')
          },
          template: '<div />',
        },
      },
      { path: '/library', component: { template: '<h1>Library</h1>' } },
      { path: '/transfers', component: { template: '<h1>Transfers</h1>' } },
    ],
  })
  await router.push('/broken')
  const wrapper = mount(
    { components: { ErrorBoundary }, template: '<ErrorBoundary><router-view /></ErrorBoundary>' },
    { global: { plugins: [router] } },
  )
  await flushPromises()
  return { wrapper, router }
}

describe('ErrorBoundary', () => {
  beforeEach(() => {
    // The boundary logs what it caught; keep the test output readable.
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.spyOn(console, 'warn').mockImplementation(() => {})
  })
  afterEach(() => vi.restoreAllMocks())

  it('announces the error and keeps the raw message under Technical details', async () => {
    const { wrapper } = await mountBoundary()

    const alert = wrapper.find('[role="alert"]')
    expect(alert.exists()).toBe(true)
    expect(alert.text()).toContain('Something went wrong')
    const details = alert.find('details')
    expect(details.find('summary').text()).toBe('Technical details')
    expect(details.text()).toContain('books is undefined')
  })

  it('gives the error screen the page h1, which the app focuses after a navigation', async () => {
    const { wrapper } = await mountBoundary()

    const heading = wrapper.find('[role="alert"] h1')
    expect(heading.text()).toBe('Something went wrong')
    expect(heading.classes()).toContain('text-lg')
    expect(wrapper.find('[role="alert"] h3').exists()).toBe(false)
    expect(wrapper.find('[role="alert"] button').text()).toBe('Try again')
  })

  it('shows the next page after an error on this one', async () => {
    const { wrapper, router } = await mountBoundary()
    expect(wrapper.find('[role="alert"]').exists()).toBe(true)

    await router.push('/transfers')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
    expect(wrapper.find('h1').text()).toBe('Transfers')
  })

  it('shows the library when Go to Library is used', async () => {
    const { wrapper } = await mountBoundary()

    await wrapper.find('a[href="/library"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
    expect(wrapper.find('h1').text()).toBe('Library')
  })
})
