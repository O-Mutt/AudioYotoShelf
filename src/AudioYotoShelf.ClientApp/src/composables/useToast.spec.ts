import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useToast } from '@/composables/useToast'

const toast = useToast()
const ids = () => toast.toasts.value.map((t) => t.id)

describe('useToast', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => {
    ids().forEach((id) => toast.dismiss(id))
    vi.useRealTimers()
  })

  it('closes a toast after its duration', () => {
    toast.success('Card sent')

    vi.advanceTimersByTime(4999)
    expect(ids()).toHaveLength(1)
    vi.advanceTimersByTime(1)
    expect(ids()).toHaveLength(0)
  })

  it('keeps a toast open while it is held, then closes it after the time it had left', () => {
    toast.success('Card sent')
    const [id] = ids()

    vi.advanceTimersByTime(3000)
    toast.pause(id!, 'hover')
    vi.advanceTimersByTime(60_000)
    expect(ids()).toEqual([id])

    toast.resume(id!, 'hover')
    vi.advanceTimersByTime(1999)
    expect(ids()).toEqual([id])
    vi.advanceTimersByTime(1)
    expect(ids()).toEqual([])
  })

  it('stays open until both the pointer and focus have left', () => {
    toast.error('Upload failed')
    const [id] = ids()

    toast.pause(id!, 'hover')
    toast.pause(id!, 'focus')
    toast.resume(id!, 'hover')
    vi.advanceTimersByTime(60_000)
    expect(ids()).toEqual([id])

    toast.resume(id!, 'focus')
    vi.advanceTimersByTime(8000)
    expect(ids()).toEqual([])
  })

  it('does not restart a toast that was not held', () => {
    toast.info('Scanning library')
    const [id] = ids()

    vi.advanceTimersByTime(4000)
    toast.resume(id!, 'focus')
    vi.advanceTimersByTime(1000)

    expect(ids()).toEqual([])
  })
})
