import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, ref } from 'vue'
import { useConnectionStore } from '@/stores/connectionStore'
import { usePageTitle } from '@/router/pageTitle'
import router from '@/router'

// The router loads each page lazily during a navigation; the pages themselves are not under test.
vi.mock('@/views/LibraryView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('@/views/BookDetailView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('@/views/SeriesDetailView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('@/views/TransfersView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('@/views/CardsView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('@/views/SettingsView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('@/views/AdminView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('@/views/SetupView.vue', () => ({ default: { template: '<div />' } }))

describe('page titles', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    useConnectionStore().status = {
      absConnected: true,
      yotoConnected: true,
      username: 'reader',
      isAdmin: true,
    } as never
  })

  it.each([
    ['/library', 'Library · AudioYotoShelf'],
    ['/book/b1', 'Book · AudioYotoShelf'],
    ['/series/s1', 'Series · AudioYotoShelf'],
    ['/transfers', 'Transfers · AudioYotoShelf'],
    ['/cards', 'My Cards · AudioYotoShelf'],
    ['/settings', 'Settings · AudioYotoShelf'],
    ['/admin', 'Admin · AudioYotoShelf'],
    ['/setup', 'Connect · AudioYotoShelf'],
  ])('gives %s its own browser title', async (path, title) => {
    // Start elsewhere, so every case is a real navigation that runs the after hook.
    await router.push(path === '/settings' ? '/library' : '/settings')

    await router.push(path)

    expect(document.title).toBe(title)
  })

  it('lets a page replace its title with a name it loads', async () => {
    await router.push('/book/b1')
    const name = ref<string | undefined>(undefined)
    const Page = defineComponent({
      setup() {
        usePageTitle(() => name.value)
        return () => h('div')
      },
    })

    mount(Page)
    expect(document.title).toBe('Book · AudioYotoShelf')

    name.value = 'The Hobbit'
    await flushPromises()
    expect(document.title).toBe('The Hobbit · AudioYotoShelf')
  })
})
