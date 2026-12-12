import { expect, test, type Page } from '@playwright/test'
import { mockBackend } from './helpers'

function transfer(id: string, title: string, status: string, extra: Record<string, unknown> = {}) {
  return {
    id,
    absLibraryItemId: `item-${id}`,
    bookTitle: title,
    bookAuthor: 'A. Author',
    seriesName: 'The Sample Series',
    seriesSequence: 1,
    status,
    progressPercent: status === 'Completed' ? 100 : 40,
    errorMessage: status === 'Failed' ? 'Yoto refused the upload' : null,
    ageRange: { effectiveMin: 5, effectiveMax: 10 },
    yotoCardId: status === 'Completed' ? 'hLH5V2xQ9' : null,
    createdAt: '2026-12-01T10:00:00Z',
    completedAt: null,
    tracks: [
      {
        id: `${id}-t1`,
        chapterTitle: 'Chapter One',
        chapterIndex: 0,
        duration: 600,
        isUploaded: status === 'Completed',
        iconUrl: null,
      },
    ],
    ...extra,
  }
}

const TRANSFERS = [
  transfer('t1', 'The Active Book', 'UploadingToYoto'),
  transfer('t2', 'The Failed Book', 'Failed'),
  transfer('t3', 'The Finished Book', 'Completed', { absSeriesId: 's1', absLibraryId: 'lib-1' }),
]

/** Serves the three sample transfers, or none for a status filter that matches nothing. */
async function mockTransfers(page: Page, opts: { fail?: boolean } = {}) {
  await page.route(
    (url) => url.pathname === '/api/transfers',
    async (route) => {
      if (opts.fail)
        return route.fulfill({
          status: 500,
          contentType: 'application/json',
          body: JSON.stringify({ message: 'Server unavailable' }),
        })
      const status = new URL(route.request().url()).searchParams.get('status')
      const results = status ? TRANSFERS.filter((t) => t.status === status) : TRANSFERS
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ results, total: results.length }),
      })
    },
  )
}

test.beforeEach(async ({ page }) => {
  await mockBackend(page, { signedIn: true })
})

test('each action is 44px tall and names its book', async ({ page }) => {
  await mockTransfers(page)
  await page.goto('/transfers')

  const actions = [
    page.getByRole('button', { name: 'Cancel The Active Book' }),
    page.getByRole('button', { name: 'Retry The Failed Book' }),
    page.getByRole('button', { name: 'Delete The Failed Book' }),
    page.getByRole('button', { name: 'Clear The Finished Book' }),
  ]
  for (const action of actions) {
    const box = await action.boundingBox()
    expect(box?.height).toBeGreaterThanOrEqual(44)
  }

  const bar = page.getByRole('progressbar', { name: 'Sending The Active Book to Yoto' })
  await expect(bar).toHaveAttribute('aria-valuenow', '40')
})

test('a transfer with its series ids links the series name to Series detail', async ({ page }) => {
  await mockTransfers(page)
  await page.goto('/transfers')

  // Only the finished transfer stores the ids; the two older ones keep the plain name.
  const series = page.getByRole('link', { name: 'The Sample Series #1' })
  await expect(series).toHaveCount(1)
  await expect(page.getByText('The Sample Series #1')).toHaveCount(3)

  await series.click()
  await expect(page).toHaveURL(/\/series\/s1\?libraryId=lib-1$/)
})

test('a status filter that matches nothing says so and resets', async ({ page }) => {
  await mockTransfers(page)
  await page.goto('/transfers')

  await page.getByLabel('Status').selectOption('GeneratingIcons')
  await expect(page.getByText('No transfers are generating icons.')).toBeVisible()

  await page.getByRole('button', { name: 'Show all statuses' }).click()
  await expect(page.getByLabel('Status')).toHaveValue('')
  await expect(page.getByText('The Active Book')).toBeVisible()
})

test('a failed load shows an inline error with Try again', async ({ page }) => {
  await mockTransfers(page, { fail: true })
  await page.goto('/transfers')

  // The API client's own toast is an alert too, so pick the page's.
  await expect(page.locator('[data-test="load-error"]')).toContainText('Could not load transfers')
  await expect(page.getByRole('button', { name: 'Try again' })).toBeVisible()
  await expect(page.getByText('Something went wrong')).toHaveCount(0)
})

test('the empty page links to the Library', async ({ page }) => {
  await page.goto('/transfers')

  await page.getByRole('link', { name: 'Browse your library' }).click()
  await expect(page).toHaveURL(/\/library/)
})

test('nothing pulses with reduced motion on', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await mockTransfers(page)
  await page.goto('/transfers')

  await expect(page.getByText('The Active Book')).toBeVisible()
  const animated = await page.evaluate(
    () =>
      [...document.querySelectorAll('*')].filter(
        (el) => getComputedStyle(el).animationName !== 'none',
      ).length,
  )
  expect(animated).toBe(0)
})

test.describe('on a 375px phone', () => {
  test.use({ viewport: { width: 375, height: 740 } })

  test('the page fits without scrolling sideways', async ({ page }) => {
    await mockTransfers(page)
    await page.goto('/transfers')

    await expect(page.getByText('The Finished Book')).toBeVisible()
    const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
    expect(fits).toBe(true)
  })
})

test('with the hub unreachable, says live updates paused and reloads every 15 seconds', async ({
  page,
}) => {
  await page.clock.install()
  await page.route('**/hubs/**', (route) => route.fulfill({ status: 503, body: '' }))
  let loads = 0
  page.on('request', (req) => {
    if (new URL(req.url()).pathname === '/api/transfers') loads++
  })
  await mockTransfers(page)
  await page.goto('/transfers')

  await expect(page.getByRole('status').filter({ hasText: 'Live updates paused' })).toHaveText(
    'Live updates paused. Reconnecting…',
  )
  await expect(page.getByText('The Active Book')).toBeVisible()
  const before = loads

  await page.clock.runFor(15_000)
  await expect.poll(() => loads).toBe(before + 1)
  await page.clock.runFor(15_000)
  await expect.poll(() => loads).toBe(before + 2)
})
