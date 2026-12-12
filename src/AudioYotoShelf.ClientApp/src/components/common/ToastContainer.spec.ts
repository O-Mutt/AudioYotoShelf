import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useToast } from '@/composables/useToast'
import ToastContainer from '@/components/common/ToastContainer.vue'

const toast = useToast()

function region(): HTMLElement {
  return document.body.querySelector('[aria-live]')!
}

describe('ToastContainer', () => {
  let wrapper: VueWrapper

  beforeEach(() => {
    vi.useFakeTimers()
    wrapper = mount(ToastContainer, { attachTo: document.body })
  })

  afterEach(() => {
    toast.toasts.value = []
    wrapper.unmount()
    vi.useRealTimers()
  })

  it('renders toasts inside a polite live region that exists before any toast', async () => {
    expect(region().getAttribute('aria-live')).toBe('polite')

    toast.success('Card sent')
    await flushPromises()

    expect(region().textContent).toContain('Card sent')
  })

  it('marks only error toasts as alerts', async () => {
    toast.error('Upload failed')
    toast.info('Scanning library')
    await flushPromises()

    const alerts = region().querySelectorAll('[role="alert"]')
    expect(alerts).toHaveLength(1)
    expect(alerts[0]!.textContent).toContain('Upload failed')
  })

  it('hides the icon glyph from screen readers', async () => {
    toast.success('Card sent')
    await flushPromises()

    const glyph = Array.from(region().querySelectorAll('span')).find(
      (s) => s.textContent?.trim() === '✓',
    )
    expect(glyph?.getAttribute('aria-hidden')).toBe('true')
  })

  it('can be dismissed with a keyboard-reachable Dismiss button', async () => {
    toast.info('Scanning library')
    await flushPromises()

    const button = region().querySelector<HTMLButtonElement>('button[aria-label="Dismiss"]')!
    expect(button.type).toBe('button')
    button.focus()
    expect(document.activeElement).toBe(button)
    button.click()
    await flushPromises()

    expect(toast.toasts.value).toHaveLength(0)
  })

  it('uses theme tokens for info and error toasts', async () => {
    toast.info('Info')
    toast.error('Error')
    await flushPromises()

    const items = region().querySelectorAll<HTMLElement>('.rounded-lg')
    expect(items[0]!.className).toContain('bg-yoto-blue')
    expect(items[1]!.className).toContain('bg-yoto-red')
  })
})
