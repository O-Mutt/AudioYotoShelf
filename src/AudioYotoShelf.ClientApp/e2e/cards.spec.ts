import { expect, test, type Page, type Route } from '@playwright/test'
import { fakeHub } from './fakeHub'
import { mockBackend } from './helpers'

const json = (route: Route, status: number, body: unknown) =>
  route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

/** The signed-in status from mockBackend, with Yoto connected or not. */
async function mockYoto(page: Page, connected: boolean) {
  await page.route(
    (url) => url.pathname === '/api/auth/status',
    (route) =>
      json(route, 200, {
        id: 'conn-1',
        username: 'alice',
        absConnected: true,
        audiobookshelfUrl: 'http://abs.local',
        yotoConnected: connected,
        yotoTokenExpiresAt: null,
        defaultLibraryId: 'lib-1',
        defaultMinAge: 5,
        defaultMaxAge: 10,
        isAdmin: false,
      }),
  )
}

const CARDS = [
  {
    cardId: 'card-aaaa1111',
    title: 'Bluey and the Very Long Title That Has To Truncate On A Phone',
    metadata: {
      author: 'Joe Brumm and Several Other Authors',
      category: 'stories',
      description: null,
      genre: null,
      languages: null,
      minAge: 3,
      maxAge: 8,
      readBy: null,
      cover: null,
    },
    chapterCount: 12,
    trackCount: 24,
    fromAudioYotoShelf: true,
    sourceBookTitle: null,
    sourceBookAuthor: null,
  },
  {
    cardId: 'card-bbbb2222',
    title: 'The Gruffalo',
    metadata: null,
    chapterCount: 1,
    trackCount: 1,
    fromAudioYotoShelf: false,
    sourceBookTitle: null,
    sourceBookAuthor: null,
  },
]

// A 1x1 PNG: enough for the browser to lay out the chapter icon.
const ICON =
  'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=='

function cardDetail(cardId: string) {
  return {
    cardId,
    metadata: null,
    content: {
      playbackType: 'linear',
      chapters: [
        {
          key: '01',
          title: 'Chapter One',
          display: { icon16x16: ICON },
          tracks: [
            {
              key: '01',
              title: 'Chapter One',
              trackUrl: 'yoto:#x',
              format: 'aac',
              duration: 754,
              fileSize: 1,
            },
          ],
        },
      ],
    },
  }
}

async function mockCards(page: Page, opts: { fail?: boolean } = {}) {
  await page.route(
    (url) => url.pathname.startsWith('/api/cards'),
    (route) => {
      const path = new URL(route.request().url()).pathname
      if (route.request().method() === 'DELETE') return route.fulfill({ status: 204 })
      if (path === '/api/cards')
        return opts.fail
          ? json(route, 500, { message: 'Server unavailable' })
          : json(route, 200, CARDS)
      return json(route, 200, cardDetail(path.split('/').pop()!))
    },
  )
}

function planCard(index: number, first: number, last: number, withinLimits: boolean) {
  return {
    index,
    firstBookIndex: first,
    lastBookIndex: last,
    firstChapterIndex: null,
    lastChapterIndex: null,
    partNumber: null,
    partCount: null,
    title: `The Sample Series · Books ${first + 1}–${last + 1}`,
    capacity: {
      tracks: 2,
      maxTracks: 100,
      durationSeconds: 7200,
      maxDurationSeconds: null,
      bytes: withinLimits ? 460_500_000 : 600_000_000,
      maxBytes: 524_288_000,
      withinLimits,
      exceedsTracks: false,
      exceedsDuration: false,
      exceedsBytes: !withinLimits,
      firstOverflowItemId: null,
      messages: [],
    },
    playlistId: null,
    status: 'Draft',
    locked: false,
    yotoCardId: null,
    errorMessage: null,
  }
}

const PLAN_BOOKS = [1, 2, 3].map((n) => ({
  absLibraryItemId: `b${n}`,
  title: `Book ${n}`,
  sequence: n,
  durationSeconds: 3600,
  estimatedBytes: 45_000_000,
  split: false,
  chapters: null,
}))

async function mockCardPlan(page: Page) {
  await page.route(
    (url) => url.pathname.startsWith('/api/cardsets'),
    (route) => {
      const path = new URL(route.request().url()).pathname
      if (path === '/api/cardsets/plan')
        return json(route, 200, {
          seriesName: 'The Sample Series',
          books: PLAN_BOOKS,
          excludedBooks: [],
          cards: [planCard(0, 0, 1, true), planCard(1, 2, 2, false)],
          withinLimits: false,
          unsplittableBookIds: [],
          messages: [],
        })
      if (path === '/api/cardsets') return json(route, 200, [])
      return json(route, 200, {})
    },
  )
}

test.describe('My Yoto Cards', () => {
  test.beforeEach(async ({ page }) => {
    await mockBackend(page, { signedIn: true })
    await mockYoto(page, true)
  })

  test('a keyboard user opens and closes a card with Enter and Space', async ({ page }) => {
    await mockCards(page)
    await page.goto('/cards')

    const toggle = page.getByRole('button', { name: /^The Gruffalo/ })
    await expect(toggle).toHaveAttribute('aria-expanded', 'false')
    await toggle.focus()
    expect(
      await page.evaluate(() => getComputedStyle(document.activeElement!).outlineStyle),
    ).not.toBe('none')

    await page.keyboard.press('Enter')
    await expect(toggle).toHaveAttribute('aria-expanded', 'true')
    const panel = page.locator(`#${await toggle.getAttribute('aria-controls')}`)
    await expect(panel).toContainText('Chapter One')
    const remove = panel.getByRole('button', { name: 'Delete card' })
    expect((await remove.boundingBox())?.height).toBeGreaterThanOrEqual(44)

    await page.keyboard.press('Space')
    await expect(toggle).toHaveAttribute('aria-expanded', 'false')
    await expect(panel).toHaveCount(0)
  })

  test('chapter icons show at 24px, pixelated', async ({ page }) => {
    await mockCards(page)
    await page.goto('/cards')

    await page.getByRole('button', { name: /^The Gruffalo/ }).click()
    const icon = page.locator('[data-test="chapter-icon"]')
    await expect(icon).toBeVisible()
    const box = await icon.boundingBox()
    expect(box?.width).toBe(24)
    expect(box?.height).toBe(24)
    expect(await icon.evaluate((el) => getComputedStyle(el).imageRendering)).toBe('pixelated')
  })

  test('after a delete, focus moves to the next card, not the page body', async ({ page }) => {
    await mockCards(page)
    await page.goto('/cards')

    await page.getByRole('button', { name: /^Bluey/ }).click()
    await page.getByRole('button', { name: 'Delete card' }).click()
    await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()

    await expect(page.locator('[data-test="card-row"]')).toHaveCount(1)
    await expect(page.getByRole('button', { name: /^The Gruffalo/ })).toBeFocused()
  })

  test('a refused Yoto sign-in reads as a sentence, and the address is cleared', async ({
    page,
  }) => {
    await mockCards(page)
    await page.goto('/cards?yotoError=access_denied&yotoErrorDetail=The%20user%20denied%20access')

    await expect(page.locator('[data-test="cards-yoto-error"]')).toHaveText(
      'You cancelled the Yoto sign-in, or Yoto refused it. Try again.',
    )
    await expect(page).toHaveURL(/\/cards$/)
  })

  test('a failed load shows an error with Try again, not the empty state', async ({ page }) => {
    await mockCards(page, { fail: true })
    await page.goto('/cards')

    await expect(page.locator('[data-test="load-error"]')).toContainText(
      'Could not load your Yoto cards',
    )
    const retry = page.getByRole('button', { name: 'Try again' })
    await expect(retry).toBeVisible()
    expect((await retry.boundingBox())?.height).toBeGreaterThanOrEqual(44)
    await expect(page.getByText('No MYO cards yet')).toHaveCount(0)
  })

  test.describe('on a 375px phone', () => {
    test.use({ viewport: { width: 375, height: 740 } })

    test('the card list wraps and fits without scrolling sideways', async ({ page }) => {
      await mockCards(page)
      await page.goto('/cards')

      await page.getByRole('button', { name: /^Bluey/ }).click()
      await expect(page.getByText('Chapter One').first()).toBeVisible()
      const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
      expect(fits).toBe(true)
    })
  })
})

test.describe('Card plan', () => {
  test.beforeEach(async ({ page }) => {
    await mockBackend(page, { signedIn: true, withBooks: true })
    await mockCardPlan(page)
  })

  test('a card over the limit says so, and Make explains the missing Yoto connection', async ({
    page,
  }) => {
    await mockYoto(page, false)
    await page.goto('/series/s1?libraryId=lib-1')

    await expect(page.getByTestId('card-1-capacity')).toContainText('Over the card limit')
    await expect(page.getByTestId('card-0-capacity')).not.toContainText('Over the card limit')
    await expect(page.getByTestId('connect-yoto-hint')).toContainText(
      'Connect Yoto in Settings to make cards or send books.',
    )
    await expect(
      page.getByRole('button', {
        name: 'Move the break between card 1 and card 2 one book earlier',
      }),
    ).toBeVisible()
  })

  test.describe('on a 375px phone', () => {
    test.use({ viewport: { width: 375, height: 740 } })

    test('every button in the plan is at least 44px tall', async ({ page }) => {
      await mockYoto(page, true)
      await page.goto('/series/s1?libraryId=lib-1')

      const plan = page.getByTestId('card-plan')
      await expect(plan.getByTestId('card-1')).toBeVisible()
      const heights = await plan
        .getByRole('button')
        .evaluateAll((buttons) => buttons.map((b) => b.getBoundingClientRect().height))
      expect(heights.length).toBeGreaterThan(0)
      for (const height of heights) expect(height).toBeGreaterThanOrEqual(44)
      const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
      expect(fits).toBe(true)
    })

    test('the books toggle and each book row are 44px, and a label toggles its book', async ({
      page,
    }) => {
      await mockYoto(page, true)
      await page.goto('/series/s1?libraryId=lib-1')

      const plan = page.getByTestId('card-plan')
      const toggle = plan.getByTestId('plan-books-toggle')
      expect((await toggle.boundingBox())?.height).toBeGreaterThanOrEqual(44)
      await toggle.click()

      const row = plan.getByTestId('plan-book-b1')
      await expect(row).toBeVisible()
      expect((await row.boundingBox())?.height).toBeGreaterThanOrEqual(44)
      const checkbox = row.getByRole('checkbox')
      await expect(checkbox).toBeChecked()
      // Tap the far end of the label, well away from the checkbox itself.
      const label = row.locator('label')
      await label.scrollIntoViewIfNeeded()
      const box = (await label.boundingBox())!
      await page.mouse.click(box.x + box.width - 4, box.y + box.height / 2)
      await expect(checkbox).not.toBeChecked()
    })
  })
})

test.describe('Saved card plan', () => {
  test.beforeEach(async ({ page }) => {
    await mockBackend(page, { signedIn: true, withBooks: true })
    await mockYoto(page, true)
    await fakeHub(page)
    await page.route(
      (url) => url.pathname.startsWith('/api/cardsets'),
      (route) => {
        const path = new URL(route.request().url()).pathname
        if (path === '/api/cardsets') return json(route, 200, [{ id: 'set-1' }])
        if (path === '/api/cardsets/set-1')
          return json(route, 200, {
            id: 'set-1',
            name: 'The Sample Series',
            absSeriesId: 's1',
            absLibraryId: 'lib-1',
            packingMode: 'Balance',
            excludedItemIds: [],
            status: 'Draft',
            books: PLAN_BOOKS,
            cards: [planCard(0, 0, 1, true), planCard(1, 2, 2, true)].map((c) => ({
              ...c,
              playlistId: `p${c.index}`,
            })),
            withinLimits: true,
            messages: [],
            newBooks: null,
          })
        return json(route, 200, [])
      },
    )
  })

  for (const width of [1280, 375]) {
    test(`at ${width}px a focused card title gets a 2px yoto-blue underline and the tile keeps its height`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 800 })
      await page.goto('/series/s1?libraryId=lib-1')

      const title = page.getByRole('textbox', { name: 'Card 1 title' })
      await expect(title).toBeVisible()
      const tile = page.getByTestId('card-0')
      const before = (await tile.boundingBox())!.height

      await title.focus()
      const underline = await title.evaluate((el) => {
        const s = getComputedStyle(el.parentElement!)
        return { width: s.borderBottomWidth, colour: s.borderBottomColor }
      })
      expect(underline).toEqual({ width: '2px', colour: 'rgb(47, 116, 192)' })
      expect((await tile.boundingBox())!.height).toBe(before)
    })
  }

  test('a focused card title keeps an outline with forced colors on', async ({ page }) => {
    await page.emulateMedia({ forcedColors: 'active' })
    await page.goto('/series/s1?libraryId=lib-1')

    const title = page.getByRole('textbox', { name: 'Card 1 title' })
    await title.focus()
    const outline = await title.evaluate((el) => {
      const s = getComputedStyle(el)
      return { style: s.outlineStyle, width: s.outlineWidth }
    })
    expect(outline).toEqual({ style: 'solid', width: '2px' })
  })
})
