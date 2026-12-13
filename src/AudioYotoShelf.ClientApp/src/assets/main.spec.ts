// The app tsconfig has no Node types; this test reads main.css from disk.
/// <reference types="node" />
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'

// Read from disk: Vitest serves a CSS import, even with ?raw, as an empty string.
const css = readFileSync(resolve(__dirname, 'main.css'), 'utf8')

/** The @apply list of one component class in main.css, as a list of utility names. */
function utilities(selector: string): string[] {
  const block = css.match(new RegExp(`\\${selector}\\s*\\{([^}]*)\\}`))
  if (!block) throw new Error(`${selector} not found in main.css`)
  return block[1]!
    .replace(/@apply|;/g, ' ')
    .split(/\s+/)
    .filter(Boolean)
}

describe('main.css shared controls', () => {
  it.each(['.btn-primary', '.btn-secondary', '.btn-danger'])(
    '%s looks disabled when disabled and draws its own focus outline',
    (selector) => {
      expect(utilities(selector)).toEqual(
        expect.arrayContaining([
          'disabled:opacity-50',
          'disabled:cursor-not-allowed',
          'focus-visible:outline-2',
          'focus-visible:outline-offset-2',
          'focus-visible:outline-yoto-blue',
        ]),
      )
    },
  )

  it('.input-field is a 44px target and looks disabled when disabled', () => {
    expect(utilities('.input-field')).toEqual(
      expect.arrayContaining(['min-h-11', 'disabled:bg-gray-100', 'disabled:text-gray-500']),
    )
  })

  it('.input-field keeps an outline that forced-colors mode can draw on focus', () => {
    // forced-colors mode removes box shadows, so the ring alone shows nothing in high contrast.
    expect(utilities('.input-field')).toEqual(
      expect.arrayContaining(['focus:outline-hidden', 'focus:ring-2']),
    )
    expect(utilities('.input-field')).not.toContain('focus:outline-none')
  })

  it('defines no unused yoto-purple colour', () => {
    expect(css).not.toContain('yoto-purple')
  })
})
