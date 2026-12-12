import { expect, test, type Page } from '@playwright/test'
import { mockBackend } from './helpers'

async function signIn(page: Page) {
  await mockBackend(page)
  await page.goto('/')
  await page.locator('input[type="url"]').fill('http://localhost:13378')
  await page.locator('input[type="text"]').first().fill('alice')
  await page.locator('input[type="password"]').fill('password')
  await page.getByRole('button', { name: 'Connect', exact: true }).click()
  await page.getByRole('button', { name: /Continue/ }).click()
  await expect(page).toHaveURL(/\/library/)
}

test.describe('on a 375px phone', () => {
  test.use({ viewport: { width: 375, height: 740 } })

  test('the nav fits and its menu button opens and closes the links', async ({ page }) => {
    await signIn(page)

    const nav = page.getByRole('navigation')
    const fits = await nav.evaluate(
      (el) => el.scrollWidth <= el.clientWidth && document.body.scrollWidth <= window.innerWidth,
    )
    expect(fits).toBe(true)

    const menuButton = page.getByRole('button', { name: 'Menu' })
    await expect(page.getByRole('link', { name: 'Transfers' })).toBeHidden()
    await expect(menuButton).toHaveAttribute('aria-expanded', 'false')

    await menuButton.click()
    await expect(menuButton).toHaveAttribute('aria-expanded', 'true')
    await expect(page.getByRole('link', { name: 'Transfers' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Logout' })).toBeVisible()

    await menuButton.click()
    await expect(page.getByRole('link', { name: 'Transfers' })).toBeHidden()

    await menuButton.click()
    await page.getByRole('link', { name: 'Transfers' }).click()
    await expect(page).toHaveURL(/\/transfers/)
    await expect(menuButton).toHaveAttribute('aria-expanded', 'false')
  })
})

test('on a desktop the links show without a menu button', async ({ page }) => {
  await signIn(page)

  await expect(page.getByRole('link', { name: 'Transfers' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Settings' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Menu' })).toBeHidden()
})
