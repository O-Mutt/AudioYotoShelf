import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { blockLocalStorage } from '@/test/blockLocalStorage'

// Fresh module per test, so values kept in memory by one test do not leak into the next.
async function load() {
  vi.resetModules()
  return import('./safeStorage')
}

describe('safeStorage', () => {
  let unblock: (() => void) | null = null

  beforeEach(() => {
    localStorage.clear()
  })

  afterEach(() => {
    unblock?.()
    unblock = null
  })

  it('reads, writes and removes through localStorage when it works', async () => {
    const { readStorage, writeStorage, removeStorage } = await load()

    writeStorage('k', 'v')
    expect(localStorage.getItem('k')).toBe('v')
    expect(readStorage('k')).toBe('v')

    removeStorage('k')
    expect(localStorage.getItem('k')).toBeNull()
    expect(readStorage('k')).toBeNull()
  })

  it('does not throw when localStorage is blocked, and keeps values in memory instead', async () => {
    const { readStorage, writeStorage, removeStorage } = await load()
    unblock = blockLocalStorage()
    expect(() => localStorage).toThrow()

    expect(readStorage('k')).toBeNull()
    writeStorage('k', 'v')
    expect(readStorage('k')).toBe('v')
    removeStorage('k')
    expect(readStorage('k')).toBeNull()
  })
})
