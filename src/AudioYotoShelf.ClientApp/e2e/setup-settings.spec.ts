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

    const min = page.getByLabel(/Min Age/)
    const max = page.getByLabel(/Max Age/)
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
  await expect(page.getByRole('button', { name: 'Log out' })).toBeVisible()
})
