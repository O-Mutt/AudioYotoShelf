import { expect, test } from '@playwright/test'
import { mockBackend } from './helpers'

test('focus moves to the Yoto step once Audiobookshelf connects', async ({ page }) => {
  await mockBackend(page)
  await page.goto('/setup')

  await page.getByLabel('Server URL').fill('http://localhost:13378')
  await page.getByLabel('Username').fill('alice')
  await page.getByLabel('Password', { exact: true }).fill('password')
  await page.getByRole('button', { name: 'Connect', exact: true }).click()

  await expect(page.getByRole('heading', { name: '2. Connect Yoto' })).toBeFocused()
})

test('the password can be shown and hidden without losing it', async ({ page }) => {
  await mockBackend(page)
  await page.goto('/setup')

  const password = page.getByLabel('Password', { exact: true })
  await password.fill('s3cret')
  const toggle = page.getByRole('button', { name: 'Show password' })
  await expect(toggle).toHaveAttribute('aria-pressed', 'false')

  await toggle.click()

  await expect(password).toHaveAttribute('type', 'text')
  await expect(password).toHaveValue('s3cret')
  const hide = page.getByRole('button', { name: 'Hide password' })
  await expect(hide).toHaveAttribute('aria-pressed', 'true')
  expect((await hide.boundingBox())!.height).toBeGreaterThanOrEqual(44)

  await hide.click()
  await expect(password).toHaveAttribute('type', 'password')
  await expect(password).toHaveValue('s3cret')
})

test.describe('on a phone', () => {
  test.use({ viewport: { width: 375, height: 812 } })

  test('the age sliders are stacked and each is 44px tall', async ({ page }) => {
    await mockBackend(page, { signedIn: true })
    await page.goto('/settings')

    const min = page.getByLabel(/Youngest age/)
    const max = page.getByLabel(/Oldest age/)
    await expect(min).toHaveAttribute('aria-valuetext', '5 years')
    const minBox = (await min.boundingBox())!
    const maxBox = (await max.boundingBox())!
    expect(maxBox.y).toBeGreaterThan(minBox.y + minBox.height)
    expect(minBox.height).toBeGreaterThanOrEqual(44)
    expect(maxBox.height).toBeGreaterThanOrEqual(44)
  })
})

test('Settings keeps Log out in an Account section', async ({ page }) => {
  await mockBackend(page, { signedIn: true })
  await page.goto('/settings')

  await expect(page.getByRole('heading', { name: 'Account' })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Danger Zone' })).toHaveCount(0)
  await expect(page.getByRole('main').getByRole('button', { name: 'Log out' })).toBeVisible()
})

test('a refused Yoto sign-in reads as a sentence on Setup, and a reload does not show it again', async ({
  page,
}) => {
  await mockBackend(page, { signedIn: true })
  await page.goto('/setup?yotoError=access_denied&yotoErrorDetail=The%20user%20denied%20access')

  const error = page.getByRole('alert').filter({ hasText: 'Yoto' })
  await expect(error).toHaveText('You cancelled the Yoto sign-in, or Yoto refused it. Try again.')
  await expect(page).toHaveURL(/\/setup$/)

  await page.reload()
  await expect(page.getByRole('heading', { name: '2. Connect Yoto' })).toBeVisible()
  await expect(page.getByText('You cancelled the Yoto sign-in')).toHaveCount(0)
})

test('a refused Yoto sign-in reads as a sentence on Settings', async ({ page }) => {
  await mockBackend(page, { signedIn: true })
  await page.goto('/settings?yotoError=access_denied&yotoErrorDetail=The%20user%20denied%20access')

  await expect(page.getByRole('alert').filter({ hasText: 'Yoto' })).toHaveText(
    'You cancelled the Yoto sign-in, or Yoto refused it. Try again.',
  )
  await expect(page).toHaveURL(/\/settings$/)
})

test('the Log out confirm button is the blue primary one, not red', async ({ page }) => {
  await mockBackend(page, { signedIn: true })
  await page.goto('/settings')

  await page.getByRole('main').getByRole('button', { name: 'Log out' }).click()
  const confirm = page.getByRole('dialog').getByRole('button', { name: 'Log out' })
  await expect(confirm).toHaveClass(/btn-primary/)
  await expect(confirm).not.toHaveClass(/btn-danger/)
})

test.describe('the Hangfire link', () => {
  test('shows to an admin', async ({ page }) => {
    await mockBackend(page, { signedIn: true, isAdmin: true, hangfireDashboardEnabled: true })
    await page.goto('/settings')

    await expect(
      page.getByRole('link', { name: 'Background jobs (Hangfire, opens in a new tab)' }),
    ).toBeVisible()
  })

  test('does not show to a user who is not an admin', async ({ page }) => {
    await mockBackend(page, { signedIn: true, hangfireDashboardEnabled: true })
    await page.goto('/settings')

    await expect(page.getByRole('heading', { name: 'About AudioYotoShelf' })).toBeVisible()
    await expect(page.getByRole('link', { name: /Hangfire/ })).toHaveCount(0)
  })
})

test.describe('sign-in method buttons on a phone', () => {
  test.use({ viewport: { width: 375, height: 812 } })

  test('each label fits on one line', async ({ page }) => {
    await mockBackend(page)
    await page.goto('/setup')

    for (const name of ['Password', 'API key']) {
      const box = (await page.getByRole('button', { name, exact: true }).boundingBox())!
      // One line of text in a 44px button; a wrapped label makes it taller.
      expect(box.height).toBeLessThanOrEqual(44)
    }
  })
})
