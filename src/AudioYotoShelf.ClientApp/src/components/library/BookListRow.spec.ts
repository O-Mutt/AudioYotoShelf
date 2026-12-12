import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import type { AbsLibraryItem } from '@/types'
import BookListRow from './BookListRow.vue'

const BOOK = {
  id: 'b1',
  libraryId: 'lib-1',
  media: {
    metadata: {
      title: 'The Lion, the Witch and the Wardrobe',
      authors: [{ id: 'a1', name: 'C. S. Lewis' }],
      series: [{ id: 's1', name: 'The Chronicles of Narnia', sequence: '2' }],
    },
    duration: 4 * 3600 + 12 * 60,
    numChapters: 17,
  },
} as unknown as AbsLibraryItem

async function mountRow(props: Partial<{ selectionMode: boolean; selected: boolean }> = {}) {
  const Blank = { template: '<div />' }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/library', name: 'library', component: Blank },
      { path: '/book/:itemId', name: 'book-detail', component: Blank },
    ],
  })
  await router.push('/library')
  const wrapper = mount(BookListRow, {
    props: { item: BOOK, coverUrl: '/cover/b1', selectionMode: false, selected: false, ...props },
    global: { plugins: [router] },
  })
  return { wrapper, router }
}

describe('BookListRow', () => {
  it('is a link to the book with a focus ring, and shows title, author and meta', async () => {
    const { wrapper } = await mountRow()

    const row = wrapper.get('[data-testid="book-row-b1"]')
    expect(row.element.tagName).toBe('A')
    expect(row.attributes('href')).toBe('/book/b1')
    expect(row.classes()).toEqual(
      expect.arrayContaining(['focus-visible:outline-2', 'focus-visible:outline-yoto-blue']),
    )
    expect(row.classes()).toContain('min-h-11')

    const title = row.get('[title="The Lion, the Witch and the Wardrobe"]')
    expect(title.classes()).toContain('truncate')
    expect(row.text()).toContain('C. S. Lewis')
    expect(row.get('[data-test="row-series"]').text()).toContain('The Chronicles of Narnia')
    expect(row.get('[data-test="row-series"]').text()).toContain('#2')
    expect(row.get('[data-test="row-duration"]').text()).toBe('4h 12m')
    expect(row.get('[data-test="row-chapters"]').text()).toBe('17 chapters')
    expect(row.get('img').attributes('alt')).toBe('')
    expect(row.find('[aria-hidden="true"].rounded-full').exists()).toBe(false)
  })

  it('opens the book on click', async () => {
    const { wrapper, router } = await mountRow()

    await wrapper.get('a').trigger('click')
    await new Promise((r) => setTimeout(r))

    expect(router.currentRoute.value.fullPath).toBe('/book/b1')
  })

  it('becomes a toggle button with the tick first in selection mode', async () => {
    const { wrapper, router } = await mountRow({ selectionMode: true, selected: true })

    const row = wrapper.get('[data-testid="book-row-b1"]')
    expect(row.element.tagName).toBe('BUTTON')
    expect(row.attributes('type')).toBe('button')
    expect(row.attributes('aria-pressed')).toBe('true')
    expect(row.classes()).toContain('bg-yoto-blue/10')

    const lead = row.element.firstElementChild!
    expect(lead.firstElementChild!.getAttribute('aria-hidden')).toBe('true')
    expect(lead.firstElementChild!.querySelector('svg')).not.toBeNull()

    await row.trigger('click')
    expect(wrapper.emitted('toggle')).toEqual([['b1']])
    expect(router.currentRoute.value.fullPath).toBe('/library')
  })

  it('starts selection on right-click', async () => {
    const { wrapper } = await mountRow()

    await wrapper.get('a').trigger('contextmenu')

    expect(wrapper.emitted('select-start')).toEqual([['b1']])
  })

  it('leaves out series and meta it does not have', async () => {
    const Blank = { template: '<div />' }
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/book/:itemId', name: 'book-detail', component: Blank }],
    })
    const book = { ...BOOK, media: null } as AbsLibraryItem
    const wrapper = mount(BookListRow, {
      props: { item: book, coverUrl: '', selectionMode: false, selected: false },
      global: { plugins: [router] },
    })

    expect(wrapper.text()).toContain('Unknown')
    expect(wrapper.get('[data-test="row-series"]').classes()).toContain('max-sm:hidden')
    expect(wrapper.get('[data-test="row-duration"]').text()).toBe('')
  })
})
