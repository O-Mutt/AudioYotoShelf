import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { useLibraryStore } from '@/stores/libraryStore'
import { blockLocalStorage } from '@/test/blockLocalStorage'
import BookLayoutSwitch from './BookLayoutSwitch.vue'

vi.mock('@/services/api', () => ({
  libraryApi: {},
  authApi: { getConnectionStatus: vi.fn(), logout: vi.fn() },
}))

const KEY = 'ays:library:bookLayout'

function mountSwitch() {
  const wrapper = mount(BookLayoutSwitch)
  return {
    wrapper,
    cards: () => wrapper.get('button[aria-label="Card view"]'),
    list: () => wrapper.get('button[aria-label="List view"]'),
  }
}

describe('BookLayoutSwitch', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
  })

  it('names both buttons and marks Cards as active by default', () => {
    const { wrapper, cards, list } = mountSwitch()

    expect(wrapper.get('[role="group"]').attributes('aria-label')).toBe('Book layout')
    expect(cards().attributes('aria-pressed')).toBe('true')
    expect(list().attributes('aria-pressed')).toBe('false')
    expect(cards().get('svg').attributes('aria-hidden')).toBe('true')
    expect(cards().classes()).toContain('h-11')
  })

  it('switches to List, says so with aria-pressed, and remembers it for the next visit', async () => {
    const { list, cards } = mountSwitch()

    await list().trigger('click')

    expect(useLibraryStore().bookLayout).toBe('list')
    expect(list().attributes('aria-pressed')).toBe('true')
    expect(cards().attributes('aria-pressed')).toBe('false')
    expect(localStorage.getItem(KEY)).toBe('list')

    setActivePinia(createPinia())
    expect(useLibraryStore().bookLayout).toBe('list')
  })

  it('opens in Cards when the stored value is not a known layout', () => {
    localStorage.setItem(KEY, 'table')

    expect(useLibraryStore().bookLayout).toBe('cards')
  })

  it('still switches for the session when localStorage is blocked', async () => {
    const unblock = blockLocalStorage()
    try {
      const { list, cards } = mountSwitch()
      expect(cards().attributes('aria-pressed')).toBe('true')

      await list().trigger('click')
      await nextTick()

      expect(useLibraryStore().bookLayout).toBe('list')
      expect(list().attributes('aria-pressed')).toBe('true')
    } finally {
      unblock()
    }
  })
})
