import { expect, test, type Page } from '@playwright/test'
import { fakeHub } from './fakeHub'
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
    currentStep: null,
    lastProgressAt: null,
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

// #233/#244: a track Yoto would not transcode offers Split and retry and Skip beside Retry.
test.describe('a transfer that failed on one track', () => {
  const FAILED_TRACK = {
    trackId: 't2-t1',
    trackNumber: 2,
    title: 'Chapter Two',
    duration: 3300,
    sizeBytes: 1_690_000_000,
    actions: ['Skip', 'Split'],
  }

  async function serveFailedTrack(page: Page) {
    await fakeHub(page)
    const posted: unknown[] = []
    await page.route(
      (url) => url.pathname === '/api/transfers',
      (route) =>
        route.fulfill({
          json: {
            results: [
              transfer('t2', 'The Failed Book', 'Failed', {
                errorMessage: "Yoto did not transcode track 2 'Chapter Two' (55 min, 1.69 GB).",
                failedTrack: FAILED_TRACK,
              }),
            ],
            total: 1,
          },
        }),
    )
    await page.route(
      (url) => url.pathname === '/api/transfers/failed-track/t2',
      (route) => {
        posted.push(route.request().postDataJSON())
        return route.fulfill({ status: 202, json: {} })
      },
    )
    return posted
  }

  test('offers Split and retry and Skip, 44px tall, with what splitting does', async ({ page }) => {
    await serveFailedTrack(page)
    await page.goto('/transfers')

    const split = page.getByRole('button', { name: 'Split and retry: track 2 of The Failed Book' })
    const skip = page.getByRole('button', { name: 'Skip this track: track 2 of The Failed Book' })
    for (const action of [split, skip]) {
      const box = await action.boundingBox()
      expect(box?.height).toBeGreaterThanOrEqual(44)
    }
    await expect(split).toHaveAccessibleDescription(/cuts this track into shorter pieces/)
  })

  test('Split and retry sends the choice and shows the transfer queued again', async ({ page }) => {
    const posted = await serveFailedTrack(page)
    await page.goto('/transfers')

    await page.locator('[data-test="failed-track-split"]').click()

    await expect.poll(() => posted).toEqual([{ action: 'Split' }])
    await expect(page.locator('[data-test="failed-track-split"]')).toHaveCount(0)
    await expect(page.locator('[data-test="failed-track-help"]')).toHaveCount(0)
    await expect(page.locator('[data-test="transfer-error"]')).toHaveCount(0)
  })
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

// #186: a running transfer showed only a bar, so a quiet phase looked stuck.
test.describe('current step and last progress', () => {
  const NOW = new Date('2026-12-12T15:00:00Z')
  const minutesAgo = (m: number) => new Date(NOW.getTime() - m * 60_000).toISOString()

  async function serve(page: Page, transfers: unknown[], sets: unknown[] = []) {
    await page.route(
      (url) => url.pathname === '/api/transfers',
      (route) => route.fulfill({ json: { results: transfers, total: transfers.length } }),
    )
    await page.route(
      (url) => url.pathname === '/api/cardsets/sends',
      (route) => route.fulfill({ json: { sets, olderCount: 0 } }),
    )
  }

  function sendingSet(cardStatuses: string[], first: Record<string, unknown> = {}) {
    return {
      id: 'set-1',
      name: 'The Sample Series',
      absSeriesId: 's1',
      absLibraryId: 'lib-1',
      status: 'Sending',
      cardCount: cardStatuses.length,
      sentCount: 0,
      lastActivityAt: minutesAgo(11),
      cards: cardStatuses.map((status, i) => ({
        playlistId: `p${i}`,
        index: i,
        title: `Card ${i + 1}`,
        status,
        yotoCardId: null,
        errorMessage: null,
        transferredAt: null,
        bookTitles: [`Book ${i + 1}`],
        currentStep: null,
        lastProgressAt: null,
        ...(i === 0 ? first : {}),
      })),
    }
  }

  /** WCAG contrast of an element's text against the white card, read from the rendered colours. */
  async function contrastOf(page: Page, selector: string): Promise<number> {
    return page
      .locator(selector)
      .first()
      .evaluate((el) => {
        const canvas = document.createElement('canvas')
        canvas.width = canvas.height = 1
        const ctx = canvas.getContext('2d', { willReadFrequently: true })!
        const rgb = (color: string) => {
          ctx.clearRect(0, 0, 1, 1)
          ctx.fillStyle = color
          ctx.fillRect(0, 0, 1, 1)
          return [...ctx.getImageData(0, 0, 1, 1).data.slice(0, 3)]
        }
        const luminance = (c: number[]) => {
          const [r, g, b] = c.map((v) => {
            const s = v / 255
            return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4
          })
          return 0.2126 * r + 0.7152 * g + 0.0722 * b
        }
        const text = luminance(rgb(getComputedStyle(el).color))
        const white = 1
        return (white + 0.05) / (text + 0.05)
      })
  }

  test.beforeEach(async ({ page }) => {
    await page.clock.setFixedTime(NOW)
  })

  test('a page opened during a quiet phase shows the stored step and when it last moved', async ({
    page,
  }) => {
    await fakeHub(page)
    await serve(page, [
      transfer('t1', 'The Single-File Book', 'DownloadingAudio', {
        currentStep: 'Cutting chapter 12 of 39',
        lastProgressAt: minutesAgo(4),
      }),
    ])
    await page.goto('/transfers')

    const card = page.locator('[data-test="transfer"]')
    await expect(card.locator('[data-test="transfer-step"]')).toHaveText('Cutting chapter 12 of 39')
    await expect(card.locator('[data-test="last-progress"]')).toHaveText('Last progress 4m ago')
    await expect(page.locator('[data-test="live-updates-paused"]')).toHaveCount(0)
  })

  test('a live message replaces the stored step, and the track bar follows Yoto', async ({
    page,
  }) => {
    const hub = await fakeHub(page)
    await serve(page, [
      transfer('t1', 'The Long Upload', 'UploadingToYoto', {
        currentStep: 'Transcoding track 1/1 on Yoto…',
        lastProgressAt: minutesAgo(2),
      }),
    ])
    await page.goto('/transfers')
    await hub.joined('t1')

    hub.push('TransferProgress', {
      transferId: 't1',
      status: 'UploadingToYoto',
      progressPercent: 45,
      currentStep: 'Transcoding track 1/1 on Yoto… 45%',
      errorMessage: null,
      trackId: 't1-t1',
      trackPhase: 'Transcoding',
      trackPercent: 45,
    })

    await expect(page.locator('[data-test="transfer-step"]')).toHaveText(
      'Transcoding track 1/1 on Yoto… 45%',
    )
    await expect(page.locator('[data-test="last-progress"]')).toHaveText('Last progress just now')
    await expect(
      page.getByRole('progressbar', { name: 'Track 1 of 1, Chapter One' }),
    ).toHaveAttribute('aria-valuenow', '45')
  })

  test('ten quiet minutes show the amber warning, with readable contrast', async ({ page }) => {
    await fakeHub(page)
    await serve(page, [
      transfer('t1', 'The Quiet Book', 'UploadingToYoto', {
        currentStep: 'Transcoding track 1/1 on Yoto… 40%',
        lastProgressAt: minutesAgo(12),
      }),
    ])
    await page.goto('/transfers')

    await expect(page.locator('[data-test="no-progress"]')).toHaveText('No progress for 12 minutes')
    expect(await contrastOf(page, '[data-test="no-progress"]')).toBeGreaterThanOrEqual(4.5)
    expect(await contrastOf(page, '[data-test="transfer-step"]')).toBeGreaterThanOrEqual(4.5)
    const cancel = await page.getByRole('button', { name: 'Cancel The Quiet Book' }).boundingBox()
    expect(cancel?.height).toBeGreaterThanOrEqual(44)
  })

  test('a queued card set says waiting to start, then the card it is sending', async ({ page }) => {
    const hub = await fakeHub(page)
    await serve(page, [], [sendingSet(['Queued', 'Queued'])])
    await page.goto('/transfers')

    const set = page.locator('[data-test="card-set"]')
    await expect(set.locator('[data-test="card-set-status"]')).toHaveText('Waiting to start')
    await hub.joined('set-1')

    hub.push('CardSetProgress', {
      cardSetId: 'set-1',
      playlistId: 'p0',
      cardIndex: 0,
      status: 'Transferring',
      errorMessage: null,
      currentStep: 'Book 1 of 1: uploading track 2 of 9',
    })

    await expect(set.locator('[data-test="card-set-status"]')).toHaveText('Sending')
    await expect(set.locator('[data-test="card-set-step"]')).toHaveText(
      'Sending card 1 of 2 · Book 1 of 1: uploading track 2 of 9',
    )
    expect(await contrastOf(page, '[data-test="card-set-status"]')).toBeGreaterThanOrEqual(4.5)
  })

  test.describe('on a 375px phone', () => {
    test.use({ viewport: { width: 375, height: 740 } })

    test('the step, the warning and a sending set fit without scrolling sideways', async ({
      page,
    }) => {
      await fakeHub(page)
      await serve(
        page,
        [
          transfer('t1', 'The Quiet Book', 'UploadingToYoto', {
            currentStep: 'Transcoding track 12/39 on Yoto… 40%',
            lastProgressAt: minutesAgo(12),
          }),
        ],
        [
          sendingSet(['Transferring', 'Queued'], {
            currentStep: 'Book 2 of 3: transcoding track 4 of 9, part 2 of 3 on Yoto… 40%',
            lastProgressAt: minutesAgo(1),
          }),
        ],
      )
      await page.goto('/transfers')

      await expect(page.locator('[data-test="no-progress"]').first()).toBeVisible()
      await expect(page.locator('[data-test="card-set-step"]')).toBeVisible()
      const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
      expect(fits).toBe(true)
    })
  })
})

// #203: second pass. Card set chevron, 44px links and actions, and pagination on a phone.
test.describe('card sets, actions and pagination on a 375px phone', () => {
  test.use({ viewport: { width: 375, height: 740 } })

  const SET = {
    id: 'set-1',
    name: 'The Sample Series',
    absSeriesId: 's1',
    absLibraryId: 'lib-1',
    status: 'Complete',
    cardCount: 1,
    sentCount: 1,
    lastActivityAt: '2026-12-01T10:00:00Z',
    cards: [
      {
        playlistId: 'p0',
        index: 0,
        title: 'Card 1',
        status: 'Transferred',
        yotoCardId: 'yc0',
        errorMessage: null,
        transferredAt: null,
        bookTitles: ['Book 1'],
        currentStep: null,
        lastProgressAt: null,
      },
    ],
  }

  async function serveMany(page: Page) {
    await page.route(
      (url) => url.pathname === '/api/transfers',
      (route) => route.fulfill({ json: { results: TRANSFERS, total: 45 } }),
    )
    await page.route(
      (url) => url.pathname === '/api/cardsets/sends',
      (route) => route.fulfill({ json: { sets: [SET], olderCount: 2 } }),
    )
  }

  test('a card set opens from its row, with a chevron that turns', async ({ page }) => {
    await serveMany(page)
    await page.goto('/transfers')

    // The heading wraps the disclosure button, so heading navigation reaches the set.
    const heading = page.getByRole('heading', { level: 3, name: /The Sample Series/ })
    const toggle = heading.getByRole('button', { name: /The Sample Series/ })
    await expect(toggle).toHaveAttribute('data-test', 'card-set-toggle')
    const chevron = toggle.locator('[data-test="card-set-chevron"]')
    await expect(toggle).toHaveAttribute('aria-expanded', 'false')
    await expect(chevron).toBeVisible()
    await expect(chevron).not.toHaveClass(/rotate-90/)

    await toggle.click()

    await expect(toggle).toHaveAttribute('aria-expanded', 'true')
    await expect(chevron).toHaveClass(/rotate-90/)
    const cardsId = await toggle.getAttribute('aria-controls')
    await expect(page.locator(`#${cardsId}`)).toContainText('Card 1')
  })

  test('View series, the older-sets toggle and every action are 44px tall', async ({ page }) => {
    await serveMany(page)
    await page.goto('/transfers')
    await expect(page.getByText('The Finished Book')).toBeVisible()

    const targets = [
      page.getByRole('link', { name: 'View series' }),
      page.locator('[data-test="older-card-sets"]'),
      page.getByRole('button', { name: 'Clear completed' }),
      page.getByRole('button', { name: 'Cancel The Active Book' }),
      page.getByRole('button', { name: 'Retry The Failed Book' }),
      page.getByRole('button', { name: 'Delete The Failed Book' }),
      page.getByRole('button', { name: 'Clear The Finished Book' }),
    ]
    for (const target of targets) {
      const box = await target.boundingBox()
      expect(box?.height).toBeGreaterThanOrEqual(44)
    }
  })

  // #215: third pass.
  test('single books have their own heading below the card sets', async ({ page }) => {
    await serveMany(page)
    await page.goto('/transfers')

    const headings = page.getByRole('heading', { level: 2 })
    await expect(headings).toHaveText(['Series card sets', 'Single books'])
    // The first book heading follows "Single books", so it does not read as part of a card set.
    const order = await page.evaluate(() =>
      [...document.querySelectorAll('h2, h3')].map((h) => h.textContent?.trim()),
    )
    expect(order.indexOf('Single books')).toBeLessThan(order.indexOf('The Active Book'))
  })

  test('View in library and the series link are 44px tall and show a focus outline', async ({
    page,
  }) => {
    await serveMany(page)
    await page.goto('/transfers')

    const targets = [
      page.getByRole('link', { name: 'View in library: The Finished Book' }),
      page.getByRole('link', { name: 'The Sample Series #1' }),
    ]
    for (const target of targets) {
      const box = await target.boundingBox()
      expect(box?.height).toBeGreaterThanOrEqual(44)
      await target.focus()
      await page.keyboard.press('Shift+Tab')
      await page.keyboard.press('Tab')
      await expect(target).toBeFocused()
      await expect(target).toHaveCSS('outline-style', 'solid')
    }
  })

  test('the tracks chevron points right and turns down, as the card set one does', async ({
    page,
  }) => {
    await serveMany(page)
    await page.goto('/transfers')

    const toggle = page.locator('[data-test="tracks-toggle"]').first()
    const chevron = toggle.locator('[data-test="tracks-chevron"]')
    await expect(chevron).not.toHaveClass(/rotate-90/)
    await toggle.click()
    await expect(chevron).toHaveClass(/rotate-90/)
    await expect(page.getByText('1 track', { exact: true }).first()).toBeVisible()
  })

  test('pagination fits the phone, and Next shows and focuses the top of the list', async ({
    page,
  }) => {
    await serveMany(page)
    await page.goto('/transfers')

    const pager = page.locator('[data-test="pagination"]')
    await expect(pager).toContainText('Page 1 of 3')
    const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
    expect(fits).toBe(true)

    await pager.getByRole('button', { name: 'Next' }).click()

    await expect(pager).toContainText('Page 2 of 3')
    const list = page.locator('[data-test="transfer-results"]')
    await expect(list).toBeFocused()
    await expect(list).toBeInViewport()
  })
})
