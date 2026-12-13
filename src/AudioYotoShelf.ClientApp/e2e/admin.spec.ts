import { expect, test } from '@playwright/test'
import { mockBackend } from './helpers'

async function login(page: import('@playwright/test').Page, username: string) {
  await page.goto('/')
  await page.locator('input[type="url"]').fill('http://localhost:13378')
  await page.locator('input[type="text"]').first().fill(username)
  await page.locator('input[type="password"]').fill('password')
  await page.getByRole('button', { name: 'Connect', exact: true }).click()
  await page.getByRole('button', { name: /Continue/ }).click()
  await expect(page).toHaveURL(/\/library/)
}

test('the admin link and dashboard are hidden from non-admins', async ({ page }) => {
  await mockBackend(page, { isAdmin: false })

  await login(page, 'alice')

  await expect(page.getByRole('link', { name: 'Admin' })).toHaveCount(0)
  // The router guard bounces non-admins away from /admin.
  await page.goto('/admin')
  await expect(page).not.toHaveURL(/\/admin/)
})

test('an admin can open the usage dashboard', async ({ page }) => {
  await mockBackend(page, { isAdmin: true })

  await login(page, 'adminuser')

  const adminLink = page.getByRole('link', { name: 'Admin' })
  await expect(adminLink).toBeVisible()
  await adminLink.click()

  await expect(page).toHaveURL(/\/admin/)
  await expect(page.getByText('Total users')).toBeVisible()
  await expect(page.getByText('Transfer success')).toBeVisible()
  for (const name of ['Totals', 'Last 14 days', 'Users'])
    await expect(page.getByRole('heading', { level: 2, name })).toBeVisible()
})

const USERS = [
  {
    id: 'u1',
    username: 'adminuser',
    isAdmin: true,
    absConnected: true,
    yotoConnected: true,
    createdAt: '2026-01-01T00:00:00Z',
    lastLoginAt: '2026-12-11T09:00:00Z',
    loginCount: 120,
    transferCount: 48,
  },
  {
    id: 'u2',
    username: 'a.reader.with.a.long.name',
    isAdmin: false,
    absConnected: true,
    yotoConnected: false,
    createdAt: '2026-02-01T00:00:00Z',
    lastLoginAt: null,
    loginCount: 3,
    transferCount: 0,
  },
]

function usage(days = 14) {
  const start = new Date('2026-11-29T00:00:00Z')
  return Array.from({ length: days }, (_, i) => {
    const d = new Date(start.getTime() + i * 86_400_000)
    return { date: d.toISOString().slice(0, 10), logins: (i * 7) % 5, transfers: i % 3 }
  })
}

// Registered after mockBackend, so these win for the admin endpoints.
async function mockAdmin(
  page: import('@playwright/test').Page,
  { usageFails = false }: { usageFails?: boolean } = {},
) {
  await page.route('**/api/admin/users', (route) => route.fulfill({ json: USERS }))
  await page.route('**/api/admin/usage**', (route) =>
    usageFails
      ? route.fulfill({ status: 500, json: { message: 'boom' } })
      : route.fulfill({ json: usage() }),
  )
}

test('a failed usage request leaves the totals and users on screen, and Try again recovers', async ({
  page,
}) => {
  await mockBackend(page, { isAdmin: true, signedIn: true })
  await mockAdmin(page, { usageFails: true })

  await page.goto('/admin')

  const loadError = page.locator('[data-test="load-error"]')
  await expect(loadError).toContainText('Could not load the last 14 days.')
  // The inline error is the only message: the global handler must not toast the same 5xx.
  await expect(page.getByText('Server error')).toHaveCount(0)
  await expect(page.getByText('Total users')).toBeVisible()
  await expect(page.getByRole('table', { name: 'Users' })).toContainText('adminuser')

  await page.unroute('**/api/admin/usage**')
  await page.route('**/api/admin/usage**', (route) => route.fulfill({ json: usage() }))
  await loadError.getByRole('button', { name: 'Try again' }).click()

  await expect(loadError).toHaveCount(0)
  await expect(
    page.getByRole('img', { name: /^Last 14 days: \d+ logins?, \d+ transfers?$/ }),
  ).toBeVisible()
})

test('at phone width the users table scrolls sideways and every column is reachable', async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 800 })
  await mockBackend(page, { isAdmin: true, signedIn: true })
  await mockAdmin(page)

  await page.goto('/admin')

  // The section is the landmark named by its heading; the scroller inside it carries no name of its
  // own, so the region is not announced twice.
  await expect(page.getByRole('region', { name: 'Users' })).toHaveAttribute('data-test', 'users')
  const scroller = page.locator('[data-test="users-scroll"]')
  await expect(scroller).toBeVisible()
  await expect(scroller.getByRole('row', { name: /a\.reader\.with\.a\.long\.name/ })).toContainText(
    'Never',
  )
  const { scrollWidth, clientWidth } = await scroller.evaluate((el) => ({
    scrollWidth: el.scrollWidth,
    clientWidth: el.clientWidth,
  }))
  expect(scrollWidth).toBeGreaterThan(clientWidth)

  // The page itself must not scroll sideways: only the table region does.
  const pageOverflows = await page.evaluate(
    () => document.documentElement.scrollWidth > document.documentElement.clientWidth,
  )
  expect(pageOverflows).toBe(false)

  const lastLogin = page.getByRole('columnheader', { name: 'Last login' })
  await lastLogin.scrollIntoViewIfNeeded()
  await expect(lastLogin).toBeInViewport()
})

// #224: forced-colors mode removes box shadows, so the users table shows focus with an outline.
for (const forcedColors of ['none', 'active'] as const) {
  test(`a keyboard user sees the focused users table outlined (forced colors ${forcedColors})`, async ({
    page,
  }) => {
    await mockBackend(page, { isAdmin: true, signedIn: true })
    await mockAdmin(page)
    await page.emulateMedia({ forcedColors })
    await page.goto('/admin')

    const scroller = page.locator('[data-test="users-scroll"]')
    await expect(scroller.getByRole('row', { name: /adminuser/ })).toBeVisible()
    for (
      let i = 0;
      i < 40 && !(await scroller.evaluate((el) => el === document.activeElement));
      i++
    )
      await page.keyboard.press('Tab')
    await expect(scroller).toBeFocused()

    const outline = await scroller.evaluate((el) => {
      const s = getComputedStyle(el)
      return { style: s.outlineStyle, width: s.outlineWidth, offset: s.outlineOffset }
    })
    expect(outline).toEqual({ style: 'solid', width: '2px', offset: '2px' })
    if (forcedColors === 'none')
      expect(await scroller.evaluate((el) => getComputedStyle(el).outlineColor)).toBe(
        'rgb(47, 116, 192)',
      )
  })
}
