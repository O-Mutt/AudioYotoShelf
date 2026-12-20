import { expect, test, type Page } from '@playwright/test'
import { mockBackend, SAMPLE_BOOKS } from './helpers'

// #223: these text links used the browser's own focus ring while every other control drew the
// yoto-blue outline.

const YOTO_BLUE = 'rgb(47, 116, 192)'

/** Press Tab until the element matching `selector` has focus, as a keyboard-only user would. */
async function tabTo(page: Page, selector: string) {
  await page.locator(selector).first().waitFor()
  for (let i = 0; i < 60; i++) {
    await page.keyboard.press('Tab')
    if (await page.evaluate((sel) => document.activeElement?.matches(sel) ?? false, selector)) {
      return
    }
  }
  throw new Error(`Tab never reached ${selector}`)
}

async function expectYotoBlueOutline(page: Page, selector: string) {
  await tabTo(page, selector)
  const outline = await page.evaluate(() => {
    const style = getComputedStyle(document.activeElement as HTMLElement)
    return { style: style.outlineStyle, color: style.outlineColor, width: style.outlineWidth }
  })
  expect(outline).toEqual({ style: 'solid', color: YOTO_BLUE, width: '2px' })
}

test('Book detail: Back and Reset to suggested show the yoto-blue outline', async ({ page }) => {
  await mockBackend(page, { signedIn: true, withBooks: true })
  await page.route(
    (url) => url.pathname === '/api/libraries/items/b1',
    (route) =>
      route.fulfill({
        json: {
          item: SAMPLE_BOOKS[0],
          ageSuggestion: {
            suggestedMinAge: 8,
            suggestedMaxAge: 12,
            reason: 'Middle grade',
            signals: [],
          },
          trackSplits: [],
          existingTransfer: null,
        },
      }),
  )
  await page.goto('/book/b1')

  await expectYotoBlueOutline(page, '[data-test="back-to-library"]')

  await page.locator('[data-test="min-age"]').fill('5')
  await expectYotoBlueOutline(page, '[data-test="reset-age"]')
})

test('Series detail: Back to Library shows the yoto-blue outline', async ({ page }) => {
  await mockBackend(page, { signedIn: true, withBooks: true })
  await page.goto('/series/s1?libraryId=lib-1')

  await expectYotoBlueOutline(page, '[data-test="back-to-library"]')
})

test('Settings: Background jobs shows the yoto-blue outline', async ({ page }) => {
  await mockBackend(page, { signedIn: true, isAdmin: true, hangfireDashboardEnabled: true })
  await page.goto('/settings')

  await expectYotoBlueOutline(page, '[data-test="hangfire-link"]')
})

test('Transfers: View series and Browse your library show the yoto-blue outline', async ({
  page,
}) => {
  await mockBackend(page, { signedIn: true })
  let sets: unknown[] = [
    {
      id: 'set-1',
      name: 'The Sample Series',
      absSeriesId: 's1',
      absLibraryId: 'lib-1',
      status: 'Complete',
      cardCount: 0,
      sentCount: 0,
      lastActivityAt: '2026-12-01T10:00:00Z',
      cards: [],
    },
  ]
  await page.route(
    (url) => url.pathname === '/api/cardsets/sends',
    (route) => route.fulfill({ json: { sets, olderCount: 0 } }),
  )
  await page.goto('/transfers')
  await expectYotoBlueOutline(page, '[data-test="card-set-series"]')

  sets = []
  await page.reload()
  await expectYotoBlueOutline(page, '[data-test="browse-library"]')
})
