import { expect, test, type Page } from '@playwright/test'
import { fakeHub } from './fakeHub'
import { mockBackend, SAMPLE_BOOKS } from './helpers'

// Routes added after mockBackend take precedence over its catch-all.
async function withLibraries(page: Page, names: string[]) {
  await page.route('**/api/libraries', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify(
        names.map((name, i) => ({ id: `lib-${i + 1}`, name, mediaType: 'book' })),
      ),
    }),
  )
}

async function withYotoConnected(page: Page) {
  await page.route('**/api/auth/status', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        id: 'conn-1',
        username: 'alice',
        absConnected: true,
        audiobookshelfUrl: 'http://abs.local',
        yotoConnected: true,
        yotoTokenExpiresAt: null,
        defaultLibraryId: 'lib-1',
        defaultMinAge: 5,
        defaultMaxAge: 10,
        isAdmin: false,
      }),
    }),
  )
}

test.beforeEach(async ({ page }) => {
  await mockBackend(page, { signedIn: true, withBooks: true })
  await page.addInitScript(() => {
    localStorage.removeItem('ays:library:viewMode')
    localStorage.removeItem('ays:library:bookLayout')
  })
})

test('the Library hides the library picker when there is only one library', async ({ page }) => {
  await page.goto('/library')
  await expect(page.getByTestId('book-card-b1')).toBeVisible()

  await expect(page.getByRole('combobox', { name: 'Library' })).toHaveCount(0)
  await expect(page.getByRole('group', { name: 'Show' })).toBeVisible()
})

test('the Library shows the library picker when there are two libraries', async ({ page }) => {
  await withLibraries(page, ['My Books', 'Kids'])
  await page.goto('/library')

  const picker = page.getByRole('combobox', { name: 'Library' })
  await expect(picker).toBeVisible()
  await expect(picker.locator('option')).toHaveText(['My Books', 'Kids'])
})

test('a book card says "2 chapters" and has an h2 title', async ({ page }) => {
  await page.goto('/library')

  const card = page.getByTestId('book-card-b1')
  await expect(card).toContainText('2 chapters')
  await expect(card.getByRole('heading', { level: 2 })).toHaveText(
    SAMPLE_BOOKS[0]!.media.metadata.title,
  )
  await expect(page.locator('h3')).toHaveCount(0)
})

test.describe('Book detail during a transfer', () => {
  test.use({ viewport: { width: 375, height: 812 } })

  test('pressing Transfer shows the progress card without scrolling', async ({ page }) => {
    await withYotoConnected(page)
    const hub = await fakeHub(page)
    await page.route('**/api/transfers/book', (route) =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ transferId: 't1' }),
      }),
    )
    await page.goto('/book/b1')

    await page.getByRole('button', { name: 'Transfer to Yoto card' }).click()
    await page.getByRole('dialog').getByRole('button', { name: 'Start Transfer' }).click()
    await hub.joined('t1')
    hub.push('TransferProgress', {
      transferId: 't1',
      status: 'Downloading',
      progressPercent: 30,
      currentStep: 'Downloading track 1 of 2',
      errorMessage: null,
    })

    await expect(
      page.getByRole('heading', { name: 'Transfer progress', level: 2 }),
    ).toBeInViewport()
    await expect(page.getByRole('progressbar', { name: 'Transfer progress' })).toBeInViewport()
  })
})

test('Series detail shows one Yoto hint, tied to "One card per book", linking to Settings', async ({
  page,
}) => {
  await page.goto('/series/s1?libraryId=lib-1')

  const button = page.getByRole('button', { name: 'One card per book' })
  await expect(button).toBeDisabled()
  await expect(button).toHaveAccessibleDescription(
    'Connect Yoto in Settings to make cards or send books.',
  )
  await expect(page.getByText(/Connect Yoto/)).toHaveCount(1)
  await page.getByRole('link', { name: 'Connect Yoto in Settings' }).click()
  await expect(page).toHaveURL(/\/settings$/)
})
