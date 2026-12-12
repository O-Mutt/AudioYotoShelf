import { expect, test } from '@playwright/test'
import { mockBackend } from './helpers'

// With site data blocked, the browser throws on every `window.localStorage` access.
test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => {
    Object.defineProperty(window, 'localStorage', {
      configurable: true,
      get() {
        throw new DOMException('The operation is insecure.', 'SecurityError')
      },
    })
  })
})

test('with localStorage blocked, a user can sign in, see the Library and switch layout', async ({
  page,
}) => {
  const errors: string[] = []
  page.on('pageerror', (err) => errors.push(err.message))
  await mockBackend(page, { withBooks: true })

  await page.goto('/')
  expect(
    await page.evaluate(() => {
      try {
        void window.localStorage
        return false
      } catch {
        return true
      }
    }),
  ).toBe(true)
  await expect(page).toHaveURL(/\/setup/)

  await page.locator('input[type="url"]').fill('http://localhost:13378')
  await page.locator('input[type="text"]').first().fill('alice')
  await page.locator('input[type="password"]').fill('password')
  await page.getByRole('button', { name: 'Connect', exact: true }).click()
  await page.getByRole('button', { name: /Continue/ }).click()

  await expect(page).toHaveURL(/\/library/)
  await expect(page.getByTestId('book-card-b1')).toBeVisible()

  await page.getByRole('button', { name: 'List view' }).click()
  await expect(page.getByTestId('book-row-b1')).toBeVisible()
  await expect(page.getByRole('button', { name: 'List view' })).toHaveAttribute(
    'aria-pressed',
    'true',
  )

  expect(errors).toEqual([])
})
