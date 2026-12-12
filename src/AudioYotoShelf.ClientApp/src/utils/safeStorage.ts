/**
 * localStorage that never throws. With site data blocked, even reading `window.localStorage`
 * throws a SecurityError, and an unguarded read at start-up stops the app from loading. When the
 * browser refuses, values are kept in memory instead, so they last for this page's session.
 */
const memory = new Map<string, string>()

export function readStorage(key: string): string | null {
  try {
    return localStorage.getItem(key)
  } catch {
    return memory.get(key) ?? null
  }
}

export function writeStorage(key: string, value: string): void {
  try {
    localStorage.setItem(key, value)
  } catch {
    memory.set(key, value)
  }
}

export function removeStorage(key: string): void {
  memory.delete(key)
  try {
    localStorage.removeItem(key)
  } catch {
    /* nothing stored outside memory */
  }
}
