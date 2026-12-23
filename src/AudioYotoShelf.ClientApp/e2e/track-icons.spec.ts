import { expect, test, type Page } from '@playwright/test'
import { fakeHub } from './fakeHub'
import { bookDetailResponse, mockBackend, trackResponse, transferResponse } from './helpers'

// A 1x1 PNG; the page scales it up, so any real picture will do.
const PNG = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==',
  'base64',
)

const icon = (name: string) => `https://icons.example/${name}.png`

const SHARED = transferResponse({
  id: 'shared',
  bookTitle: 'One Icon Book',
  tracks: [0, 1, 2].map((i) =>
    trackResponse(i, { iconUrl: icon('book'), iconSource: 'BookIcon', iconId: 'book' }),
  ),
})

const MIXED = transferResponse({
  id: 'mixed',
  bookTitle: 'Mixed Sources Book',
  tracks: [
    trackResponse(0, { iconUrl: icon('a'), iconSource: 'GeminiGenerated', iconId: 'a' }),
    trackResponse(1, { iconUrl: icon('b'), iconSource: 'YotoPublicLibrary', iconId: 'b' }),
    trackResponse(2, { iconUrl: icon('c'), iconSource: 'BookIcon', iconId: 'c' }),
    trackResponse(3, { iconUrl: icon('d'), iconSource: 'YotoLibraryLoose', iconId: 'd' }),
    trackResponse(4, { iconUrl: null }),
  ],
})

const NONE = transferResponse({
  id: 'none',
  bookTitle: 'No Icon Book',
  tracks: [trackResponse(0), trackResponse(1)],
})

// Yoto's upload answer can carry no URL, so the icon is on the card but there is nothing to show.
const NO_PREVIEW = transferResponse({
  id: 'no-preview',
  bookTitle: 'No Preview Book',
  tracks: [0, 1].map((i) =>
    trackResponse(i, { iconUrl: null, iconSource: 'GeminiGenerated', iconId: 'made' }),
  ),
})

async function serve(page: Page, results = [SHARED, MIXED, NONE, NO_PREVIEW]) {
  await fakeHub(page)
  await page.route('https://icons.example/**', (route) =>
    route.fulfill({ status: 200, contentType: 'image/png', body: PNG }),
  )
  await page.route(
    (url) => url.pathname === '/api/transfers',
    (route) => route.fulfill({ json: { results, total: results.length } }),
  )
}

const card = (page: Page, title: string) =>
  page.locator('[data-test="transfer"]').filter({ hasText: title })

test.beforeEach(async ({ page }) => {
  await mockBackend(page, { signedIn: true })
})

test('a book with one shared icon says so, and shows it on every track', async ({ page }) => {
  await serve(page)
  await page.goto('/transfers')

  const book = card(page, 'One Icon Book')
  await expect(book.getByText('3 tracks share one icon.')).toBeVisible()
  await book.getByRole('button', { name: /Show tracks/ }).click()
  await expect(book.locator('[data-test="track-icon"]')).toHaveCount(3)
  await expect(book.locator('[data-test="track-icon-source"]')).toHaveText([
    'Icon: Book icon',
    'Icon: Book icon',
    'Icon: Book icon',
  ])
})

test('a mix of sources names each in words and says what Gemini did not make', async ({ page }) => {
  await serve(page)
  await page.goto('/transfers')

  const book = card(page, 'Mixed Sources Book')
  await expect(book.getByText('Gemini did not make an icon for 2 tracks')).toBeVisible()
  await book.getByRole('button', { name: /Show tracks/ }).click()
  await expect(book.locator('[data-test="track-icon-source"]')).toHaveText([
    'Icon: Generated',
    'Icon: Yoto library',
    'Icon: Book icon',
    'Icon: Closest Yoto library icon',
    'No icon',
  ])
  await expect(book.getByText('share one icon')).toHaveCount(0)
})

test('a book with no icons shows the "No icon" state and no broken picture', async ({ page }) => {
  await serve(page)
  await page.goto('/transfers')

  const book = card(page, 'No Icon Book')
  await book.getByRole('button', { name: /Show tracks/ }).click()
  await expect(book.locator('[data-test="track-icon"]')).toHaveCount(0)
  await expect(book.locator('[data-test="track-icon-source"]')).toHaveText(['No icon', 'No icon'])
  await expect(book.locator('[data-test="track-icon-placeholder"]').first()).toBeVisible()
})

test('an icon URL that fails to load keeps the source and says "no preview"', async ({ page }) => {
  await serve(page, [SHARED])
  await page.route('https://icons.example/**', (route) => route.abort())
  await page.goto('/transfers')

  const book = card(page, 'One Icon Book')
  await book.getByRole('button', { name: /Show tracks/ }).click()
  await expect(book.locator('[data-test="track-icon-source"]')).toHaveText([
    'Icon: Book icon (no preview)',
    'Icon: Book icon (no preview)',
    'Icon: Book icon (no preview)',
  ])
  await expect(book.getByText('3 tracks share one icon.')).toBeVisible()
})

test('an icon with no URL shows its source and "no preview", and is not counted as missing', async ({
  page,
}) => {
  await serve(page)
  await page.goto('/transfers')

  const book = card(page, 'No Preview Book')
  await expect(book.getByText('2 tracks share one icon.')).toBeVisible()
  await expect(book.getByText('Gemini did not make an icon')).toHaveCount(0)
  await book.getByRole('button', { name: /Show tracks/ }).click()
  await expect(book.locator('[data-test="track-icon"]')).toHaveCount(0)
  await expect(book.locator('[data-test="track-icon-placeholder"]')).toHaveCount(2)
  await expect(book.locator('[data-test="track-icon-source"]')).toHaveText([
    'Icon: Generated (no preview)',
    'Icon: Generated (no preview)',
  ])
})

test('the icon rows fit a 375px phone and the pictures are 24px and pixelated', async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 740 })
  await serve(page)
  await page.goto('/transfers')

  const book = card(page, 'Mixed Sources Book')
  await book.getByRole('button', { name: /Show tracks/ }).click()
  const first = book.locator('[data-test="track-icon"]').first()
  const box = await first.boundingBox()
  expect([box?.width, box?.height]).toEqual([24, 24])
  await expect(first).toHaveCSS('image-rendering', 'pixelated')
  const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
  expect(fits).toBe(true)
  await expect(book.getByRole('button', { name: /Hide tracks/ })).toHaveJSProperty(
    'offsetHeight',
    44,
  )
})

test('the "No icon" box keeps a visible border in forced colours', async ({ page }) => {
  await page.emulateMedia({ forcedColors: 'active' })
  await serve(page)
  await page.goto('/transfers')

  const book = card(page, 'No Icon Book')
  await book.getByRole('button', { name: /Show tracks/ }).click()
  const placeholder = book.locator('[data-test="track-icon-placeholder"]').first()
  await expect(placeholder).toHaveCSS('border-top-style', 'dashed')
  const color = await placeholder.evaluate((el) => getComputedStyle(el).borderTopColor)
  expect(color).not.toBe('rgba(0, 0, 0, 0)')
})

test('the book page says when the last transfer gave every track one icon', async ({ page }) => {
  await mockBackend(page, { signedIn: true, withBooks: true })
  await page.route(
    (url) => url.pathname === '/api/libraries/items/b1',
    (route) =>
      route.fulfill({
        json: bookDetailResponse({
          existingTransfer: {
            id: 't1',
            status: 'Completed',
            yotoCardId: 'hLH5V2xQ9',
            completedAt: '2026-12-01T10:30:00Z',
            icons: { tracksWithIcon: 2, distinctIcons: 1 },
          },
        }),
      }),
  )
  await page.goto('/book/b1')

  await expect(page.locator('[data-test="shared-icon"]')).toHaveText('2 tracks share one icon.')
})
