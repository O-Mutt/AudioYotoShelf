import { expect, test, type Page, type Route } from '@playwright/test'
import { mockBackend } from './helpers'

const json = (route: Route, status: number, body: unknown) =>
  route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

function status(yotoConnected: boolean, yotoNeedsReconnect = false) {
  return {
    id: 'conn-1',
    username: 'alice',
    absConnected: true,
    audiobookshelfUrl: 'https://abs.example.com',
    yotoConnected,
    yotoNeedsReconnect,
    yotoTokenExpiresAt: null,
    defaultLibraryId: 'lib-1',
    defaultMinAge: 5,
    defaultMaxAge: 10,
    isAdmin: false,
  }
}

/**
 * Yoto starts connected. Disconnect flips it; the Yoto sign-in is stood in for by a page of the app
 * itself, as the server's callback would send the browser back with ?yoto=connected.
 */
async function mockYotoConnection(
  page: Page,
  opts: { cardsExpired?: boolean; needsReconnect?: boolean } = {},
) {
  let yotoConnected = true
  let needsReconnect = opts.needsReconnect ?? false
  let signedIn = true
  const returnPages: (string | null)[] = []

  await page.route(
    (url) =>
      url.pathname.startsWith('/api/auth/yoto/') ||
      url.pathname === '/api/auth/status' ||
      url.pathname === '/api/auth/logout',
    (route) => {
      const url = new URL(route.request().url())
      if (url.pathname === '/api/auth/logout') {
        signedIn = false
        return json(route, 200, { loggedOut: true })
      }
      if (url.pathname === '/api/auth/status')
        return signedIn
          ? json(route, 200, status(yotoConnected, needsReconnect))
          : json(route, 401, { message: 'no session' })
      if (url.pathname === '/api/auth/yoto/disconnect') {
        yotoConnected = false
        return json(route, 200, status(false))
      }
      // /api/auth/yoto/authorize
      const returnTo = url.searchParams.get('returnTo')
      returnPages.push(returnTo)
      yotoConnected = true
      needsReconnect = false
      return json(route, 200, { authUrl: `/${returnTo ?? 'setup'}?yoto=connected` })
    },
  )
  await page.route(
    (url) => url.pathname === '/api/cards',
    (route) =>
      !yotoConnected
        ? json(route, 403, { code: 'yoto_not_connected', message: 'Yoto is not connected.' })
        : opts.cardsExpired
          ? json(route, 403, { code: 'yoto_session_expired', message: 'Session expired.' })
          : json(route, 200, []),
  )
  return returnPages
}

test('Settings disconnects Yoto after a confirm, and Cards then says Yoto is not connected', async ({
  page,
}) => {
  await mockBackend(page, { signedIn: true })
  await mockYotoConnection(page)
  await page.goto('/settings')

  await page.getByRole('button', { name: 'Disconnect' }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toContainText('Cards already on Yoto stay there')
  await dialog.getByRole('button', { name: 'Disconnect' }).click()

  const connect = page.getByRole('button', { name: 'Connect Yoto' })
  await expect(connect).toBeFocused()
  await expect(page.locator('[data-test="yoto-badge"]')).toHaveText('Not connected')
  await expect(page.locator('[data-test="abs-badge"]')).toHaveText('Connected')

  // The nav drops My Cards without Yoto; the page itself still says why.
  await expect(page.getByRole('link', { name: 'My Cards' })).toHaveCount(0)
  await page.goto('/cards')
  await expect(page.getByRole('heading', { name: 'Yoto not connected' })).toBeVisible()

  await page.getByRole('link', { name: 'Library' }).first().click()
  await expect(page).toHaveURL(/\/library/)
})

test('Settings reconnects Yoto in one step and comes back to Settings', async ({ page }) => {
  await mockBackend(page, { signedIn: true })
  const returnPages = await mockYotoConnection(page)
  await page.goto('/settings')

  const reconnect = page.getByRole('button', { name: 'Reconnect' })
  expect((await reconnect.boundingBox())!.height).toBeGreaterThanOrEqual(44)
  const returned = page.waitForURL(/\/settings\?yoto=connected/)
  await reconnect.click()
  await returned

  await expect(page.getByText('Yoto connected', { exact: true })).toBeVisible()
  await expect(page).toHaveURL(/\/settings$/)
  expect(returnPages).toEqual(['settings'])
})

test('Settings and the nav ask to reconnect when Yoto refused the refresh token, and Reconnect clears it', async ({
  page,
}) => {
  await mockBackend(page, { signedIn: true })
  await mockYotoConnection(page, { needsReconnect: true })
  await page.goto('/settings')

  await expect(page.locator('[data-test="yoto-badge"]')).toHaveText('Reconnect needed')
  await expect(page.getByRole('navigation')).toContainText('Reconnect Yoto')
  // Still connected: My Cards stays, so its page can offer the reconnect too.
  await expect(page.getByRole('link', { name: 'My Cards' }).first()).toBeVisible()

  const returned = page.waitForURL(/\/settings\?yoto=connected/)
  await page.getByRole('button', { name: 'Reconnect' }).click()
  await returned

  await expect(page.locator('[data-test="yoto-badge"]')).toHaveText('Connected')
  await expect(page.getByRole('navigation')).not.toContainText('Reconnect Yoto')
})

test('Cards reconnects an expired Yoto session in one step and comes back to Cards', async ({
  page,
}) => {
  await mockBackend(page, { signedIn: true })
  const returnPages = await mockYotoConnection(page, { cardsExpired: true })
  await page.goto('/cards')

  await expect(page.getByRole('heading', { name: 'Yoto session expired' })).toBeVisible()
  // The app session is still alive: an expired Yoto session must not log the person out.
  await expect(page).toHaveURL(/\/cards$/)

  const returned = page.waitForURL(/\/cards\?yoto=connected/)
  await page.getByRole('button', { name: 'Reconnect Yoto' }).click()
  await returned

  await expect(page.getByText('Yoto connected', { exact: true })).toBeVisible()
  await expect(page).toHaveURL(/\/cards$/)
  expect(returnPages).toEqual(['cards'])
})

test('Settings changes the Audiobookshelf account with the server URL kept', async ({ page }) => {
  await mockBackend(page, { signedIn: true })
  await mockYotoConnection(page)
  await page.goto('/settings')

  await page.getByRole('button', { name: 'Change account' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Change account' }).click()

  await expect(page).toHaveURL(/\/setup\?absUrl=/)
  await expect(page.getByLabel('Server URL')).toHaveValue('https://abs.example.com')
})
