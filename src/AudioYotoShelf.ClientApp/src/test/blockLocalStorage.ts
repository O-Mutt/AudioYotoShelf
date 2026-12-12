/**
 * Makes every access to `localStorage` throw, as a browser does when site data is blocked: the
 * `window.localStorage` getter itself throws a SecurityError. Returns a function that restores it.
 */
export function blockLocalStorage(): () => void {
  const original = Object.getOwnPropertyDescriptor(globalThis, 'localStorage')
  Object.defineProperty(globalThis, 'localStorage', {
    configurable: true,
    get() {
      throw new DOMException('The operation is insecure.', 'SecurityError')
    },
  })
  return () => {
    if (original) Object.defineProperty(globalThis, 'localStorage', original)
  }
}
