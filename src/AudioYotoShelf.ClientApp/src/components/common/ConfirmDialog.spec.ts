import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it } from 'vitest'
import { useConfirm } from '@/composables/useConfirm'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'

const { confirm, isOpen } = useConfirm()

function dialog(): HTMLElement | null {
  return document.body.querySelector('[role="dialog"]')
}

function pressKey(key: string, init: KeyboardEventInit = {}) {
  document.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, ...init }))
}

describe('ConfirmDialog', () => {
  let wrapper: VueWrapper
  let trigger: HTMLButtonElement

  function setup() {
    trigger = document.createElement('button')
    trigger.textContent = 'Delete'
    document.body.appendChild(trigger)
    trigger.focus()
    wrapper = mount(ConfirmDialog, { attachTo: document.body })
  }

  afterEach(() => {
    if (isOpen.value) useConfirm().handleCancel()
    wrapper?.unmount()
    trigger?.remove()
  })

  it('is announced as a modal dialog named by its title', async () => {
    setup()
    void confirm({ title: 'Delete card?', message: 'This cannot be undone.' })
    await flushPromises()

    const el = dialog()!
    expect(el.getAttribute('aria-modal')).toBe('true')
    const title = document.getElementById(el.getAttribute('aria-labelledby')!)
    expect(title?.textContent).toBe('Delete card?')
    expect(title?.tagName).toBe('H2')
    const message = document.getElementById(el.getAttribute('aria-describedby')!)
    expect(message?.textContent).toBe('This cannot be undone.')
  })

  it('closes on Escape and resolves as cancelled', async () => {
    setup()
    const result = confirm({ title: 'Delete card?', message: 'Sure?' })
    await flushPromises()

    pressKey('Escape')

    await expect(result).resolves.toBe(false)
    expect(isOpen.value).toBe(false)
  })

  it('moves focus into the dialog and returns it to the trigger when it closes', async () => {
    setup()
    const result = confirm({ title: 'Send?', message: 'Send the card?' })
    await flushPromises()

    expect(dialog()!.contains(document.activeElement)).toBe(true)
    expect(document.activeElement?.textContent?.trim()).toBe('Confirm')

    ;(document.activeElement as HTMLButtonElement).click()
    await expect(result).resolves.toBe(true)
    await flushPromises()

    expect(document.activeElement).toBe(trigger)
  })

  it('starts on Cancel for a destructive action', async () => {
    setup()
    void confirm({ title: 'Delete?', message: 'Gone for good.', variant: 'danger' })
    await flushPromises()

    expect(document.activeElement?.textContent?.trim()).toBe('Cancel')
  })

  it('keeps Tab focus inside the dialog', async () => {
    setup()
    void confirm({ title: 'Send?', message: 'Send the card?' })
    await flushPromises()
    const [cancel, ok] = Array.from(dialog()!.querySelectorAll('button'))

    ok!.focus()
    pressKey('Tab')
    expect(document.activeElement).toBe(cancel)

    pressKey('Tab', { shiftKey: true })
    expect(document.activeElement).toBe(ok)
  })

  it('uses the theme button styles for each variant', async () => {
    setup()
    void confirm({ title: 'Delete?', message: 'Gone.', variant: 'danger' })
    await flushPromises()
    expect(dialog()!.querySelectorAll('button')[1]!.className).toContain('btn-danger')

    useConfirm().handleCancel()
    void confirm({ title: 'Send?', message: 'Send.' })
    await flushPromises()
    expect(dialog()!.querySelectorAll('button')[1]!.className).toContain('btn-primary')
  })
})
