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

  it('draws each icon as a hidden SVG, not a text glyph that can render as an emoji', async () => {
    toast.success('Card sent')
    toast.error('Upload failed')
    toast.info('Scanning library')
    await flushPromises()

    const icons = region().querySelectorAll('[data-test="toast-icon"]')
    expect(icons).toHaveLength(3)
    for (const icon of icons) {
      expect(icon.tagName.toLowerCase()).toBe('svg')
      expect(icon.getAttribute('aria-hidden')).toBe('true')
      expect(icon.getAttribute('stroke')).toBe('currentColor')
      expect(icon.querySelector('path')).not.toBeNull()
    }
    expect(region().textContent).not.toMatch(/[✓✕ℹ]/)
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

  it('uses the dark green token for success, which reaches 4.5:1 with white text', async () => {
    toast.success('Card sent')
    await flushPromises()

    const item = region().querySelector<HTMLElement>('.rounded-lg')!
    expect(item.className).toContain('bg-yoto-green-dark')
    expect(item.className).not.toContain('bg-green-600')
  })

  it('gives the Dismiss button a 44px target', async () => {
    toast.info('Scanning library')
    await flushPromises()

    const button = region().querySelector('button[aria-label="Dismiss"]')!
    expect(button.className).toContain('min-h-11')
    expect(button.className).toContain('min-w-11')
  })

  it('stays open while the pointer is over it', async () => {
    toast.success('Card sent')
    await flushPromises()
    const item = region().querySelector<HTMLElement>('.rounded-lg')!

    item.dispatchEvent(new MouseEvent('mouseenter'))
    vi.advanceTimersByTime(60_000)
    await flushPromises()
    expect(region().textContent).toContain('Card sent')

    item.dispatchEvent(new MouseEvent('mouseleave'))
    vi.advanceTimersByTime(5000)
    await flushPromises()
    expect(toast.toasts.value).toHaveLength(0)
  })

  it('stays open while focus is inside it', async () => {
    toast.success('Card sent')
    await flushPromises()
    const button = region().querySelector<HTMLButtonElement>('button[aria-label="Dismiss"]')!

    button.focus()
    vi.advanceTimersByTime(60_000)
    await flushPromises()
    expect(region().textContent).toContain('Card sent')

    button.blur()
    vi.advanceTimersByTime(5000)
    await flushPromises()
    expect(toast.toasts.value).toHaveLength(0)
  })
})
