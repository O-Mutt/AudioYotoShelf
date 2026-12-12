import { expect, test, type Page } from '@playwright/test'
import { mockBackend } from './helpers'

/** Press Tab until the element matching `selector` has focus, as a keyboard-only user would. */
async function tabTo(page: Page, selector: string) {
  // Tabbing before the target renders walks past it, so wait for it first.
  await page.locator(selector).first().waitFor()
  for (let i = 0; i < 40; i++) {
    await page.keyboard.press('Tab')
    if (await page.evaluate((sel) => document.activeElement?.matches(sel) ?? false, selector)) {
      return
    }
  }
  throw new Error(`Tab never reached ${selector}`)
}

async function hasFocusRing(page: Page) {
  return page.evaluate(() => {
    const el = document.activeElement as HTMLElement
    return getComputedStyle(el).outlineStyle !== 'none'
  })
}

test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => localStorage.removeItem('ays:library:viewMode'))
  await mockBackend(page, { signedIn: true, withBooks: true })
})

test('a keyboard user can open a book from the Library and get back', async ({ page }) => {
  await page.goto('/library')
  await expect(page.getByTestId('book-card-b1')).toBeVisible()

  await tabTo(page, '[data-testid="book-card-b1"]')
  expect(await hasFocusRing(page)).toBe(true)
  await page.keyboard.press('Enter')

  await expect(page).toHaveURL(/\/book\/b1$/)
  await expect(page.getByRole('heading', { level: 1 })).toContainText('The Very Long Title')

  await tabTo(page, '[data-test="back-to-library"]')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/\/library$/)
})

test('a keyboard user can open a series, then a book in it', async ({ page }) => {
  await page.goto('/library')
  await tabTo(page, 'button[aria-pressed="false"]')
  await expect(page.locator(':focus')).toHaveText('Series')
  await page.keyboard.press('Enter')

  await tabTo(page, '[data-testid="series-card-s1"]')
  expect(await hasFocusRing(page)).toBe(true)
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/\/series\/s1/)

  await tabTo(page, '[data-testid="series-book-b1"]')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/\/book\/b1$/)
})

test('a keyboard user can select books for a batch transfer', async ({ page }) => {
  await page.goto('/library')
  await tabTo(page, 'button[title="Select multiple books for batch transfer"]')
  await page.keyboard.press('Enter')

  await tabTo(page, '[data-testid="book-card-b1"]')
  await page.keyboard.press('Space')

  await expect(page.getByTestId('book-card-b1')).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByText('1 selected')).toBeVisible()
})

test.describe('Book detail on a 375px phone', () => {
  test.use({ viewport: { width: 375, height: 740 } })

  test('puts the cover above the title and does not scroll sideways', async ({ page }) => {
    await page.goto('/book/b1')

    const title = page.getByRole('heading', { level: 1 })
    await expect(title).toBeVisible()
    const cover = await page.locator('[data-test="book-cover"]').boundingBox()
    const heading = await title.boundingBox()

    expect(heading!.y).toBeGreaterThanOrEqual(cover!.y + cover!.height)
    expect(heading!.width).toBeGreaterThan(300)
    const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
    expect(fits).toBe(true)
  })
})
