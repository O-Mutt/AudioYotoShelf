import { expect, test, type Page } from '@playwright/test'
import { mockBackend, SAMPLE_BOOKS } from './helpers'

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

/** Serves 300 books, 24 to a page here, so the Library shows "Page 1 of 3" below a long grid. */
async function manyBooks(page: Page) {
  await page.route('**/api/libraries/library/*/items**', (route) => {
    const url = new URL(route.request().url())
    return route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify({
        results: Array.from({ length: 24 }, (_, i) => ({ ...SAMPLE_BOOKS[0], id: `b${i + 1}` })),
        total: 300,
        limit: 100,
        page: Number(url.searchParams.get('page') ?? 0),
      }),
    })
  })
}

/** Every visible button and link in the page body (not the nav or a card) shorter than 44px. */
async function shortTargets(page: Page) {
  return page.evaluate(() =>
    [...document.querySelectorAll<HTMLElement>('main button, main a, main select')]
      .filter((el) => el.offsetParent !== null)
      // Cards are large links; the card plan panel is outside this pass.
      .filter((el) => !el.closest('[data-testid="card-plan"]'))
      .map((el) => ({
        text: el.innerText.trim() || el.getAttribute('aria-label'),
        h: el.offsetHeight,
      }))
      .filter(({ h }) => h < 44),
  )
}

const fitsWidth = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)

test.describe('Library, Book and Series detail at 375px', () => {
  test.use({ viewport: { width: 375, height: 740 } })

  test('every button, link and pill is at least 44px tall', async ({ page }) => {
    await manyBooks(page)
    await page.goto('/library')
    await expect(page.getByText('Page 1 of 3')).toBeVisible()
    await page.getByRole('searchbox', { name: 'Search books' }).fill('very')
    await expect(page.getByRole('button', { name: 'Clear search' })).toBeVisible()
    expect(await shortTargets(page)).toEqual([])

    await page.getByRole('button', { name: 'Series' }).click()
    await expect(page.getByTestId('series-card-s1')).toBeVisible()
    expect(await shortTargets(page)).toEqual([])

    await page.getByTestId('series-card-s1').click()
    await expect(page.getByTestId('series-book-b1')).toBeVisible()
    expect(await shortTargets(page)).toEqual([])

    await page.getByTestId('series-book-b1').click()
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
    expect(await shortTargets(page)).toEqual([])
  })

  test('pagination wraps without sideways scroll, and Next lands on the top of the new page', async ({
    page,
  }) => {
    await manyBooks(page)
    await page.goto('/library')
    const row = page.getByTestId('pagination')
    await expect(row).toContainText('Page 1 of 3')
    expect(await fitsWidth(page)).toBe(true)
    const box = await row.boundingBox()
    expect(box!.x + box!.width).toBeLessThanOrEqual(375)

    await row.getByRole('button', { name: 'Next' }).scrollIntoViewIfNeeded()
    expect(await page.evaluate(() => window.scrollY)).toBeGreaterThan(500)
    await row.getByRole('button', { name: 'Next' }).click()

    await expect(row).toContainText('Page 2 of 3')
    await expect(page.getByTestId('library-results')).toBeFocused()
    const top = await page.getByTestId('library-results').boundingBox()
    expect(top!.y).toBeGreaterThanOrEqual(0)
    expect(top!.y).toBeLessThan(100)
  })
})

test('Book detail opened from a series goes back to that series', async ({ page }) => {
  await page.goto('/series/s1?libraryId=lib-1')
  await page.getByTestId('series-book-b1').click()
  await expect(page).toHaveURL(/\/book\/b1$/)

  const back = page.locator('[data-test="back-to-library"]')
  await expect(back).toHaveText('← Back to The Sample Series')
  await back.click()
  await expect(page).toHaveURL(/\/series\/s1\?libraryId=lib-1$/)
})

test('Book detail loaded directly goes back to the Library', async ({ page }) => {
  await page.goto('/book/b1')
  await expect(page.locator('[data-test="back-to-library"]')).toHaveText('← Back to Library')
})

// #209: a disabled shared button looks disabled, and keyboard focus draws the same yoto-blue
// outline on every .btn-* button.
test('Previous on page 1 looks disabled, and a focused pager button shows the yoto-blue outline', async ({
  page,
}) => {
  await manyBooks(page)
  await page.goto('/library')
  const row = page.getByTestId('pagination')
  await expect(row).toContainText('Page 1 of 3')

  const previous = row.getByRole('button', { name: 'Previous' })
  await expect(previous).toBeDisabled()
  const look = await previous.evaluate((el) => {
    const style = getComputedStyle(el)
    return { opacity: style.opacity, cursor: style.cursor }
  })
  expect(look).toEqual({ opacity: '0.5', cursor: 'not-allowed' })

  await tabTo(page, '[data-testid="pagination"] button:not([disabled])')
  // transition-colors also animates outline-color, so wait for it to settle.
  await expect
    .poll(() =>
      page.evaluate(() => {
        const style = getComputedStyle(document.activeElement!)
        return { style: style.outlineStyle, color: style.outlineColor, offset: style.outlineOffset }
      }),
    )
    .toEqual({ style: 'solid', color: 'rgb(47, 116, 192)', offset: '2px' })
})
